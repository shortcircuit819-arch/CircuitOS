using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;

namespace CircuitOS.Runtime;

// Every session for a token file shares this state, including admin requests and the listener.
// Keep an empty state after logout so an in-flight request cannot resurrect an old snapshot.
internal static class TwitchTokenCache
{
    internal sealed class State
    {
        public readonly object Gate = new();
        public bool Initialized;
        public TwitchTokens? Tokens;
    }
    private static readonly ConcurrentDictionary<string, State> States = new(StringComparer.OrdinalIgnoreCase);
    internal static State For(string dataRoot, string fileName) =>
        States.GetOrAdd(Path.GetFullPath(Path.Combine(dataRoot, fileName)), _ => new State());
}

// Cached Twitch tokens + identity, persisted to <dataRoot>/twitch-tokens.local.json (gitignored).
// The access/refresh tokens are encrypted at rest with Windows DPAPI (CurrentUser scope) so a stolen
// file can't be replayed on another machine/account. Legacy plaintext files still load (then re-save
// encrypted immediately on load), so an in-place upgrade doesn't force a re-login.
internal sealed record TwitchTokens(
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAt,
    string UserId,
    string Login,
    string DisplayName)
{
    public const string FileName = "twitch-tokens.local.json";
    // Optional second login for a dedicated bot chat account (replies post as the bot, not the
    // broadcaster). Same DPAPI protection; gitignored alongside the main token file.
    public const string BotFileName = "twitch-bot-tokens.local.json";

    // App-specific DPAPI entropy — binds the ciphertext to CircuitOS in addition to the user account.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CircuitOS.TwitchTokens.v1");

    public static TwitchTokens? TryLoad(string dataRoot, string fileName = FileName)
    {
        var path = Path.Combine(dataRoot, fileName);
        if (!File.Exists(path)) return null;
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (json is null) return null;
            var userId = json["userId"]?.ToString();
            if (string.IsNullOrWhiteSpace(userId)) return null;
            var encrypted = json["protected"] is JsonValue p && p.TryGetValue<bool>(out var on) && on;
            string Field(string name) => encrypted ? Unprotect(json[name]?.ToString()) : json[name]?.ToString() ?? "";
            var tokens = new TwitchTokens(
                Field("accessToken"),
                Field("refreshToken"),
                DateTimeOffset.TryParse(json["expiresAt"]?.ToString(), out var dt) ? dt : DateTimeOffset.MinValue,
                userId!,
                json["login"]?.ToString() ?? "",
                json["displayName"]?.ToString() ?? "");
            // Legacy plaintext file: re-save encrypted right now so the plaintext window closes on this
            // launch instead of on the next save/refresh (up to ~4h later). Best-effort — a backup-write
            // failure must not break login. Reuses the same encrypt-and-save path as every other write.
            if (!encrypted)
            {
                try { tokens.Save(dataRoot, fileName); } catch { /* keep loading even if the re-save fails */ }
            }
            return tokens;
        }
        catch { return null; }
    }

    public void Save(string dataRoot, string fileName = FileName)
    {
        var state = TwitchTokenCache.For(dataRoot, fileName);
        lock (state.Gate)
        {
            var json = new JsonObject
            {
                ["protected"] = true,
                ["accessToken"] = Protect(AccessToken),
                ["refreshToken"] = Protect(RefreshToken),
                ["expiresAt"] = ExpiresAt.ToString("O"),
                ["userId"] = UserId,
                ["login"] = Login,
                ["displayName"] = DisplayName
            };
            var path = Path.Combine(dataRoot, fileName);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, json.ToJsonString(JsonUtil.IndentedOptions), new UTF8Encoding(false));
                File.Move(temporary, path, overwrite: true);
                state.Tokens = this;
                state.Initialized = true;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    private static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(cipher);
    }

    private static string Unprotect(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(base64), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch { return ""; }
    }
}

// Desktop Twitch OAuth: authorization-code flow with a loopback redirect. Opens the
// user's browser, captures the redirect on a local HttpListener, exchanges the code,
// and fetches the user's identity from Helix. See docs/0.7-twitch-auth-setup.md.
internal static class TwitchAuth
{
    private static readonly string[] Scopes =
    [
        "channel:read:redemptions", "channel:manage:redemptions",
        "user:read:chat", "user:write:chat",  // chat commands + replies (slice 3)
        "channel:bot"                         // lets an optional bot account post in this channel
    ];

    // Scopes for the optional dedicated bot chat account. The bot only SENDS (replies + pull
    // announcements post as the bot); redemption intake, reward management, and EventSub chat-read all
    // stay on the broadcaster login. See docs/feature-requests-analysis.md §1.
    internal static readonly string[] BotScopes = ["user:read:chat", "user:write:chat", "user:bot"];
    private static readonly HttpClient Http = new();

    public static TwitchTokens Login(TwitchOptions opts, string dataRoot)
    {
        var state = Guid.NewGuid().ToString("N");
        var prefix = opts.RedirectUri.EndsWith('/') ? opts.RedirectUri : opts.RedirectUri + "/";

        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        var authorizeUrl = "https://id.twitch.tv/oauth2/authorize"
            + $"?client_id={Uri.EscapeDataString(opts.ClientId)}"
            + $"&redirect_uri={Uri.EscapeDataString(opts.RedirectUri)}"
            + "&response_type=code"
            + $"&scope={Uri.EscapeDataString(string.Join(' ', Scopes))}"
            + $"&state={state}";
        OpenBrowser(authorizeUrl);

        var contextTask = listener.GetContextAsync();
        if (!contextTask.Wait(TimeSpan.FromMinutes(3)))
        {
            listener.Stop();
            throw new TimeoutException("Timed out waiting for Twitch authorization (3 minutes).");
        }
        var context = contextTask.Result;
        var query = ParseQuery(context.Request.Url?.Query ?? "");
        RespondClose(context);
        listener.Stop();

        if (query.TryGetValue("error", out var error))
            throw new InvalidOperationException($"Twitch authorization was denied: {error} {query.GetValueOrDefault("error_description")}");
        if (query.GetValueOrDefault("state") != state)
            throw new InvalidOperationException("OAuth state mismatch — login aborted for safety.");
        var code = query.GetValueOrDefault("code")
            ?? throw new InvalidOperationException("Twitch did not return an authorization code.");

        var token = PostForm("https://id.twitch.tv/oauth2/token", new Dictionary<string, string>
        {
            ["client_id"] = opts.ClientId,
            ["client_secret"] = opts.ClientSecret,
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = opts.RedirectUri
        });
        var accessToken = token["access_token"]?.ToString()
            ?? throw new InvalidOperationException("No access_token in Twitch token response.");
        var refreshToken = token["refresh_token"]?.ToString() ?? "";
        var expiresIn = int.TryParse(token["expires_in"]?.ToString(), out var e) ? e : 3600;

        var identity = FetchIdentity(opts.ClientId, accessToken);
        var tokens = new TwitchTokens(accessToken, refreshToken, DateTimeOffset.UtcNow.AddSeconds(expiresIn),
            identity.UserId, identity.Login, identity.DisplayName);
        tokens.Save(dataRoot);
        return tokens;
    }

    // Prompt shown to the user during the Device Code Flow: go to VerificationUri and enter UserCode.
    internal sealed record DeviceCodePrompt(string UserCode, string VerificationUri, int ExpiresInSeconds);
    // The device/user code Twitch issues to start the flow; the caller polls with DeviceCode.
    internal sealed record DeviceCodeRequest(string DeviceCode, string UserCode, string VerificationUri, int ExpiresInSeconds, int IntervalSeconds);

    // Step 1 of the Device Code Flow: ask Twitch for a device/user code. Needs only the (public)
    // client id. The user then authorizes at VerificationUri (which embeds the code).
    public static DeviceCodeRequest RequestDeviceCode(TwitchOptions opts, string[]? scopes = null)
    {
        var device = PostForm("https://id.twitch.tv/oauth2/device", new Dictionary<string, string>
        {
            ["client_id"] = opts.ClientId,
            ["scopes"] = string.Join(' ', scopes ?? Scopes)
        });
        return new DeviceCodeRequest(
            device["device_code"]?.ToString() ?? throw new InvalidOperationException("Twitch device endpoint returned no device_code."),
            device["user_code"]?.ToString() ?? "",
            device["verification_uri"]?.ToString() ?? "https://www.twitch.tv/activate",
            int.TryParse(device["expires_in"]?.ToString(), out var exp) ? exp : 1800,
            int.TryParse(device["interval"]?.ToString(), out var iv) && iv > 0 ? iv : 5);
    }

    // Step 2 of the Device Code Flow: poll the token endpoint once. Returns the tokens on success,
    // null while the user hasn't authorized yet (authorization_pending), and throws on a hard error.
    public static TwitchTokens? PollDeviceToken(TwitchOptions opts, string deviceCode, string dataRoot,
        string[]? scopes = null, string fileName = TwitchTokens.FileName)
    {
        var (status, body) = PostFormRaw("https://id.twitch.tv/oauth2/token", new Dictionary<string, string>
        {
            ["client_id"] = opts.ClientId,
            ["scopes"] = string.Join(' ', scopes ?? Scopes),
            ["device_code"] = deviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
        });
        if (status == 200)
        {
            var token = JsonNode.Parse(body) as JsonObject
                ?? throw new InvalidOperationException("Twitch token response was not a JSON object.");
            var accessToken = token["access_token"]?.ToString()
                ?? throw new InvalidOperationException("No access_token in Twitch device token response.");
            var refreshToken = token["refresh_token"]?.ToString() ?? "";
            var tokenExpiresIn = int.TryParse(token["expires_in"]?.ToString(), out var e) ? e : 3600;
            var identity = FetchIdentity(opts.ClientId, accessToken);
            var tokens = new TwitchTokens(accessToken, refreshToken, DateTimeOffset.UtcNow.AddSeconds(tokenExpiresIn),
                identity.UserId, identity.Login, identity.DisplayName);
            tokens.Save(dataRoot, fileName);
            return tokens;
        }
        if (body.Contains("authorization_pending", StringComparison.OrdinalIgnoreCase)) return null;
        throw new InvalidOperationException($"Twitch device authorization failed ({status}): {body}");
    }

    // Device Code Flow — the secret-less login for distributed apps (composes RequestDeviceCode +
    // PollDeviceToken into one blocking call). Used by the CLI/diagnostic path; the in-app path uses
    // the two steps directly so the UI can show the code and poll without blocking a request.
    public static TwitchTokens LoginDeviceFlow(TwitchOptions opts, string dataRoot, Action<DeviceCodePrompt> onPrompt, CancellationToken cancel)
    {
        var request = RequestDeviceCode(opts);
        onPrompt(new DeviceCodePrompt(request.UserCode, request.VerificationUri, request.ExpiresInSeconds));

        var deadline = DateTimeOffset.UtcNow.AddSeconds(request.ExpiresInSeconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            try { Task.Delay(TimeSpan.FromSeconds(request.IntervalSeconds), cancel).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { throw; }

            var tokens = PollDeviceToken(opts, request.DeviceCode, dataRoot);
            if (tokens is not null) return tokens;
        }
        throw new TimeoutException("Twitch device authorization timed out — the code expired before it was entered.");
    }

    // Exchanges the stored refresh token for a fresh access token (Twitch access tokens last
    // ~4h, so a long stream needs this). Returns updated tokens and re-saves them. Throws if
    // the refresh token is no longer valid (the user must log in again).
    public static TwitchTokens Refresh(TwitchOptions opts, TwitchTokens current, string dataRoot,
        string fileName = TwitchTokens.FileName, HttpClient? http = null)
    {
        if (string.IsNullOrWhiteSpace(current.RefreshToken))
            throw new TwitchApiException(401, "No Twitch refresh token on file — please log in again.");
        var form = new Dictionary<string, string>
        {
            ["client_id"] = opts.ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = current.RefreshToken
        };
        // Public-client (device-flow) tokens refresh without a secret; only include it when present.
        if (opts.HasSecret) form["client_secret"] = opts.ClientSecret;
        var (status, text) = PostFormRaw("https://id.twitch.tv/oauth2/token", form, http);
        // Twitch answers 400 or 401 when the refresh token is no longer valid: only a new login helps.
        if (status is 400 or 401) throw new TwitchApiException(401, $"Twitch refused to renew the login ({status}): {text}");
        if (status is < 200 or >= 300) throw new TwitchApiException(status, $"Twitch token endpoint returned {status}: {text}");
        var token = JsonNode.Parse(text) as JsonObject
            ?? throw new InvalidOperationException("Twitch token response was not a JSON object.");
        var accessToken = token["access_token"]?.ToString()
            ?? throw new InvalidOperationException("No access_token in Twitch refresh response.");
        var refreshToken = token["refresh_token"]?.ToString() ?? current.RefreshToken;
        var expiresIn = int.TryParse(token["expires_in"]?.ToString(), out var e) ? e : 3600;
        var tokens = current with
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn)
        };
        tokens.Save(dataRoot, fileName);
        return tokens;
    }

    private static (string UserId, string Login, string DisplayName) FetchIdentity(string clientId, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/users");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("Client-Id", clientId);
        using var response = Http.Send(request);
        var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Twitch /helix/users returned {(int)response.StatusCode}: {text}");
        var user = (JsonNode.Parse(text) as JsonObject)?["data"] as JsonArray;
        var first = user?.FirstOrDefault() as JsonObject
            ?? throw new InvalidOperationException("Twitch /helix/users returned no user.");
        return (first["id"]?.ToString() ?? throw new InvalidOperationException("Twitch user has no id."),
                first["login"]?.ToString() ?? "",
                first["display_name"]?.ToString() ?? "");
    }

    private static JsonObject PostForm(string url, Dictionary<string, string> form, HttpClient? http = null)
    {
        var (status, text) = PostFormRaw(url, form, http);
        if (status is < 200 or >= 300)
            throw new InvalidOperationException($"Twitch token endpoint returned {status}: {text}");
        return JsonNode.Parse(text) as JsonObject
            ?? throw new InvalidOperationException("Twitch token response was not a JSON object.");
    }

    // POSTs a form and returns the raw (status, body) without throwing on non-2xx — the device-flow
    // poll needs to read the "authorization_pending" body rather than treat it as an error.
    private static (int Status, string Body) PostFormRaw(string url, Dictionary<string, string> form, HttpClient? http = null)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = (http ?? Http).PostAsync(url, content).GetAwaiter().GetResult();
        var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        return ((int)response.StatusCode, text);
    }

    private static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* if launch fails, the URL is still in the error path for manual paste */ }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            result[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
        }
        return result;
    }

    private static void RespondClose(HttpListenerContext context)
    {
        var bytes = Encoding.UTF8.GetBytes("<html><body><script>window.close();</script></body></html>");
        context.Response.ContentType = "text/html";
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
        context.Response.Close();
    }

    private static void RespondHtml(HttpListenerContext context, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(
            $"<html><body style='font-family:sans-serif;background:#0b0f14;color:#e6edf3;padding:48px'>" +
            $"<h2>{message}</h2></body></html>");
        context.Response.ContentType = "text/html";
        context.Response.ContentLength64 = bytes.Length;
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
        context.Response.Close();
    }
}
