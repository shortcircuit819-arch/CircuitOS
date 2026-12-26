using System.Text.Json.Nodes;
using CircuitOS.Runtime;

internal static class EconomyAssistantTests
{
    public static void Run()
    {
        using var fixture = new Fixture();
        var beforeInventory = fixture.Inventory().ToJsonString();
        var beforeCatalog = fixture.Catalog().ToJsonString();
        var preview = fixture.Service.GetEconomyAssistant();
        Require(!JsonUtil.Bool(preview["settings"] as JsonObject, "automatic"), "Automation defaults off.");
        Require(fixture.Catalog().ToJsonString() == beforeCatalog && fixture.Inventory().ToJsonString() == beforeInventory, "GET is read-only.");
        var stale = fixture.Service.GetConfiguration();
        var settings = Request(preview); settings["goal"] = "relaxed"; settings["automatic"] = false; settings["targetScrapPerDuplicate"] = 50;
        Require(fixture.Service.SaveEconomyAssistantSettings(settings).Status == 200, "Save settings succeeds.");
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var localizedCatalog = fixture.Catalog();
            localizedCatalog["collections"]!["common"]!["weight"] = 80.5;
            localizedCatalog["collections"]!["rare"]!["weight"] = 19.5;
            localizedCatalog[EconomyAssistantEngine.StateKey]!["baselineWeights"]!["common"] = 80.5;
            localizedCatalog[EconomyAssistantEngine.StateKey]!["baselineWeights"]!["rare"] = 19.5;
            fixture.Store.WriteProfileData("default", DataKeys.Catalog, localizedCatalog);
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            Require(fixture.Service.GetEconomyAssistant()["recommendations"] is JsonArray, "Fractional JSON baselines work with a French locale.");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
            var restoredCatalog = fixture.Catalog();
            restoredCatalog["collections"]!["common"]!["weight"] = 80;
            restoredCatalog["collections"]!["rare"]!["weight"] = 20;
            restoredCatalog[EconomyAssistantEngine.StateKey]!["baselineWeights"]!["common"] = 80;
            restoredCatalog[EconomyAssistantEngine.StateKey]!["baselineWeights"]!["rare"] = 20;
            fixture.Store.WriteProfileData("default", DataKeys.Catalog, restoredCatalog);
        }
        var model = fixture.Service.GetEconomyAssistant();
        var changes = model["recommendations"]!.AsArray();
        Require(changes.Count > 0, "Configured goal offers suggestions.");
        foreach (var row in changes.OfType<JsonObject>())
        {
            var before = EconomyAssistantEngine.Number(row["before"]); var after = EconomyAssistantEngine.Number(row["after"]);
            Require(JsonUtil.String(row, "collectionKey") != "off", "Disabled collection stays excluded.");
            Require(Math.Abs(after - before) <= (JsonUtil.String(row, "field") == "weight" ? before * .100001 : Math.Max(1, before * .2)), "Changes are gradual.");
        }
        var applied = fixture.Service.ApplyEconomyAssistant(Request(model));
        Require(applied.Status == 200, "Apply succeeds.");
        Require(fixture.Inventory().ToJsonString() == beforeInventory, "Assistant never changes inventory, earned wallet or badges.");
        Require(Math.Abs(SumWeights(fixture.Catalog()) - SumWeights(JsonNode.Parse(beforeCatalog)!.AsObject())) < .000001, "Permanent weight sum is conserved.");
        Require(fixture.Service.ApplyEconomyAssistant(Request(model)).Status == 409, "Old preview cannot replay.");
        var oldSave = new JsonObject { ["profileId"] = "default", ["expectedRevision"] = stale["revision"]!.DeepClone(), ["components"] = stale["components"]!.DeepClone(), ["boost"] = stale["boost"]!.DeepClone() };
        Require(fixture.Service.SaveConfiguration(oldSave).Status == 409, "Old general editor cannot overwrite assistant changes.");
        var undoRequest = Request(applied.Body); undoRequest["id"] = applied.Body["history"]![0]!["id"]!.DeepClone();
        Require(fixture.Service.UndoEconomyAssistant(undoRequest).Status == 200, "Latest change safely undoes.");
        Require(JsonNode.DeepEquals(fixture.Catalog()["collections"], JsonNode.Parse(beforeCatalog)!["collections"]), "Undo restores only adjusted configuration values.");
        Require(!JsonUtil.Bool(fixture.Service.GetEconomyAssistant()["settings"] as JsonObject, "automatic"), "Undo pauses automation.");

        model = fixture.Service.GetEconomyAssistant(); settings = Request(model); settings["goal"] = "relaxed"; settings["automatic"] = true; settings["targetScrapPerDuplicate"] = 50;
        Require(fixture.Service.SaveEconomyAssistantSettings(settings).Status == 200, "Enable automatic settings.");
        Require(!fixture.Service.RunAutomaticEconomyAdjustment("default", DateTimeOffset.UtcNow.AddDays(2)), "Historical pulls do not satisfy new sample.");
        var inventory = fixture.Inventory(); inventory["viewer"]!["achievementStats"]!["lifetimePulls"] = 300;
        fixture.Store.WriteProfileData("default", DataKeys.Inventory, inventory);
        Require(!fixture.Service.RunAutomaticEconomyAdjustment("default", DateTimeOffset.UtcNow), "Cooldown blocks immediate adjustment.");
        Require(fixture.Service.RunAutomaticEconomyAdjustment("default", DateTimeOffset.UtcNow.AddDays(2)), "New sample plus cooldown permits automatic adjustment.");
        Require(!fixture.Service.RunAutomaticEconomyAdjustment("default", DateTimeOffset.UtcNow.AddDays(4)), "One sample cannot fund repeated adjustments.");
        var automatic = fixture.Service.GetEconomyAssistant();
        Require(JsonUtil.String(automatic["history"]![0] as JsonObject, "source") == "automatic", "Automatic adjustment is audited.");

        // Modifiers and corrupt data must never become made-up ownership evidence.
        var catalog = fixture.Catalog(); var state = catalog[EconomyAssistantEngine.StateKey]!.AsObject();
        state["lastSamplePulls"] = 0; state["lastAdjustedAtUtc"] = DateTimeOffset.UtcNow.AddDays(-3).ToString("O");
        var profile = fixture.Store.ReadProfileDataStrict("default", DataKeys.Profile)!;
        profile["redeemDupProtectionTurns"] = 3;
        var plan = EconomyAssistantEngine.Plan(catalog, inventory, profile, new JsonObject { ["enabled"] = false }, DateTimeOffset.UtcNow);
        Require(!JsonUtil.Bool(plan["automatic"] as JsonObject, "eligible"), "Dup protection pauses automatic changes.");
        profile["redeemDupProtectionTurns"] = 0;
        plan = EconomyAssistantEngine.Plan(catalog, inventory, profile, new JsonObject { ["enabled"] = true }, DateTimeOffset.UtcNow);
        Require(!JsonUtil.Bool(plan["automatic"] as JsonObject, "eligible"), "Featured boost pauses automatic changes.");
        inventory["viewer"]!["components"] = "broken";
        try { EconomyAssistantEngine.Plan(catalog, inventory, profile, new JsonObject(), DateTimeOffset.UtcNow); throw new Exception("Corrupt holdings accepted."); }
        catch (InvalidDataException) { }
        var validInventory = fixture.Inventory();
        state["history"]![0]!["changes"]![0]!["before"] = "broken";
        fixture.Store.WriteProfileData("default", DataKeys.Catalog, catalog);
        try { fixture.Service.GetEconomyAssistant(); throw new Exception("Corrupt history accepted."); }
        catch (InvalidDataException) { }
        Require(JsonNode.DeepEquals(validInventory, fixture.Inventory()), "Corrupt assistant history cannot affect inventory.");
        Console.WriteLine("PASS: Economy Assistant read-only previews, bounded proposals, atomic audit/undo, stale editor protection, auto gates and corrupt-data safety");
    }

    private static double SumWeights(JsonObject catalog) => catalog["collections"]!.AsObject().Sum(p => EconomyAssistantEngine.Number(p.Value!["weight"]));
    private static JsonObject Request(JsonObject model) => new() { ["profileId"] = model["profileId"]!.DeepClone(), ["previewToken"] = model["previewToken"]!.DeepClone() };
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "CircuitOS-economy-" + Guid.NewGuid().ToString("N"));
        public LocalFileDataStore Store { get; }
        public CircuitService Service { get; }
        public Fixture()
        {
            Store = new LocalFileDataStore(Root); Service = new CircuitService(Store);
            var profile = Service.GetSystemProfile()["profile"]!.DeepClone(); profile!["redeemDupProtectionTurns"] = 0;
            Store.WriteProfileData("default", DataKeys.Profile, profile);
            var collections = new JsonObject();
            foreach (var (key, weight, salvage) in new[] { ("common", 80, 5), ("rare", 20, 20), ("off", 0, 30) })
                collections[key] = new JsonObject { ["displayName"] = key, ["type"] = "permanent", ["weight"] = weight, ["salvageValue"] = salvage,
                    ["parts"] = new JsonArray(new JsonObject { ["id"] = key + "_a", ["name"] = key + " A" }, new JsonObject { ["id"] = key + "_b", ["name"] = key + " B" }) };
            Store.WriteProfileData("default", DataKeys.Catalog, new JsonObject { ["schemaVersion"] = 1, ["collections"] = collections });
            Store.WriteProfileData("default", DataKeys.Boost, new JsonObject { ["enabled"] = false });
            Store.WriteProfileData("default", DataKeys.Inventory, new JsonObject { ["viewer"] = new JsonObject { ["displayName"] = "Viewer", ["components"] = new JsonObject { ["common_a"] = 3, ["common_b"] = 1 },
                ["wallet"] = new JsonObject { ["scrap"] = 123 }, ["achievements"] = new JsonObject { ["old"] = new JsonObject { ["name"] = "Old badge" } },
                ["achievementStats"] = new JsonObject { ["lifetimePulls"] = 200, ["trackingStartedAtUtc"] = DateTimeOffset.UtcNow.ToString("O") } } });
        }
        public JsonObject Catalog() => Store.ReadProfileDataStrict("default", DataKeys.Catalog)!;
        public JsonObject Inventory() => Store.ReadProfileDataStrict("default", DataKeys.Inventory)!;
        public void Dispose() => Directory.Delete(Root, true);
    }
}
