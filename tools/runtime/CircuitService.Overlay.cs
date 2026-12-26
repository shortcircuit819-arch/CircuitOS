using System.Text;
using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

internal sealed partial class CircuitService
{
    // The overlay reads its state file twice a second, so pulls closer together than that used to replace
    // each other unseen. The file also carries the last few reveals, which the overlay shows in turn.
    private const int RecentReveals = 30;
    private readonly Dictionary<string, List<JsonObject>> _recentReveals = new(StringComparer.Ordinal);

    private void PublishReveal(string profileId, JsonObject state)
    {
        lock (_recentReveals)
        {
            state["revealId"] = Guid.NewGuid().ToString("N");
            var recent = RecentRevealsFor(profileId);
            recent.Add((JsonObject)state.DeepClone());
            if (recent.Count > RecentReveals) recent.RemoveRange(0, recent.Count - RecentReveals);
            var file = (JsonObject)state.DeepClone();
            file["recent"] = new JsonArray(recent.Select(item => (JsonNode)item.DeepClone()).ToArray());
            _overlayStore!.WriteOverlayState(profileId, file);
        }
    }

    // Starts from what the overlay file already holds, so a restart keeps the list. Call inside the lock.
    private List<JsonObject> RecentRevealsFor(string profileId)
    {
        if (_recentReveals.TryGetValue(profileId, out var recent)) return recent;
        recent = [];
        if (_overlayStore?.ReadOverlayState(profileId) is { } saved)
        {
            var list = saved["recent"] as JsonArray ?? new JsonArray(saved.DeepClone());
            recent.AddRange(list.OfType<JsonObject>()
                .Where(item => JsonUtil.String(item, "updatedAtUtc").Length > 0)
                .TakeLast(RecentReveals).Select(item => (JsonObject)item.DeepClone()));
        }
        return _recentReveals[profileId] = recent;
    }

    // Newest first, without test reveals.
    public JsonObject GetRecentReveals()
    {
        lock (_recentReveals)
        {
            var reveals = RecentRevealsFor(_store.ActiveProfileId)
                .Where(item => !JsonUtil.Bool(item, "test")).Reverse().Take(8)
                .Select(item => (JsonNode)item.DeepClone()).ToArray();
            return new JsonObject { ["ok"] = true, ["profileId"] = _store.ActiveProfileId, ["reveals"] = new JsonArray(reveals) };
        }
    }

    // Best effort: a game's settings must save even when its overlay settings can't be rewritten.
    private JsonObject RewordOverlay(string profileId, JsonNode? before, JsonObject after)
    {
        try
        {
            if (_store.ReadProfileData(profileId, DataKeys.OverlayConfig)?.DeepClone() is not JsonObject config) return new JsonObject();
            var changed = OverlayWords.Apply(config, before as JsonObject, after);
            if (changed.Count > 0) _store.ForProfile(profileId).WriteAtomic(DataKeys.OverlayConfig, config, "overlay-config", Timestamp());
            return changed;
        }
        catch { return new JsonObject(); }
    }

    // Puts one sample reveal on the selected profile's overlay. It uses a real item from the catalog but
    // touches no viewer, no inventory and no Twitch reward.
    public ServiceResult SendTestReveal()
    {
        if (_overlayStore is null) return Error(["This copy of CircuitOS has no local overlay."]);
        var profileId = _store.ActiveProfileId;
        var collection = JsonUtil.Object(_store.ReadProfileData(profileId, DataKeys.Catalog), "collections")?
            .Select(pair => pair.Value).OfType<JsonObject>()
            .FirstOrDefault(c => c["parts"] is JsonArray { Count: > 0 });
        if (collection is null) return Error(["Add at least one item before sending a test reveal."]);
        var parts = (JsonArray)collection["parts"]!;
        var item = parts[Random.Shared.Next(parts.Count)] as JsonObject;
        var now = DateTimeOffset.UtcNow.UtcDateTime;
        const string isoMs = "yyyy-MM-ddTHH:mm:ss.fffZ";
        var state = new JsonObject
        {
            ["version"] = 1,
            ["test"] = true,
            ["updatedAtUtc"] = now.ToString(isoMs),
            ["visibleUntilUtc"] = now.AddSeconds(20).ToString(isoMs),
            ["viewerName"] = "test_viewer",
            ["partName"] = JsonUtil.String(item, "name"),
            ["collectionName"] = JsonUtil.String(collection, "displayName"),
            ["ownedCount"] = 1,
            ["totalCount"] = parts.Count,
            ["quantity"] = 1,
            ["isDuplicate"] = false,
            ["newlyCompleted"] = false
        };
        try { PublishReveal(profileId, state); }
        catch (Exception ex) { return Error([$"The overlay file could not be written: {ex.Message}"]); }
        return Ok(new JsonObject { ["ok"] = true, ["revealId"] = state["revealId"]!.ToString() });
    }

    public JsonObject GetOverlayConfig()
    {
        var config = _store.TryRead(DataKeys.OverlayConfig);
        if (config is null && _localStore is not null)
        {
            // Profiles made outside first-run have no template; the editor supplies its own defaults.
            var templatePath = Path.Combine(_localStore.DataPath, "overlay-config.template.json");
            if (File.Exists(templatePath)) config = ReadLocalJsonFile(templatePath);
        }
        config ??= new JsonObject();
        return new JsonObject { ["ok"] = true, ["isConfigured"] = _store.Exists(DataKeys.OverlayConfig), ["config"] = config };
    }

    public ServiceResult SaveOverlayConfig(JsonObject request)
    {
        var config = request["config"] as JsonObject;
        if (config is null || JsonUtil.Long(config, "schemaVersion") != 1)
            return Error(["Overlay config schemaVersion must be 1."]);
        var backup = _store.WriteAtomic(DataKeys.OverlayConfig, config, "overlay-config", Timestamp());
        return Ok(new JsonObject { ["ok"] = true, ["backup"] = backup, ["config"] = JsonUtil.Clone(config) });
    }

    public ServiceResult SaveOverlayBackground(byte[] bytes, string state)
    {
        // Identify the image from its actual bytes, not the client-declared Content-Type — a mislabeled
        // or non-image payload must not be written as an overlay background.
        var ext = SniffImageExtension(bytes);
        if (ext is null)
            return Error(["That file isn't a recognized image. Use a real PNG, JPEG, GIF, or WebP."]);
        // Empty/unknown state = the global background; rare/complete/duplicate = per-state overrides.
        var slot = state?.Trim().ToLowerInvariant() is "rare" or "complete" or "duplicate" ? state!.Trim().ToLowerInvariant() : "";
        _store.SaveBackground(bytes, ext, slot);
        var filename = string.IsNullOrEmpty(slot) ? $"bg.{ext}" : $"bg-{slot}.{ext}";
        return Ok(new JsonObject { ["ok"] = true, ["filename"] = filename });
    }

    // Returns the file extension for a supported image by its magic number, or null if the bytes aren't
    // a recognized image. Signature-based so the server never trusts a client-supplied MIME type.
    internal static string? SniffImageExtension(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
            && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
        if (b.Length >= 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38
            && (b[4] == 0x37 || b[4] == 0x39) && b[5] == 0x61) return "gif";       // GIF87a / GIF89a
        if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46
            && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "webp"; // RIFF....WEBP
        return null;
    }

    private static JsonObject ReadLocalJsonFile(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"Required file was not found: {path}");
        var text = File.ReadAllText(path, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException($"File is empty: {path}");
        return JsonNode.Parse(text) as JsonObject
            ?? throw new InvalidDataException($"File must be a top-level JSON object: {path}");
    }
}
