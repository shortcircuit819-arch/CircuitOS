using System.Reflection;
using System.Text.Json.Nodes;
using CircuitOS.Runtime;

internal static class ScrapLedgerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-26T12:00:00Z");

    public static void Run()
    {
        var failures = new List<string>();
        Check("Scrap change moves balance and history together", RecordsChange, failures);
        Check("Existing balance gets one honest opening entry", OpeningEntry, failures);
        Check("Balance changed without an entry is reported, not hidden", UntrackedChange, failures);
        Check("Scrap history is bounded per viewer", HistoryIsBounded, failures);
        Check("Rejected Scrap changes leave the viewer untouched", RejectedChangesDoNotMutate, failures);
        Check("Achievement rewards are recorded one entry each", AchievementRewards, failures);
        Check("Startup opens history for old inventories once and keeps balances", OldInventoryMigration, failures);
        Check("Salvage on an old inventory saves balance and history in one write", SalvageCommits, failures);
        Check("Failed inventory write saves neither balance nor history", FailedWriteSavesNothing, failures);
        Check("Concurrent salvage and pulls never lose an entry", ConcurrentChanges, failures);
        Check("A pull waits for a file that is briefly in use", BusyInventory, failures);
        Check("Backup restore returns balance and history together", BackupRestore, failures);
        Check("Restoring a backup from before history still works", OldBackupRestore, failures);
        Check("Module export and import never carry viewer history", ModulesExcludeHistory, failures);
        if (failures.Count > 0) throw new Exception(string.Join(Environment.NewLine, failures));
    }

    private static void RecordsChange()
    {
        var viewer = new JsonObject();
        Require(ScrapLedger.Record(viewer, 5, "gift-received", Now, "From Alice") == 5, "Record must return the new balance.");
        Require(ScrapLedger.Record(viewer, -2, "gift-sent", Now.AddMinutes(1)) == 3, "Negative amounts must spend.");
        Require(Balance(viewer) == 3, "Wallet must hold the new balance.");
        var history = History(viewer);
        Require(history.Count == 2, "A new viewer has no opening entry, only real changes.");
        Require(JsonNode.DeepEquals(history[0], new JsonObject { ["atUtc"] = Now.UtcDateTime.ToString("O"), ["amount"] = 5L, ["reason"] = "gift-received", ["balance"] = 5L, ["detail"] = "From Alice" }),
            "Entry must hold time, amount, reason, balance and detail: " + history[0]);
        Require(Entry(history, 1) == ("gift-sent", -2, 3) && !((JsonObject)history[1]!).ContainsKey("detail"), "Spending entry should be signed, without an empty detail.");
        ScrapLedger.Record(viewer, 0, "gift-sent", Now);
        Require(History(viewer).Count == 2, "Zero is not a change.");
        ScrapLedger.Record(viewer, 1, "gift-received", Now, new string('x', ScrapLedger.MaxDetailLength - 1) + "🎁");
        var detail = History(viewer)[2]!["detail"]!.GetValue<string>();
        Require(detail == new string('x', ScrapLedger.MaxDetailLength - 1), "Long detail must be cut without splitting an emoji.");
        Require(ScrapLedger.Recent(viewer)[0]!["balance"]!.GetValue<long>() == 4, "Recent must be newest first.");
    }

    private static void OpeningEntry()
    {
        var viewer = Parse("{\"wallet\":{\"scrap\":\"12\"}}");
        ScrapLedger.Record(viewer, 3, ScrapLedger.Salvage, Now);
        Require(Balance(viewer) == 15 && History(viewer).Count == 2, "Opening entry plus the change.");
        Require(Entry(History(viewer), 0) == (ScrapLedger.Opening, 0, 12), "Opening entry must state the balance without claiming it was earned.");
        Require(Entry(History(viewer), 1) == (ScrapLedger.Salvage, 3, 15), "Change must follow the opening entry.");
        var neverHadScrap = Parse("{\"components\":{\"a\":1}}");
        var before = neverHadScrap.ToJsonString();
        ScrapLedger.SyncHistory(neverHadScrap, Now);
        Require(neverHadScrap.ToJsonString() == before, "A viewer without a wallet must not gain records.");
    }

    private static void UntrackedChange()
    {
        var viewer = new JsonObject();
        ScrapLedger.Record(viewer, 10, ScrapLedger.Salvage, Now);
        viewer["wallet"]!["scrap"] = 4;
        ScrapLedger.Record(viewer, 1, ScrapLedger.Salvage, Now);
        Require(Balance(viewer) == 5, "The wallet stays authoritative.");
        Require(Entry(History(viewer), 1) == (ScrapLedger.Untracked, -6, 4), "The gap must be visible.");
        Require(Entry(History(viewer), 2) == (ScrapLedger.Salvage, 1, 5), "The new change follows the gap.");
    }

    private static void HistoryIsBounded()
    {
        var viewer = Parse("{\"wallet\":{\"scrap\":100}}");
        for (var i = 0; i < ScrapLedger.MaxEntries * 3; i++) ScrapLedger.Record(viewer, 1, ScrapLedger.Salvage, Now.AddSeconds(i));
        var history = History(viewer);
        Require(ScrapLedger.MaxEntries == 50 && history.Count == 50, "History must stop at the documented limit.");
        Require(Entry(history, 49).Balance == 250 && Entry(history, 0).Balance == 201, "The newest entries must be kept, in order.");
        Require(Balance(viewer) == 250, "Trimming must not affect the balance.");
    }

    private static void RejectedChangesDoNotMutate()
    {
        void Rejects<T>(string json, long amount, string reason = "test") where T : Exception
        {
            var viewer = Parse(json);
            var before = viewer.ToJsonString();
            try { ScrapLedger.Record(viewer, amount, reason, Now); }
            catch (T) { Require(viewer.ToJsonString() == before, "Rejected change mutated " + json); return; }
            throw new Exception("Accepted invalid change on " + json);
        }
        Rejects<InvalidOperationException>("{\"wallet\":{\"scrap\":5}}", -6);
        Rejects<InvalidOperationException>("{}", -1);
        Rejects<OverflowException>("{\"wallet\":{\"scrap\":9223372036854775807}}", 1);
        Rejects<ArgumentException>("{}", 1, " ");
        Rejects<ArgumentException>("{}", 1, ScrapLedger.Opening);
        foreach (var broken in new[] { "{\"wallet\":null}", "{\"wallet\":[]}", "{\"wallet\":{\"scrap\":-1}}", "{\"wallet\":{\"scrap\":\"oops\"}}", "{\"wallet\":{\"scrap\":null}}",
            "{\"scrapHistory\":null}", "{\"scrapHistory\":{}}", "{\"scrapHistory\":[null]}", "{\"scrapHistory\":[{\"balance\":\"oops\"}]}" })
            Rejects<InvalidDataException>(broken, 1);
    }

    private static void AchievementRewards()
    {
        var catalog = Parse("{\"collections\":{\"set\":{\"displayName\":\"Set\",\"parts\":[{\"id\":\"a\"}]}}}");
        var settings = AchievementEngine.DefaultSettings();
        settings["defaultReward"] = 2;
        var viewer = Parse("{\"components\":{\"a\":1},\"wallet\":{\"scrap\":5}}");
        AchievementEngine.Evaluate(catalog, viewer, settings, Now, false);
        var history = History(viewer);
        Require(history.Count == 5 && Balance(viewer) == 13, "Opening entry plus four rewards.");
        Require(Entry(history, 1) == (ScrapLedger.Achievement, 2, 7) && Entry(history, 4) == (ScrapLedger.Achievement, 2, 13), "Each reward keeps its own running balance.");
        Require(history[1]!["detail"]!.GetValue<string>() == "Set: First item", "The reward must name its achievement.");
        settings["defaultReward"] = 0;
        var unpaid = Parse("{\"components\":{\"a\":1}}");
        Require(AchievementEngine.Evaluate(catalog, unpaid, settings, Now, false).Count == 4 && !unpaid.ContainsKey("scrapHistory") && !unpaid.ContainsKey("wallet"),
            "Badges without a reward are not Scrap changes.");
    }

    private static void OldInventoryMigration()
    {
        using var fixture = new Fixture();
        fixture.Service.InitializeAchievements();
        var viewer = fixture.Viewer();
        Require(Balance(viewer) == 7 && History(viewer).Count == 1 && Entry(History(viewer), 0) == (ScrapLedger.Opening, 0, 7), "Old viewers keep their balance and start with it.");
        Require(!fixture.Viewer("newcomer").ContainsKey("scrapHistory"), "A viewer who never had Scrap gets no invented entry.");
        var before = File.ReadAllBytes(fixture.InventoryPath);
        fixture.Service.InitializeAchievements();
        Require(before.SequenceEqual(File.ReadAllBytes(fixture.InventoryPath)), "Restarting must not add another opening entry.");
        var rows = fixture.Service.GetInventoryAnalytics()["viewers"]!.AsArray().OfType<JsonObject>().ToDictionary(row => JsonUtil.String(row, "id"));
        Require(rows["viewer"]["scrapHistory"]!.AsArray().Count == 1 && rows["newcomer"]["scrapHistory"]!.AsArray().Count == 0, "The admin screen must receive each viewer's history.");
        Require(before.SequenceEqual(File.ReadAllBytes(fixture.InventoryPath)), "Viewing history must not write.");
    }

    private static void SalvageCommits()
    {
        using var fixture = new Fixture();
        var backups = fixture.InventoryBackups().Length;
        fixture.Salvage();
        var viewer = fixture.Viewer();
        Require(Balance(viewer) == 11 && Entry(History(viewer), 0) == (ScrapLedger.Opening, 0, 7) && Entry(History(viewer), 1) == (ScrapLedger.Salvage, 4, 11), "Salvage must persist its balance and history.");
        Require(History(viewer)[1]!["detail"]!.GetValue<string>().Contains("2 extra") && History(viewer)[1]!["detail"]!.GetValue<string>().Contains("from all collections"), "Salvage detail must say what was converted.");
        Require(fixture.InventoryBackups().Length == backups + 1, "Balance and history must take exactly one inventory write.");
        fixture.Salvage();
        Require(History(fixture.Viewer()).Count == 2, "Nothing left to salvage means no new entry.");
        fixture.Pull();
        Require(JsonNode.DeepEquals(History(viewer), History(fixture.Viewer())), "A pull without a reward must preserve history.");
    }

    private static void FailedWriteSavesNothing()
    {
        using var fixture = new Fixture();
        var failing = new CircuitService(FailingInventoryStore.Wrap(fixture.Store));
        var before = File.ReadAllBytes(fixture.InventoryPath);
        Exception? error = null;
        try { failing.DispatchRuntimeAction(Fixture.SalvageRequest()); } catch (IOException ex) { error = ex; }
        Require(error is not null, "The write failure must surface.");
        Require(before.SequenceEqual(File.ReadAllBytes(fixture.InventoryPath)), "Nothing may be saved.");
        fixture.Salvage();
        Require(Balance(fixture.Viewer()) == 11 && History(fixture.Viewer()).Count == 2, "Retry must pay and record once.");
    }

    private static void ConcurrentChanges()
    {
        using var fixture = new Fixture();
        Parallel.For(0, 24, i => { if (i % 2 == 0) fixture.Pull(); else fixture.Salvage(); });
        fixture.Salvage();
        var viewer = fixture.Viewer();
        var history = History(viewer);
        long running = Entry(history, 0).Balance;
        for (var i = 1; i < history.Count; i++)
        {
            Require(Entry(history, i).Reason == ScrapLedger.Salvage, "No change may bypass the history.");
            running += Entry(history, i).Amount;
            Require(running == Entry(history, i).Balance, "Every entry must continue from the one before.");
        }
        // 12 pulls and 4 starting copies across 2 items, each reduced to one copy, at 2 Scrap apiece.
        Require(running == Balance(viewer) && running == 7 + (12 + 4 - 2) * 2, "The last entry must equal the wallet and every duplicate must be paid: " + running);
    }

    private static void BusyInventory()
    {
        // Only Windows refuses a file that another program holds open.
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        foreach (var share in new[] { FileShare.None, FileShare.Read })
        {
            var held = new FileStream(fixture.InventoryPath, FileMode.Open, FileAccess.Read, share);
            var release = Task.Run(async () => { await Task.Delay(300); held.Dispose(); });
            try { fixture.Pull(); }
            finally { release.Wait(); }
        }
        Require(fixture.Viewer()["components"]!.AsObject().Sum(item => item.Value!.GetValue<long>()) == 6, "Both pulls must be saved.");
    }

    private static void BackupRestore()
    {
        using var fixture = new Fixture();
        fixture.Salvage();
        var saved = fixture.Viewer();
        var known = fixture.InventoryBackups().ToHashSet();
        fixture.Pull();
        var backup = Path.GetFileName(fixture.InventoryBackups().Single(path => !known.Contains(path)));
        var inventory = fixture.Inventory();
        ScrapLedger.Record((JsonObject)inventory["viewer"]!, 100, "test", Now);
        fixture.Store.WriteProfileData("default", DataKeys.Inventory, inventory);
        fixture.Restore(backup);
        Require(JsonNode.DeepEquals(saved, fixture.Viewer()), "Restore must bring back the matching balance and history.");
        ScrapLedger.Record(saved, 1, "test", Now);
        Require(Entry(History(saved), 2) == ("test", 1, 12), "A restored history must continue without a gap.");
    }

    private static void OldBackupRestore()
    {
        using var fixture = new Fixture();
        var known = fixture.InventoryBackups().ToHashSet();
        fixture.Salvage();
        var backup = Path.GetFileName(fixture.InventoryBackups().Single(path => !known.Contains(path)));
        fixture.Restore(backup);
        Require(Balance(fixture.Viewer()) == 7 && !fixture.Viewer().ContainsKey("scrapHistory"), "The old backup must be restored as it was.");
        fixture.Salvage();
        Require(Entry(History(fixture.Viewer()), 0) == (ScrapLedger.Opening, 0, 7) && Balance(fixture.Viewer()) == 11, "The next change must open history from the restored balance.");
    }

    private static void ModulesExcludeHistory()
    {
        using var fixture = new Fixture();
        fixture.Salvage();
        var before = File.ReadAllBytes(fixture.InventoryPath);
        var exported = fixture.Service.ExportModule();
        Require(exported.Status == 200 && !exported.Body.ToJsonString().Contains("scrapHistory"), "A shared module must not contain viewer history.");
        var imported = fixture.Service.ImportModule((JsonObject)exported.Body.DeepClone());
        Require(imported.Status == 200, "Module must still import: " + imported.Body);
        Require(fixture.Store.ReadProfileDataStrict(JsonUtil.String(imported.Body, "id"), DataKeys.Inventory) is null or { Count: 0 }, "The imported profile must start without viewers.");
        Require(before.SequenceEqual(File.ReadAllBytes(fixture.InventoryPath)), "Import must not touch the original inventory.");
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
    private static long Balance(JsonObject viewer) => JsonUtil.Long(viewer["wallet"] as JsonObject, "scrap");
    private static JsonArray History(JsonObject viewer) => viewer["scrapHistory"]!.AsArray();
    private static (string Reason, long Amount, long Balance) Entry(JsonArray history, int index)
    {
        var entry = (JsonObject)history[index]!;
        return (JsonUtil.String(entry, "reason"), JsonUtil.Long(entry, "amount"), JsonUtil.Long(entry, "balance"));
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Check(string name, Action action, List<string> failures)
    {
        try { action(); Console.WriteLine("PASS: " + name); }
        catch (Exception ex) { failures.Add(name + ": " + ex.Message); Console.WriteLine("FAIL: " + failures[^1]); }
    }

    // The real store, except that saving inventory fails.
    public class FailingInventoryStore : DispatchProxy
    {
        private IDataStore _inner = null!;
        internal static IDataStore Wrap(IDataStore inner)
        {
            var proxy = Create<IDataStore, FailingInventoryStore>();
            ((FailingInventoryStore)(object)proxy)._inner = inner;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IDataStore.WriteProfileData) && (string)args![1]! == DataKeys.Inventory) throw new IOException("Disk is full.");
            return method.Invoke(_inner, args);
        }
    }

    // An inventory saved by 1.1: a wallet, and no history anywhere.
    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "CircuitOS-scrap-ledger-" + Guid.NewGuid().ToString("N"));
        public LocalFileDataStore Store { get; }
        public CircuitService Service { get; }
        public string InventoryPath => Path.Combine(_root, "profiles", "default", "inventory.json");
        public Fixture()
        {
            Store = new LocalFileDataStore(_root);
            Service = new CircuitService(Store);
            var profile = (JsonObject)Service.GetSystemProfile()["profile"]!.DeepClone();
            profile["redeemCooldownSeconds"] = 0;
            Store.WriteProfileData("default", DataKeys.Profile, profile);
            Store.WriteProfileData("default", DataKeys.Catalog, Parse("""
                {"schemaVersion":1,"collections":{"starter":{"displayName":"Starter","type":"permanent","weight":100,"salvageValue":2,
                "parts":[{"id":"item0","name":"Item 0"},{"id":"item1","name":"Item 1"}]}}}
                """));
            Store.WriteProfileData("default", DataKeys.Boost, new JsonObject { ["enabled"] = false });
            Store.WriteProfileData("default", DataKeys.Inventory, Parse("""
                {"viewer":{"displayName":"Viewer","components":{"item0":3,"item1":1},"wallet":{"scrap":7}},
                "newcomer":{"displayName":"Newcomer","components":{"item0":1}}}
                """));
        }
        public JsonObject Inventory() => Store.ReadProfileDataStrict("default", DataKeys.Inventory)!;
        public JsonObject Viewer(string id = "viewer") => (JsonObject)Inventory()[id]!;
        public string[] InventoryBackups()
        {
            var folder = Path.Combine(_root, "profiles", "default", "config-backups");
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "inventory_*.json") : [];
        }
        public static JsonObject SalvageRequest() => new() { ["action"] = "command", ["profileId"] = "default", ["viewerId"] = "viewer", ["viewerName"] = "Viewer", ["command"] = "salvage", ["arg"] = "all" };
        public void Salvage() => Succeeds(Service.DispatchRuntimeAction(SalvageRequest()));
        public void Pull() => Succeeds(Service.DispatchRuntimeAction(new JsonObject { ["action"] = "redeem", ["profileId"] = "default", ["viewerId"] = "viewer", ["viewerName"] = "Viewer" }));
        public void Restore(string fileName) => Succeeds(Service.InvokeBackupOperation(new JsonObject { ["operation"] = "restore", ["fileName"] = fileName }));
        private static void Succeeds(ServiceResult result) => Require(result.Status == 200, "Action must succeed: " + result.Body);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
