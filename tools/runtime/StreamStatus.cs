using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

// A Twitch API refusal. The status code separates "sign in again" from faults that fix themselves.
internal sealed class TwitchApiException(int status, string message) : InvalidOperationException(message)
{
    public int Status { get; } = status;
    public bool SignInNeeded => Status == 401;
}

internal enum TwitchState { SignedOut, Connecting, Listening, Retrying, SignInNeeded, Idle }

// What the Twitch listener is really doing right now, as opposed to whether a login is saved.
// Written by the listener task and read by request threads.
internal sealed class TwitchStatus
{
    private readonly object _gate = new();
    private TwitchState _state = TwitchState.SignedOut;
    private DateTimeOffset _since = DateTimeOffset.UtcNow;
    private string _detail = "";
    private bool _chatReady;
    private readonly Dictionary<string, RewardStatus> _rewards = new(StringComparer.Ordinal);

    internal sealed record RewardStatus(bool Ready, string Title, int Cost, string Detail);
    internal sealed record View(TwitchState State, DateTimeOffset Since, string Detail, bool ChatReady, IReadOnlyDictionary<string, RewardStatus> Rewards);

    public void Report(TwitchState state, string detail = "")
    {
        lock (_gate)
        {
            if (_state != state) _since = DateTimeOffset.UtcNow;
            _state = state;
            _detail = detail;
            if (state != TwitchState.Listening) _chatReady = false;
        }
    }

    public void ReportProblem(Exception problem) =>
        Report(IsSignIn(problem) ? TwitchState.SignInNeeded : TwitchState.Retrying, Describe(problem));

    public void ReportChat(bool ready) { lock (_gate) _chatReady = ready; }
    public void ReportReward(string profileId, RewardStatus reward) { lock (_gate) _rewards[profileId] = reward; }

    // A new listener starts from nothing, so an earlier run's rewards can't look ready.
    public void Reset(TwitchState state) { lock (_gate) _rewards.Clear(); Report(state); }

    public View Read()
    {
        lock (_gate) return new View(_state, _since, _detail, _chatReady, new Dictionary<string, RewardStatus>(_rewards, StringComparer.Ordinal));
    }

    internal static bool IsSignIn(Exception problem) => problem is TwitchApiException { SignInNeeded: true };

    // One plain sentence for the streamer. The technical message goes to the log.
    internal static string Describe(Exception problem) => problem switch
    {
        TwitchApiException { SignInNeeded: true } => "Your Twitch sign-in ended.",
        TwitchApiException api when api.Message.Contains("affiliate", StringComparison.OrdinalIgnoreCase)
            => "Twitch only offers channel points to Affiliates and Partners.",
        TwitchApiException { Status: >= 500 } => "Twitch is having trouble.",
        TwitchApiException { Status: 429 } => "Twitch asked CircuitOS to slow down.",
        TwitchApiException api => $"Twitch refused the request (error {api.Status}).",
        InvalidDataException data => data.Message,
        HttpRequestException or WebSocketException or TimeoutException or IOException or OperationCanceledException
            => "CircuitOS can't reach Twitch. Check your internet connection.",
        _ => "The Twitch connection stopped unexpectedly."
    };
}

// When each profile's overlay page last reported in. OBS is only counted when the page says it is
// running inside OBS, so opening the overlay in a browser tab can't pass for a working scene.
internal sealed class OverlayPresence
{
    internal static readonly TimeSpan Fresh = TimeSpan.FromSeconds(12);
    private const int MaxProfiles = 200;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _seen = new(StringComparer.Ordinal);

    internal sealed record Entry(DateTimeOffset? Obs, DateTimeOffset? Browser, string ShownRevealId);

    public void Report(string? profileId, bool inObs, string? shownRevealId, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(profileId) || profileId.Length > 80) return;
        lock (_gate)
        {
            if (!_seen.TryGetValue(profileId, out var entry))
            {
                if (_seen.Count >= MaxProfiles) return;
                entry = new Entry(null, null, "");
            }
            entry = inObs ? entry with { Obs = now } : entry with { Browser = now };
            if (inObs && shownRevealId is { Length: > 0 and <= 64 }) entry = entry with { ShownRevealId = shownRevealId };
            _seen[profileId] = entry;
        }
    }

    public Entry? Read(string profileId) { lock (_gate) return _seen.GetValueOrDefault(profileId); }
}

// The answer to "am I ready to go live?" for the selected profile.
internal static class StreamCheck
{
    public static JsonObject Build(IDataStore store, string? login, TwitchStatus.View twitch, OverlayPresence presence, DateTimeOffset now)
    {
        var profileId = store.ActiveProfileId;
        var live = store.ListProfiles().Any(p => p.Id == profileId && p.IsLive);
        var signedIn = !string.IsNullOrWhiteSpace(login);
        var twitchState = signedIn ? twitch.State : TwitchState.SignedOut;
        var profile = store.ReadProfileData(profileId, DataKeys.Profile);
        var reward = twitch.Rewards.GetValueOrDefault(profileId);

        var rewardState = !live ? "off"
            : !signedIn ? "waiting"
            : reward is null ? "waiting"
            : reward.Ready ? "ready" : "problem";

        var overlay = presence.Read(profileId);
        var overlayEnabled = store.ReadProfileData(profileId, DataKeys.OverlayConfig) is not { } config
            || !config.ContainsKey("enabled") || JsonUtil.Bool(config, "enabled");
        var overlayState = !overlayEnabled ? "disabled"
            : now - overlay?.Obs <= OverlayPresence.Fresh ? "obs"
            : now - overlay?.Browser <= OverlayPresence.Fresh ? "browser" : "missing";

        return new JsonObject
        {
            ["ok"] = true,
            ["profileId"] = profileId,
            ["ready"] = twitchState == TwitchState.Listening && rewardState == "ready" && overlayState == "obs",
            ["twitch"] = new JsonObject
            {
                ["state"] = Name(twitchState),
                ["detail"] = signedIn ? twitch.Detail : "",
                ["login"] = login ?? "",
                ["since"] = twitch.Since.ToString("O"),
                ["chatReady"] = twitchState == TwitchState.Listening && twitch.ChatReady
            },
            ["reward"] = new JsonObject
            {
                ["state"] = rewardState,
                ["title"] = reward?.Title is { Length: > 0 } title ? title : JsonUtil.String(profile, "redemptionName"),
                ["cost"] = reward is { Cost: > 0 } ? reward.Cost : null,
                ["detail"] = reward?.Detail ?? ""
            },
            ["overlay"] = new JsonObject
            {
                ["state"] = overlayState,
                ["lastSeenSeconds"] = overlay?.Obs is { } seen ? (int)Math.Max(0, (now - seen).TotalSeconds) : null,
                ["shownRevealId"] = overlay?.ShownRevealId ?? ""
            }
        };
    }

    private static string Name(TwitchState state) => state switch
    {
        TwitchState.SignedOut => "signed-out",
        TwitchState.Connecting => "connecting",
        TwitchState.Listening => "listening",
        TwitchState.Retrying => "retrying",
        TwitchState.SignInNeeded => "sign-in",
        _ => "idle"
    };
}
