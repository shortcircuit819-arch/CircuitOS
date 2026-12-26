using System.Text.Json.Nodes;
using CircuitOS.Runtime;

internal static class StreamCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    public static void Run()
    {
        var failures = new List<string>();
        void Check(string name, Action<LocalFileDataStore, CircuitService> test)
        {
            var root = Path.Combine(Path.GetTempPath(), "CircuitOS-stream-check-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new LocalFileDataStore(root);
                store.WriteProfileData("default", DataKeys.Profile, new JsonObject { ["redemptionName"] = "Pull" });
                test(store, new CircuitService(store));
                Console.WriteLine("PASS: " + name);
            }
            catch (Exception ex) { failures.Add(name + ": " + ex.Message); Console.WriteLine("FAIL: " + failures[^1]); }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        Check("A saved login alone is never ready", (store, _) =>
        {
            var status = new TwitchStatus();
            status.Report(TwitchState.Connecting);
            var check = Build(store, status, new OverlayPresence());
            Require(Text(check, "twitch", "state") == "connecting" && !check["ready"]!.GetValue<bool>(), "A login must not count as a connection.");
        });
        Check("Ready needs Twitch, the reward and OBS together", (store, _) =>
        {
            var status = new TwitchStatus();
            var presence = new OverlayPresence();
            status.Report(TwitchState.Listening);
            Require(!Ready(store, status, presence), "Twitch alone is not enough.");
            status.ReportReward("default", new(true, "Pull", 100, ""));
            Require(!Ready(store, status, presence), "OBS is still missing.");
            presence.Report("default", inObs: false, null, Now);
            Require(Text(Build(store, status, presence), "overlay", "state") == "browser", "A browser tab must not count as OBS.");
            presence.Report("default", inObs: true, null, Now);
            Require(Ready(store, status, presence), "All three working should be ready.");
            Require(!StreamCheck.Build(store, "me", status.Read(), presence, Now.AddMinutes(1))["ready"]!.GetValue<bool>(), "An overlay that stopped reporting must stop counting.");
            store.SetProfileActive("default", false);
            Require(Text(Build(store, status, presence), "reward", "state") == "off", "Rewards that are off must say so.");
        });
        Check("Problems are told apart", (_, _) =>
        {
            var status = new TwitchStatus();
            status.ReportProblem(new TwitchApiException(401, "x"));
            Require(status.Read().State == TwitchState.SignInNeeded, "An ended login needs a new sign-in.");
            status.ReportProblem(new HttpRequestException("secret host"));
            Require(status.Read() is { State: TwitchState.Retrying } view && !view.Detail.Contains("secret"), "Network trouble retries on its own with a plain message.");
        });
        Check("Close pulls all reach the overlay, and a test reveal touches no viewer", (store, service) =>
        {
            Require(service.SendTestReveal().Status == 400, "An empty catalog has nothing to show.");
            store.WriteProfileData("default", DataKeys.Catalog, OneItemCatalog());
            for (var i = 0; i < 3; i++)
                Require(service.DispatchRuntimeAction(new JsonObject { ["action"] = "redeem", ["profileId"] = "default", ["viewerId"] = "v" + i, ["viewerName"] = "viewer" + i }).Status == 200, "Pull should succeed.");
            var before = store.ReadProfileData("default", DataKeys.Inventory)!.ToJsonString();
            var test = service.SendTestReveal();
            Require(test.Status == 200, "A test reveal should be sent.");
            Require(store.ReadProfileData("default", DataKeys.Inventory)!.ToJsonString() == before, "A test reveal must not change any viewer.");
            var state = JsonNode.Parse(File.ReadAllText(Path.Combine(store.DataPath, "overlay", "overlay-state.json")))!;
            var recent = state["recent"]!.AsArray();
            Require(string.Join(",", recent.Select(r => r!["viewerName"]!.ToString())) == "viewer0,viewer1,viewer2,test_viewer", "Every reveal must be kept in order.");
            Require(recent.Select(r => r!["revealId"]!.ToString()).Distinct().Count() == 4, "Each reveal needs its own id.");
            Require(state["revealId"]!.ToString() == test.Body["revealId"]!.ToString() && state["partName"]!.ToString() == "Muffin", "The newest reveal stays at the top level.");
        });
        Check("A fresh install reaches its first reveal with every ready-made game", (_, _) =>
        {
            var packs = Directory.GetFiles(Path.Combine(RepositoryRoot(), "examples", "collections"), "*.circuitcollection");
            Require(packs.Length == 3, "Three ready-made games are expected.");
            foreach (var file in packs)
            {
                var root = Path.Combine(Path.GetTempPath(), "CircuitOS-first-run-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var fresh = new LocalFileDataStore(root);
                    fresh.WriteProfileData("default", DataKeys.OverlayConfig, OverlayTemplate());
                    var service = new CircuitService(fresh);
                    var pack = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
                    var profile = pack["profile"]!.DeepClone().AsObject();
                    var created = service.CompleteFirstRun(new JsonObject
                    {
                        ["profile"] = profile,
                        ["configuration"] = new JsonObject
                        {
                            ["components"] = new JsonObject { ["collections"] = pack["collections"]!.DeepClone() },
                            ["boost"] = new JsonObject { ["enabled"] = false, ["displayName"] = "Featured Boost", ["collectionMultipliers"] = new JsonObject() }
                        },
                        ["overlayColors"] = new JsonObject { ["accentColor"] = "#ffb86b", ["panelColor"] = "red; }", ["somethingElse"] = "#ffffff" }
                    });
                    Require(created.Status == 200, Path.GetFileName(file) + ": " + created.Body.ToJsonString());
                    var overlay = service.GetOverlayConfig()["config"]!;
                    Require(overlay["labels"]!["newItem"]!.ToString() == "NEW " + profile["itemSingular"]!.ToString().ToUpperInvariant(), "The overlay should use the game's own word.");
                    Require(overlay["labels"]!["duplicate"]!.ToString() == "DUPLICATE", "Other labels stay.");
                    Require(overlay["appearance"]!["accentColor"]!.ToString() == "#ffb86b" && overlay["appearance"]!["panelColor"]!.ToString() == "#06233e"
                        && overlay["appearance"]!["somethingElse"] is null, "Only valid, known colors are used.");
                    Require(service.SendTestReveal().Status == 200, "The test reveal should be sent.");
                    Require(service.DispatchRuntimeAction(new JsonObject { ["action"] = "redeem", ["profileId"] = "default", ["viewerId"] = "v", ["viewerName"] = "viewer" }).Status == 200, "The first pull should work.");
                    Require(service.CompleteFirstRun(new JsonObject { ["profile"] = profile.DeepClone() }).Status == 409, "Setup must not run twice.");
                }
                finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
            }
        });
        Check("Latest reveals survive a restart and leave out tests", (store, service) =>
        {
            Require(service.GetRecentReveals()["reveals"]!.AsArray().Count == 0, "Nothing has happened yet.");
            store.WriteProfileData("default", DataKeys.Catalog, OneItemCatalog());
            foreach (var name in new[] { "first", "second" })
                service.DispatchRuntimeAction(new JsonObject { ["action"] = "redeem", ["profileId"] = "default", ["viewerId"] = name, ["viewerName"] = name });
            service.SendTestReveal();
            var restarted = new CircuitService(store);
            Require(string.Join(",", restarted.GetRecentReveals()["reveals"]!.AsArray().Select(r => r!["viewerName"]!.ToString())) == "second,first", "Newest first, without the test.");
            restarted.SendTestReveal();
            var kept = JsonNode.Parse(File.ReadAllText(Path.Combine(store.DataPath, "overlay", "overlay-state.json")))!["recent"]!.AsArray();
            Require(kept.Count == 4, "The next reveal must not drop the earlier ones.");
            File.WriteAllText(Path.Combine(store.DataPath, "overlay", "overlay-state.json"), "{ broken");
            Require(new CircuitService(store).GetRecentReveals()["reveals"]!.AsArray().Count == 0, "A damaged file is an empty list.");
        });
        Check("Renaming items rewords the overlay but never a label the streamer typed", (store, service) =>
        {
            var overlay = OverlayTemplate();
            overlay["labels"]!["eyebrow"] = "MY SHOW";
            store.WriteProfileData("default", DataKeys.OverlayConfig, overlay);
            var profile = service.GetSystemProfile()["profile"]!.DeepClone().AsObject();
            profile["itemSingular"] = "card";
            var saved = service.SaveSystemProfile(profile);
            Require(saved.Status == 200, saved.Body.ToJsonString());
            var labels = store.ReadProfileData("default", DataKeys.OverlayConfig)!["labels"]!;
            Require(labels["newItem"]!.ToString() == "NEW CARD" && labels["componentAcquired"]!.ToString() == "CARD FOUND", "Automatic labels should follow the new word.");
            Require(labels["eyebrow"]!.ToString() == "MY SHOW" && saved.Body["overlayLabels"]!["eyebrow"] is null, "Typed labels must stay.");
            profile["itemSingular"] = "relic";
            service.SaveSystemProfile(profile);
            Require(store.ReadProfileData("default", DataKeys.OverlayConfig)!["labels"]!["newItem"]!.ToString() == "NEW RELIC", "A second rename should work too.");
        });
        Check("The log keeps no names, ids, keys or folders", (_, _) =>
        {
            var line = AppLog.Clean("Hi @Viewer_Name id 123456789 at C:\\Users\\Pat\\Data token=abcdefghijklmnop status 503\nnext");
            foreach (var secret in new[] { "Viewer_Name", "123456789", "Pat", "abcdefghijklmnop", "\n" })
                Require(!line.Contains(secret), "The log must not contain: " + secret);
            Require(line.Contains("503"), "Useful detail should stay.");
        });
        Check("One copy per data folder", (store, _) =>
        {
            var root = Path.Combine(store.DataPath, "lock");
            using (var first = InstanceLock.TryAcquire(root))
            {
                Require(first is not null, "The first copy should start.");
                first!.Announce(8790);
                Require(InstanceLock.TryAcquire(root) is null, "A second copy must not start.");
                Require(InstanceLock.RunningPort(root) == 8790, "The second copy should find the first.");
            }
            using var again = InstanceLock.TryAcquire(root);
            Require(again is not null, "Closing the first copy should free the folder.");
        });
        if (failures.Count > 0) throw new Exception(string.Join(Environment.NewLine, failures));
    }

    private static JsonObject OneItemCatalog() => new() { ["schemaVersion"] = 1, ["collections"] = new JsonObject { ["c"] = new JsonObject { ["displayName"] = "Treats", ["type"] = "permanent", ["weight"] = 1, ["salvageValue"] = 1, ["parts"] = new JsonArray(new JsonObject { ["id"] = "a", ["name"] = "Muffin" }) } } };
    private static JsonObject OverlayTemplate() => JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "data", "overlay-config.template.json")))!.AsObject();
    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
    private static JsonObject Build(IDataStore store, TwitchStatus status, OverlayPresence presence) => StreamCheck.Build(store, "me", status.Read(), presence, Now);
    private static bool Ready(IDataStore store, TwitchStatus status, OverlayPresence presence) => Build(store, status, presence)["ready"]!.GetValue<bool>();
    private static string Text(JsonObject check, string part, string field) => check[part]![field]!.ToString();
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
