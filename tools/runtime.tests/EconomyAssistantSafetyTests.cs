using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using CircuitOS.Runtime;

internal static class EconomyAssistantSafetyTests
{
    public static void Run()
    {
        var failures = new List<string>();
        Check("Assistant catalog failure cannot invalidate a saved redemption", FailureAfterPull, failures);
        Check("Queued auto adjustment runs once at the successful-pull threshold", QueueThreshold, failures);
        Check("Imported and restored catalogs cannot opt into automatic tuning", ImportRestoreOptIn, failures);
        Check("Profile switch cannot redirect a pending assistant adjustment", ProfilePinning, failures);
        Check("Manual catalog saves cannot reuse old pulls for auto eligibility", ManualSaveSample, failures);
        Check("Active events pause auto and event/zero collections remain untouched", EventSafety, failures);
        Check("Malformed assistant metadata is preserved without grants or writes", CorruptState, failures);
        if (failures.Count > 0) throw new Exception(string.Join(Environment.NewLine, failures));
    }

    private static void FailureAfterPull()
    {
        using var f = new Fixture();
        f.Enable(true);
        var catalog = f.Catalog();
        catalog[EconomyAssistantEngine.StateKey]!["lastSamplePulls"] = 0L;
        catalog[EconomyAssistantEngine.StateKey]!["lastAdjustedAtUtc"] = DateTimeOffset.UtcNow.AddDays(-3).ToString("O");
        f.Store.WriteProfileData("default", DataKeys.Catalog, catalog);
        var before = File.ReadAllBytes(f.CatalogPath);
        var countBefore = ItemCount(f.Inventory());
        var started = false;
        using (var held = new FileStream(f.CatalogPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = f.Service.DispatchRuntimeAction(new JsonObject { ["action"] = "redeem", ["profileId"] = "default", ["viewerId"] = "viewer", ["viewerName"] = "Viewer", ["rngSeed"] = 1 }, () => started = true);
            Require(result.Status == 200 && started && result.Body["messages"] is JsonArray { Count: > 0 }, "Saved redemption must still succeed and announce when assistant catalog replacement fails.");
            var pending = (ConcurrentDictionary<string, byte>)typeof(CircuitService).GetField("_economyPending", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            Require(SpinWait.SpinUntil(() => !pending.ContainsKey("default"), 5000), "Background adjustment should finish after its definite write failure.");
            Require(before.SequenceEqual(File.ReadAllBytes(f.CatalogPath)), "Failed catalog adjustment must preserve settings, values and history together.");
        }
        Require(ItemCount(f.Inventory()) == countBefore + 1, "Failed adjustment must not undo or duplicate the saved pull.");
        Require(JsonUtil.Long(f.Inventory()["viewer"]?["wallet"] as JsonObject, "scrap") == 123, "Assistant failure must not alter earned wallet.");
        Require(JsonUtil.Long(f.Inventory()["viewer"]?["achievementStats"] as JsonObject, "lifetimePulls") == 201, "Exactly one successful pull should be tracked.");
    }

    private static void ImportRestoreOptIn()
    {
        using var f = new Fixture();
        f.Enable(true);
        var module = f.Service.ExportModule().Body;
        foreach (var malformed in new[] { false, true })
        {
            var payload = (JsonObject)module.DeepClone();
            if (malformed) payload["catalog"]![EconomyAssistantEngine.StateKey] = new JsonArray("broken");
            var imported = f.Service.ImportModule(payload);
            Require(imported.Status == 200, "Imported catalog should discard assistant metadata, including malformed metadata.");
            var id = JsonUtil.String(imported.Body, "id");
            Require(!f.Store.ReadProfileDataStrict(id, DataKeys.Catalog)!.ContainsKey(EconomyAssistantEngine.StateKey), "Stranger's module must not import automatic opt-in/history.");
        }
        var originalInventory = f.Inventory().DeepClone();
        var backup = f.Store.WriteAtomic(DataKeys.Catalog, f.Catalog(), "components", "20990101_010000_001")!;
        var restored = f.Service.InvokeBackupOperation(new JsonObject { ["operation"] = "restore", ["fileName"] = Path.GetFileName(backup) });
        Require(restored.Status == 200, "Catalog restore should succeed.");
        Require(!f.Catalog().ContainsKey(EconomyAssistantEngine.StateKey), "Restore must not resume old opt-in.");
        Require(JsonNode.DeepEquals(originalInventory, f.Inventory()), "Import/restore assistant handling must not touch viewer data.");
    }

    private static void QueueThreshold()
    {
        using var f = new Fixture(); f.Enable(true);
        var inventory = f.Inventory(); inventory["viewer"]!["achievementStats"]!["lifetimePulls"] = 299L;
        f.Store.WriteProfileData("default", DataKeys.Inventory, inventory);
        var catalog = f.Catalog(); catalog[EconomyAssistantEngine.StateKey]!["lastAdjustedAtUtc"] = DateTimeOffset.UtcNow.AddDays(-3).ToString("O");
        f.Store.WriteProfileData("default", DataKeys.Catalog, catalog);
        var before = ItemCount(f.Inventory());
        var pending = (ConcurrentDictionary<string, byte>)typeof(CircuitService).GetField("_economyPending", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        for (var i = 0; i < 2; i++)
        {
            var result = f.Service.DispatchRuntimeAction(new JsonObject { ["action"] = "redeem", ["profileId"] = "default", ["viewerId"] = "viewer", ["viewerName"] = "Viewer", ["rngSeed"] = 1 });
            Require(result.Status == 200, "Threshold pull must save normally.");
            Require(SpinWait.SpinUntil(() => !pending.ContainsKey("default"), 5000), "Queued automatic adjustment must finish.");
            var state = f.Catalog()[EconomyAssistantEngine.StateKey]!.AsObject();
            Require(state["history"] is JsonArray { Count: 1 }, "Threshold should create one adjustment; the next pull must not repeat it.");
            Require(JsonUtil.String(state["history"]![0] as JsonObject, "source") == "automatic", "Queued adjustment must be audited as automatic.");
            Require(JsonUtil.Long(state, "lastSamplePulls") == 300, "Only the first threshold pull should reset the sample.");
        }
        Require(ItemCount(f.Inventory()) == before + 2, "Automatic tuning must not add, remove or repeat viewer items.");
        Require(JsonUtil.Long(f.Inventory()["viewer"]?["wallet"] as JsonObject, "scrap") == 123, "Automatic tuning must not alter earned money.");
    }

    private static void ProfilePinning()
    {
        using var f = new Fixture();
        f.Enable(false);
        f.Store.CreateProfile("other", "Other");
        foreach (var key in new[] { DataKeys.Catalog, DataKeys.Profile, DataKeys.Boost, DataKeys.Inventory })
            f.Store.WriteProfileData("other", key, f.Store.ReadProfileDataStrict("default", key)!);
        var beforeOther = f.Store.ReadProfileDataStrict("other", DataKeys.Catalog)!.DeepClone();
        var request = Request(f.Service.GetEconomyAssistant());
        var gate = typeof(CircuitService).GetMethod("InventoryLock", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { "default" })!;
        ServiceResult? result = null; Exception? error = null;
        var thread = new Thread(() => { try { result = f.Service.ApplyEconomyAssistant(request); } catch (Exception ex) { error = ex; } });
        lock (gate)
        {
            thread.Start();
            Require(SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, 5000), "Apply must reach the pinned lock.");
            f.Store.SwitchProfile("other");
        }
        Require(thread.Join(5000), "Pending assistant mutation must finish.");
        if (error is not null) throw error;
        Require(result?.Status is 200 or 409, "Pending mutation should either finish against original target or reject the switch.");
        Require(JsonNode.DeepEquals(beforeOther, f.Store.ReadProfileDataStrict("other", DataKeys.Catalog)), "New editing profile must never receive original profile's adjustment.");
        Require(f.Service.ApplyEconomyAssistant(request).Status == 409, "Old profile request cannot be replayed in the new profile.");
    }

    private static void ManualSaveSample()
    {
        using var f = new Fixture();
        f.Enable(true);
        var inventory = f.Inventory(); inventory["viewer"]!["achievementStats"]!["lifetimePulls"] = 400;
        f.Store.WriteProfileData("default", DataKeys.Inventory, inventory);
        var current = f.Service.GetConfiguration();
        for (var i = 0; i < 2; i++)
        {
            var saved = f.Service.SaveConfiguration(new JsonObject { ["profileId"] = "default", ["expectedRevision"] = current["revision"]!.DeepClone(), ["components"] = current["components"]!.DeepClone(), ["boost"] = current["boost"]!.DeepClone() });
            Require(saved.Status == 200, "Unchanged manual save should succeed with current revision.");
            Require(!f.Service.RunAutomaticEconomyAdjustment("default", DateTimeOffset.UtcNow.AddDays(2)), "Resetting the baseline must require new pulls, even after cooldown.");
            current = f.Service.GetConfiguration();
        }
    }

    private static void EventSafety()
    {
        using var f = new Fixture();
        var catalog = f.Catalog();
        var activeEvent = (JsonObject)catalog["collections"]!["rare"]!.DeepClone();
        activeEvent["type"] = "event"; activeEvent["enabled"] = true;
        activeEvent["activeFromUtc"] = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
        activeEvent["activeUntilUtc"] = DateTimeOffset.UtcNow.AddDays(10).ToString("O");
        activeEvent["parts"] = new JsonArray(new JsonObject { ["id"] = "event_item", ["name"] = "Event item" });
        catalog["collections"]!["event"] = activeEvent;
        f.Store.WriteProfileData("default", DataKeys.Catalog, catalog);
        f.Enable(true);
        var beforeEvent = f.Catalog()["collections"]!["event"]!.DeepClone();
        var beforeZero = f.Catalog()["collections"]!["off"]!.DeepClone();
        var inventory = f.Inventory(); inventory["viewer"]!["achievementStats"]!["lifetimePulls"] = 400;
        f.Store.WriteProfileData("default", DataKeys.Inventory, inventory);
        Require(!f.Service.RunAutomaticEconomyAdjustment("default", DateTimeOffset.UtcNow.AddDays(2)), "Active event must pause otherwise eligible automatic changes.");
        Require(f.Service.ApplyEconomyAssistant(Request(f.Service.GetEconomyAssistant())).Status == 200, "Manual preview should remain available with limitations.");
        Require(JsonNode.DeepEquals(beforeEvent, f.Catalog()["collections"]!["event"]), "Manual assistant must preserve event collection exactly.");
        Require(JsonNode.DeepEquals(beforeZero, f.Catalog()["collections"]!["off"]), "Manual assistant must preserve disabled zero-weight collection exactly.");
    }

    private static void CorruptState()
    {
        foreach (var field in new[] { "settings", "baselineWeights", "history", "lastSamplePulls", "lastAdjustedAtUtc" })
        {
            using var f = new Fixture(); f.Enable(true);
            var catalog = f.Catalog(); catalog[EconomyAssistantEngine.StateKey]![field] = null;
            f.Store.WriteProfileData("default", DataKeys.Catalog, catalog);
            var before = File.ReadAllBytes(f.CatalogPath); var inventory = f.Inventory().DeepClone();
            var rejected = false;
            try { f.Service.GetEconomyAssistant(); } catch (InvalidDataException) { rejected = true; }
            Require(rejected, "Malformed assistant " + field + " must reject instead of infer/default.");
            Require(before.SequenceEqual(File.ReadAllBytes(f.CatalogPath)) && JsonNode.DeepEquals(inventory, f.Inventory()), "Rejected GET must not repair metadata or change viewer data.");
        }
    }

    private static JsonObject Request(JsonObject model) => new() { ["profileId"] = model["profileId"]!.DeepClone(), ["previewToken"] = model["previewToken"]!.DeepClone() };
    private static long ItemCount(JsonObject inventory) => inventory["viewer"]!["components"]!.AsObject().Sum(p => JsonUtil.Long(new JsonObject { ["value"] = p.Value!.DeepClone() }, "value"));
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Check(string name, Action test, List<string> failures) { try { test(); Console.WriteLine("PASS: " + name); } catch (Exception ex) { failures.Add(name + ": " + ex.Message); Console.WriteLine("FAIL: " + failures[^1]); } }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "CircuitOS-economy-safety-" + Guid.NewGuid().ToString("N"));
        public LocalFileDataStore Store { get; }
        public CircuitService Service { get; }
        public string CatalogPath => Path.Combine(Root, "profiles", "default", "components.json");
        public Fixture()
        {
            Store = new LocalFileDataStore(Root); Service = new CircuitService(Store);
            var profile = Service.GetSystemProfile()["profile"]!.DeepClone(); profile!["redeemDupProtectionTurns"] = 0; profile["redeemCooldownSeconds"] = 0;
            Store.WriteProfileData("default", DataKeys.Profile, profile);
            var collections = new JsonObject();
            foreach (var (key, weight, salvage) in new[] { ("common", 80, 5), ("rare", 20, 20), ("off", 0, 30) })
                collections[key] = new JsonObject { ["displayName"] = key, ["type"] = "permanent", ["weight"] = weight, ["salvageValue"] = salvage, ["parts"] = new JsonArray(new JsonObject { ["id"] = key + "_a", ["name"] = key + " A" }, new JsonObject { ["id"] = key + "_b", ["name"] = key + " B" }) };
            Store.WriteProfileData("default", DataKeys.Catalog, new JsonObject { ["schemaVersion"] = 1, ["collections"] = collections });
            Store.WriteProfileData("default", DataKeys.Boost, new JsonObject { ["enabled"] = false });
            Store.WriteProfileData("default", DataKeys.Inventory, new JsonObject { ["viewer"] = new JsonObject { ["displayName"] = "Viewer", ["components"] = new JsonObject { ["common_a"] = 3, ["common_b"] = 1 }, ["wallet"] = new JsonObject { ["scrap"] = 123 }, ["achievementStats"] = new JsonObject { ["lifetimePulls"] = 200L, ["trackingStartedAtUtc"] = DateTimeOffset.UtcNow.ToString("O") } } });
        }
        public void Enable(bool automatic)
        {
            var request = Request(Service.GetEconomyAssistant()); request["goal"] = "relaxed"; request["automatic"] = automatic; request["targetScrapPerDuplicate"] = 50;
            Require(Service.SaveEconomyAssistantSettings(request).Status == 200, "Fixture settings must save.");
        }
        public JsonObject Catalog() => Store.ReadProfileDataStrict("default", DataKeys.Catalog)!;
        public JsonObject Inventory() => Store.ReadProfileDataStrict("default", DataKeys.Inventory)!;
        public void Dispose() => Directory.Delete(Root, true);
    }
}
