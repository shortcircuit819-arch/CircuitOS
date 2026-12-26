using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

internal sealed partial class CircuitService
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _economyPending = new(StringComparer.OrdinalIgnoreCase);
    private static string EconomyRevision(params JsonNode?[] documents)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", documents.Select(d => d?.ToJsonString() ?? "null")))));

    private static JsonObject EconomyState(JsonObject catalog)
    {
        if (!catalog.ContainsKey(EconomyAssistantEngine.StateKey))
            return new JsonObject { ["settings"] = EconomyAssistantEngine.DefaultSettings(catalog), ["baselineWeights"] = EconomyAssistantEngine.Baseline(catalog), ["history"] = new JsonArray(), ["lastSamplePulls"] = 0L };
        if (catalog[EconomyAssistantEngine.StateKey] is not JsonObject state || state["settings"] is not JsonObject settings || state["baselineWeights"] is not JsonObject baseline || state["history"] is not JsonArray history)
            throw new InvalidDataException("Economy Assistant state is malformed; restore a valid catalog backup.");
        if (EconomyAssistantEngine.ValidateSettings(settings).Count > 0 || history.Count > 50 || history.Any(n => n is not JsonObject)
            || baseline.Any(p => !TryNumber(p.Value, out var weight) || weight < 0)
            || !long.TryParse(state["lastSamplePulls"]?.ToString(), out var sample) || sample < 0)
            throw new InvalidDataException("Economy Assistant state is invalid; restore a valid catalog backup.");
        if (!DateTimeOffset.TryParse(JsonUtil.String(state, "lastAdjustedAtUtc"), out _)) throw new InvalidDataException("Economy Assistant adjustment timestamp is invalid.");
        foreach (var (key, node) in catalog["collections"] as JsonObject ?? new JsonObject())
            if (node is JsonObject collection && JsonUtil.String(collection, "type", "permanent") == "permanent" && EconomyAssistantEngine.Number(collection["weight"]) > 0
                && (!baseline.ContainsKey(key) || !TryNumber(baseline[key], out var baseWeight) || baseWeight <= 0))
                throw new InvalidDataException("Economy Assistant baseline is missing a collection; restore valid metadata before continuing.");
        foreach (var entry in history.OfType<JsonObject>())
        {
            if (!Guid.TryParseExact(JsonUtil.String(entry, "id"), "N", out _) || !DateTimeOffset.TryParse(JsonUtil.String(entry, "atUtc"), out _)
                || JsonUtil.String(entry, "source") is not ("manual" or "automatic" or "undo") || entry["changes"] is not JsonArray changes || changes.Count == 0)
                throw new InvalidDataException("Economy Assistant history entry is invalid.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in changes)
            {
                if (node is not JsonObject change || JsonUtil.String(change, "field") is not ("weight" or "salvageValue")
                    || string.IsNullOrWhiteSpace(JsonUtil.String(change, "collectionKey")) || !seen.Add(JsonUtil.String(change, "collectionKey") + ":" + JsonUtil.String(change, "field")))
                    throw new InvalidDataException("Economy Assistant history change is invalid.");
                foreach (var field in new[] { "before", "after" })
                    if (!TryNumber(change[field], out var value) || value <= 0
                        || (JsonUtil.String(change, "field") == "salvageValue" && (value > 1000000 || value != Math.Floor(value))))
                        throw new InvalidDataException("Economy Assistant history values are invalid.");
            }
        }
        return (JsonObject)state.DeepClone();
    }

    private static void ResetEconomySample(JsonObject state, JsonObject catalog, JsonObject inventory, DateTimeOffset now, bool resetBaseline)
    {
        state["lastSamplePulls"] = EconomyAssistantEngine.TrackedPulls(inventory);
        state["lastAdjustedAtUtc"] = now.UtcDateTime.ToString("O");
        if (resetBaseline) state["baselineWeights"] = EconomyAssistantEngine.Baseline(catalog);
    }

    private JsonObject EconomyModel(IDataStore target, DateTimeOffset now)
    {
        var catalog = target.ReadProfileDataStrict(target.ActiveProfileId, DataKeys.Catalog) ?? throw new InvalidDataException("Catalog is missing.");
        var boost = target.ReadProfileDataStrict(target.ActiveProfileId, DataKeys.Boost) ?? new JsonObject();
        var profile = target.ReadProfileDataStrict(target.ActiveProfileId, DataKeys.Profile) ?? new JsonObject();
        var inventory = target.ReadProfileDataStrict(target.ActiveProfileId, DataKeys.Inventory) ?? new JsonObject();
        var state = EconomyState(catalog);
        var model = EconomyAssistantEngine.Plan(catalog, inventory, profile, boost, now);
        model["profileId"] = target.ActiveProfileId;
        model["previewToken"] = EconomyRevision(catalog, boost, profile, inventory);
        var history = state["history"]!.AsArray();
        var latest = history.OfType<JsonObject>().LastOrDefault();
        foreach (var record in history.OfType<JsonObject>())
            record["undoable"] = ReferenceEquals(record, latest) && JsonUtil.String(record, "source") != "undo" && ChangesMatch(catalog, record["changes"] as JsonArray);
        model["history"] = new JsonArray(history.Reverse().Select(n => n?.DeepClone()).ToArray());
        return model;
    }

    public JsonObject GetEconomyAssistant()
    {
        var target = _store.ForProfile(_store.ActiveProfileId);
        lock (InventoryLock(target.ActiveProfileId)) return EconomyModel(target, DateTimeOffset.UtcNow);
    }

    private ServiceResult EconomyMutation(JsonObject request, string operation)
    {
        var profileId = JsonUtil.String(request, "profileId");
        if (string.IsNullOrWhiteSpace(profileId) || profileId != _store.ActiveProfileId) return Error(["The edited profile changed. Refresh before changing the Economy Assistant."], 409);
        var target = _store.ForProfile(profileId);
        lock (InventoryLock(profileId))
        {
            var now = DateTimeOffset.UtcNow;
            var model = EconomyModel(target, now);
            if (JsonUtil.String(request, "previewToken") != JsonUtil.String(model, "previewToken"))
                return Error(["The configuration or viewer inventory changed. Refresh the preview before continuing."], 409);
            var catalog = target.ReadProfileDataStrict(profileId, DataKeys.Catalog)!;
            var inventory = target.ReadProfileDataStrict(profileId, DataKeys.Inventory) ?? new JsonObject();
            var state = EconomyState(catalog);
            if (!catalog.ContainsKey(EconomyAssistantEngine.StateKey)) state["settings"] = model["settings"]!.DeepClone();
            if (operation == "settings")
            {
                var settings = new JsonObject { ["goal"] = request["goal"]?.DeepClone(), ["automatic"] = request["automatic"]?.DeepClone(), ["targetScrapPerDuplicate"] = request["targetScrapPerDuplicate"]?.DeepClone() };
                var errors = EconomyAssistantEngine.ValidateSettings(settings);
                if (errors.Count > 0) return Error(errors);
                state["settings"] = settings;
                ResetEconomySample(state, catalog, inventory, now, true);
                catalog[EconomyAssistantEngine.StateKey] = state;
                target.WriteAtomic(DataKeys.Catalog, catalog, "components", Timestamp());
            }
            else if (operation == "apply")
            {
                var changes = model["recommendations"]!.AsArray();
                if (changes.Count == 0) return Error(["There are no suggested changes to apply."]);
                ApplyEconomyChanges(target, catalog, inventory, state, changes, "manual", now);
            }
            else if (operation == "undo")
            {
                var entry = state["history"]!.AsArray().OfType<JsonObject>().LastOrDefault();
                if (entry is null || JsonUtil.String(entry, "id") != JsonUtil.String(request, "id") || JsonUtil.String(entry, "source") == "undo" || !ChangesMatch(catalog, entry["changes"] as JsonArray))
                    return Error(["This adjustment can no longer be undone safely because a newer edit changed its values."], 409);
                var reversed = new JsonArray();
                foreach (var change in entry["changes"]!.AsArray().OfType<JsonObject>())
                {
                    var reverse = (JsonObject)change.DeepClone();
                    reverse["before"] = change["after"]?.DeepClone(); reverse["after"] = change["before"]?.DeepClone();
                    reverse["beforeProbability"] = change["afterProbability"]?.DeepClone(); reverse["afterProbability"] = change["beforeProbability"]?.DeepClone();
                    reversed.Add(reverse);
                }
                state["settings"]!["automatic"] = false;
                ApplyEconomyChanges(target, catalog, inventory, state, reversed, "undo", now);
            }
            var result = EconomyModel(target, now); result["ok"] = true;
            return Ok(result);
        }
    }

    public ServiceResult SaveEconomyAssistantSettings(JsonObject request) => EconomyMutation(request, "settings");
    public ServiceResult ApplyEconomyAssistant(JsonObject request) => EconomyMutation(request, "apply");
    public ServiceResult UndoEconomyAssistant(JsonObject request) => EconomyMutation(request, "undo");

    private static bool ChangesMatch(JsonObject catalog, JsonArray? changes)
    {
        if (changes is null || changes.Count == 0) return false;
        foreach (var node in changes)
        {
            if (node is not JsonObject change || JsonUtil.String(change, "field") is not ("weight" or "salvageValue")) return false;
            var current = (catalog["collections"] as JsonObject)?[JsonUtil.String(change, "collectionKey")] as JsonObject;
            if (current is null || JsonUtil.String(current, "type", "permanent") != "permanent" || EconomyAssistantEngine.Number(current["weight"]) <= 0
                || !TryNumber(current[JsonUtil.String(change, "field")], out var value) || !TryNumber(change["after"], out var expected) || value != expected) return false;
        }
        return true;
    }

    private void ApplyEconomyChanges(IDataStore target, JsonObject catalog, JsonObject inventory, JsonObject state, JsonArray changes, string source, DateTimeOffset now)
    {
        foreach (var change in changes.OfType<JsonObject>())
        {
            var field = JsonUtil.String(change, "field");
            if (field is not ("weight" or "salvageValue")) throw new InvalidDataException("Unsupported Economy Assistant change.");
            var collection = catalog["collections"]![JsonUtil.String(change, "collectionKey")]!.AsObject();
            if (field == "salvageValue") collection[field] = checked((long)EconomyAssistantEngine.Number(change["after"]));
            else collection[field] = change["after"]?.DeepClone();
        }
        var history = state["history"]!.AsArray();
        history.Add(new JsonObject { ["id"] = Guid.NewGuid().ToString("N"), ["atUtc"] = now.UtcDateTime.ToString("O"), ["source"] = source,
            ["goal"] = state["settings"]!["goal"]?.DeepClone(), ["changes"] = changes.DeepClone() });
        while (history.Count > 50) history.RemoveAt(0);
        ResetEconomySample(state, catalog, inventory, now, false);
        catalog[EconomyAssistantEngine.StateKey] = state;
        var errors = ValidateConfiguration(catalog, target.ReadProfileDataStrict(target.ActiveProfileId, DataKeys.Boost));
        if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));
        target.WriteAtomic(DataKeys.Catalog, catalog, "components", Timestamp());
    }

    // Schedule only after the successful inventory commit. Assistant failures cannot trigger a refund.
    private void QueueAutomaticEconomyAdjustment(string profileId, JsonObject committedCatalog)
    {
        if ((committedCatalog[EconomyAssistantEngine.StateKey] as JsonObject)?["settings"] is not JsonObject settings || !JsonUtil.Bool(settings, "automatic")) return;
        if (!_economyPending.TryAdd(profileId, 0)) return;
        try
        {
            _ = Task.Run(() =>
            {
                try { RunAutomaticEconomyAdjustment(profileId, DateTimeOffset.UtcNow); }
                catch (Exception ex) { Console.Error.WriteLine("Economy Assistant skipped adjustment: " + ex.Message); }
                finally { _economyPending.TryRemove(profileId, out _); }
            });
        }
        catch (Exception ex) { _economyPending.TryRemove(profileId, out _); Console.Error.WriteLine("Economy Assistant could not schedule: " + ex.Message); }
    }

    internal bool RunAutomaticEconomyAdjustment(string profileId, DateTimeOffset now)
    {
        var target = _store.ForProfile(profileId);
        lock (InventoryLock(profileId))
        {
            var catalog = target.ReadProfileDataStrict(profileId, DataKeys.Catalog)!;
            var state = EconomyState(catalog);
            if (!JsonUtil.Bool(state["settings"] as JsonObject, "automatic")
                || !DateTimeOffset.TryParse(JsonUtil.String(state, "lastAdjustedAtUtc"), out var last) || now - last < TimeSpan.FromHours(24)) return false;
            var inventory = target.ReadProfileDataStrict(profileId, DataKeys.Inventory) ?? new JsonObject();
            var count = EconomyAssistantEngine.TrackedPulls(inventory);
            if (count < JsonUtil.Long(state, "lastSamplePulls") || count - JsonUtil.Long(state, "lastSamplePulls") < 100) return false;
            var model = EconomyModel(target, now);
            if (!JsonUtil.Bool(model["automatic"] as JsonObject, "eligible")) return false;
            ApplyEconomyChanges(target, catalog, inventory, state, model["recommendations"]!.AsArray(), "automatic", now);
            return true;
        }
    }
}
