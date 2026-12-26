using System.Reflection;
using System.Text.Json.Nodes;
using CircuitOS.Runtime;

// !gift through the same dispatch chat uses, against a real local store.
internal static class GiftTests
{
    public static void Run()
    {
        var failures = new List<string>();
        Check("Gifting an item moves one copy in one inventory write", ItemMoves, failures);
        Check("Gifting Scrap moves the amount in one inventory write", ScrapMoves, failures);
        Check("Rejected gifts explain why and write nothing", Rejections, failures);
        Check("Damaged balances and quantities are never overwritten by a gift", DamagedDataIsPreserved, failures);
        Check("A failed gift write leaves both viewers unchanged", FailedWrite, failures);
        Check("Simultaneous gifts never lose or duplicate anything", ConcurrentGifts, failures);
        Check("Gifts select shiny and variant names as the base item", Variants, failures);
        Check("Items sharing a name are resolved by ownership, then by ID", RepeatedNames, failures);
        Check("The sender keeps badges and completions earned with a gifted item", SenderKeepsRecords, failures);
        Check("Received items earn achievements and completions with the gift", RecipientEarns, failures);
        Check("Gifting can be turned off", TurnedOff, failures);
        Check("The gift command and messages can be customized and are validated", Customization, failures);
        Check("Older profiles keep their settings and gain a free gift command", OlderProfiles, failures);
        Check("Profile backups from before gifting can still be restored", OlderBackupsRestore, failures);
        if (failures.Count > 0) throw new Exception(string.Join(Environment.NewLine, failures));
    }

    private static void ItemMoves()
    {
        using var f = new Fixture();
        Says(f.Gift("@bob resistor"), "🎁 @Alice gave Resistor to @Bob!");
        Require(f.Count("a", "resistor") == 2 && f.Count("b", "resistor") == 1, "Exactly one copy must move.");
        Require(f.Spy.InventoryWrites == 1, "Both viewers must be saved by a single write.");
        Says(f.Gift("BOB   capacitor"), "gave Capacitor to @Bob");
        Require(!f.Viewer("a")["components"]!.AsObject().ContainsKey("capacitor"), "Gifting a last copy must remove the item.");
        Require(f.Count("b", "capacitor") == 2, "A copy the recipient already owns must stack.");
        Require(f.Scrap("a") == 50 && f.Scrap("b") == 5, "Item gifts must not change balances.");
    }

    private static void ScrapMoves()
    {
        using var f = new Fixture();
        Says(f.Gift("@Bob 20 scrap"), "🎁 @Alice gave 20 Scrap to @Bob! Balance: 30.");
        Require(f.Scrap("a") == 30 && f.Scrap("b") == 25, "The amount must leave one balance and reach the other.");
        Require(f.Spy.InventoryWrites == 1, "Both balances must be saved by a single write.");
        foreach (var (id, amount, reason, balance, detail) in new[] { ("a", -20, "gift-sent", 30, "To Bob"), ("b", 20, "gift-received", 25, "From Alice") })
        {
            var entry = f.Viewer(id)["scrapHistory"]!.AsArray()[^1]!.AsObject();
            Require(JsonUtil.Long(entry, "amount") == amount && JsonUtil.String(entry, "reason") == reason
                && JsonUtil.Long(entry, "balance") == balance && JsonUtil.String(entry, "detail") == detail,
                "Both viewers must get a matching history entry: " + entry.ToJsonString());
        }
        Says(f.Gift("@Bob 30 \U000E0000"), "gave 30 Scrap");
        Require(f.Scrap("a") == 0 && f.Scrap("b") == 55, "A whole balance can be given.");
        Says(f.Gift("@Carol 55", "b", "Bob"), "gave 55 Scrap");
        Require(f.Scrap("c") == 55, "A recipient without a wallet must get one.");
    }

    private static void Rejections()
    {
        using var f = new Fixture();
        f.Edit(inventory => inventory["b2"] = new JsonObject { ["displayName"] = "Twin" });
        f.Edit(inventory => inventory["b3"] = new JsonObject { ["displayName"] = "twin" });
        var before = f.Bytes();
        foreach (var (argument, reply) in new[]
        {
            ("", "usage: !gift @name"), ("@Bob", "usage: !gift @name"), ("@ resistor", "usage: !gift @name"),
            ("@alice resistor", "can't send a gift to yourself"), ("@Alice 5 scrap", "can't send a gift to yourself"),
            ("@Nobody resistor", "has no saved components"), ("@Nobody 5", "has no saved components"),
            ("@Twin resistor", "more than one saved viewer"),
            ("@Bob inductor", "you don't own Inductor"), ("@Bob flux capacitor", "unknown component"), ("@Bob !!!", "unknown component"),
            ("@Bob 0 scrap", "1 or more"), ("@Bob -5 scrap", "1 or more"), ("@Bob -99999999999999999999", "1 or more"), ("@Bob 1.5 scrap", "1 or more"),
            ("@Bob 51 scrap", "don't have enough Scrap. Balance: 50."), ("@Bob 99999999999999999999 scrap", "don't have enough Scrap")
        }) Says(f.Gift(argument), reply);
        Says(f.Gift("@Bob resistor", "nobody", "Nobody"), "you don't have any components yet");
        // A viewer renamed on Twitch still has their old saved name until the next pull.
        Says(f.Gift("@Alice resistor", "a", "NewAlice"), "can't send a gift to yourself");
        Require(f.Spy.InventoryWrites == 0 && before.SequenceEqual(f.Bytes()), "Rejected gifts must not write the inventory.");
    }

    private static void DamagedDataIsPreserved()
    {
        foreach (var damage in new Action<JsonObject>[]
        {
            inventory => inventory["b"]!["wallet"]!["scrap"] = "lots",
            inventory => inventory["b"]!["wallet"] = 5,
            inventory => inventory["a"]!["wallet"]!["scrap"] = -1,
            inventory => inventory["b"]!["wallet"]!["scrap"] = long.MaxValue
        })
        {
            using var f = new Fixture();
            f.Edit(damage);
            var before = f.Bytes();
            Throws(() => f.Gift("@Bob 5 scrap"));
            Require(before.SequenceEqual(f.Bytes()), "A gift must leave damaged balances alone.");
        }
        using var items = new Fixture();
        items.Edit(inventory => inventory["b"]!["components"]!["resistor"] = "many");
        var saved = items.Bytes();
        Throws(() => items.Gift("@Bob resistor"));
        Require(saved.SequenceEqual(items.Bytes()), "A gift must leave damaged quantities alone.");
    }

    private static void FailedWrite()
    {
        foreach (var argument in new[] { "@Bob resistor", "@Bob 20 scrap" })
        {
            using var f = new Fixture();
            var before = f.Bytes();
            f.Spy.FailInventoryWrites = true;
            Throws(() => f.Gift(argument));
            Require(f.Spy.InventoryWrites == 1, "The gift must have reached the write.");
            Require(before.SequenceEqual(f.Bytes()), "A failed write must leave both viewers unchanged.");
            f.Spy.FailInventoryWrites = false;
            Says(f.Gift(argument), "gave");
        }
    }

    private static void ConcurrentGifts()
    {
        using var f = new Fixture();
        f.Edit(inventory =>
        {
            foreach (var id in new[] { "a", "b" })
            {
                inventory[id]!["components"] = new JsonObject { ["resistor"] = 20 };
                inventory[id]!["wallet"] = new JsonObject { ["scrap"] = 20 };
            }
        });
        Parallel.For(0, 40, i =>
        {
            var gift = i % 4 < 2 ? "resistor" : "1 scrap";
            if (i % 2 == 0) f.Gift("@Bob " + gift); else f.Gift("@Alice " + gift, "b", "Bob");
        });
        Require(f.Spy.InventoryWrites == 40, "Every gift should have been saved.");
        Require(f.Count("a", "resistor") == 20 && f.Count("b", "resistor") == 20, "Equal crossing item gifts must cancel out.");
        Require(f.Scrap("a") == 20 && f.Scrap("b") == 20, "Equal crossing Scrap gifts must cancel out.");
    }

    private static void Variants()
    {
        using var f = new Fixture();
        Says(f.Gift("@Bob SHINY Resistor"), "gave Resistor to @Bob");
        Says(f.Gift("@Bob foil shiny resistor"), "gave Resistor to @Bob");
        Require(f.Count("a", "resistor") == 1 && f.Count("b", "resistor") == 2, "A variant name must move one base copy.");
        Says(f.Gift("@Bob golden resistor"), "unknown component");
        Says(f.Gift("@Bob shiny inductor"), "you don't own Inductor");
        Require(f.Count("a", "resistor") == 1, "Labels the collection doesn't use must not match.");
    }

    private static void RepeatedNames()
    {
        using var f = new Fixture();
        Says(f.Gift("@Bob chip"), "gave Chip to @Bob");
        Require(f.Count("b", "chip_new") == 1, "The owned item with that name must be chosen.");
        f.Edit(inventory => inventory["a"]!["components"] = new JsonObject { ["chip_old"] = 1, ["chip_new"] = 1 });
        Says(f.Gift("@Bob chip"), "Use its ID: chip_new, chip_old");
        Says(f.Gift("@Bob chip_old"), "gave Chip to @Bob");
        Require(f.Count("b", "chip_old") == 1 && f.Count("a", "chip_new") == 1, "An ID must select that exact item.");
    }

    private static void SenderKeepsRecords()
    {
        using var f = new Fixture();
        // Alice holds all of "small" but nothing has recorded that yet.
        f.Edit(inventory => inventory["a"]!["components"] = new JsonObject { ["chip_old"] = 1 });
        Says(f.Gift("@Bob chip_old"), "gave Chip");
        var sender = f.Viewer("a");
        Require(f.Count("a", "chip_old") == 0, "The item must be gone.");
        Require(sender["achievements"]?["builtin:small:100"]?["backfilled"]?.GetValue<bool>() == true, "An unrecorded badge must be saved before the item leaves.");
        var date = sender["completedCollections"]?["small"]?.ToString();
        Require(!string.IsNullOrEmpty(date), "An unrecorded completion must be saved before the item leaves.");
        var badges = sender["achievements"]!.DeepClone();
        f.Gift("@Alice chip_old", "b", "Bob");
        f.Gift("@Bob chip_old");
        Require(f.Viewer("a")["completedCollections"]?["small"]?.ToString() == date, "The completion date must never change.");
        Require(JsonNode.DeepEquals(badges, f.Viewer("a")["achievements"]), "Earned badges must never change.");
    }

    private static void RecipientEarns()
    {
        using var f = new Fixture();
        var profile = f.Profile();
        profile["achievements"]!["defaultReward"] = 3;
        f.SaveRaw(profile);
        f.Edit(inventory => inventory["a"]!["components"]!["chip_old"] = 2);
        var lines = f.Gift("@Carol chip_old");
        Says(lines, "gave Chip to @Carol");
        Says(lines, "COLLECTION COMPLETE: @Carol completed Small!");
        Says(lines, "🏅 @Carol earned: Small: First item");
        Require(f.Viewer("c")["completedCollections"]?["small"] is not null, "A gifted item can complete a collection.");
        Require(f.Viewer("c")["achievements"]?["builtin:small:100"]?["backfilled"]?.GetValue<bool>() == false, "The badge must be earned by the gift itself.");
        Require(f.Scrap("c") == 12, "Each of the four badges must pay its reward in the same write.");
        Require(f.Spy.InventoryWrites == 1, "The gift, badges and rewards must share one write.");
        f.Gift("@Alice chip_old", "c", "Carol");
        Require(f.Gift("@Carol chip_old").Count == 1 && f.Scrap("c") == 12, "Passing an item back and forth must not pay twice.");
    }

    private static void TurnedOff()
    {
        using var f = new Fixture();
        var profile = f.Profile();
        profile["giftingEnabled"] = false;
        Require(f.Service.SaveSystemProfile(profile).Status == 200, "Gifting should be saved as off.");
        Require(f.Profile()["giftingEnabled"]?.GetValue<bool>() == false, "The off switch must survive a save.");
        var before = f.Bytes();
        Require(f.Dispatch("gift", "@Bob resistor").Status != 200, "The command must be ignored while gifting is off.");
        Require(before.SequenceEqual(f.Bytes()), "Nothing may move while gifting is off.");
        Require(f.Dispatch("scrap", "").Status == 200, "Other commands must keep working.");
        profile["giftingEnabled"] = "damaged";
        f.SaveRaw(profile);
        Require(f.Dispatch("gift", "@Bob resistor").Status != 200, "A damaged switch must not turn gifting on.");
    }

    private static void Customization()
    {
        using var f = new Fixture();
        var profile = f.Profile();
        profile["currencyName"] = "Star Bits";
        profile["commands"]!["gift"] = "give";
        profile["messages"]!["giftCurrencySuccess"] = "{recipient} got {amount} {currency} from {viewer} ({balance} left)";
        Require(f.Service.SaveSystemProfile(profile).Status == 200, "Custom gift settings should save.");
        Require(f.Dispatch("gift", "@Bob 5").Status != 200, "The old word must stop working.");
        var reply = f.Dispatch("give", "@Bob 5 star bits").Body["messages"]!.ToJsonString();
        Require(reply.Contains("Bob got 5 Star Bits from Alice (45 left)"), "The custom message must be used: " + reply);
        profile["messages"]!["giftSelf"] = "{balance}";
        Require(f.Service.SaveSystemProfile(profile).Status != 200, "Unsupported placeholders must be rejected.");
        profile["messages"]!["giftSelf"] = "No.";
        profile["commands"]!["gift"] = "scrap";
        Require(f.Service.SaveSystemProfile(profile).Status != 200, "The gift word must not repeat another command.");
    }

    private static void OlderProfiles()
    {
        using var f = new Fixture();
        var older = Older(f.Profile());
        older["commands"]!["inventory"] = "gift";
        f.SaveRaw(older);
        var loaded = f.Service.GetSystemProfile();
        foreach (var (key, value) in older)
            if (value is not JsonObject) Require(JsonNode.DeepEquals(value, loaded["profile"]![key]), $"'{key}' must load unchanged.");
        foreach (var section in new[] { "commands", "messages", "colors", "achievements" })
            foreach (var (key, value) in older[section]!.AsObject())
                Require(JsonNode.DeepEquals(value, loaded["profile"]![section]![key]), $"{section}.{key} must load unchanged.");
        f.Service.InitializeAchievements();
        var upgraded = f.Store.ReadProfileDataStrict("default", DataKeys.Profile)!;
        Require(upgraded["commands"]!["gift"]?.ToString() == "gift-2", "The new command must avoid words already in use.");
        upgraded["commands"]!.AsObject().Remove("gift");
        Require(JsonNode.DeepEquals(older, upgraded), "Nothing else in an older profile may change.");
        Says(f.Dispatch("gift-2", "@Bob resistor").Body["messages"]!.AsArray().Select(line => line!.ToString()).ToList(), "🎁 @Alice gave Resistor");
        Require(f.Service.GetSystemProfile()["validationErrors"]!.AsArray().Count == 0, "An upgraded profile must validate.");
    }

    private static void OlderBackupsRestore()
    {
        using var f = new Fixture();
        var older = Older(f.Profile());
        older["commands"]!["inventory"] = "gift";
        f.SaveRaw(older);
        var current = f.Service.GetSystemProfile()["profile"]!.DeepClone().AsObject();
        current["commands"]!["gift"] = "give";
        var save = f.Service.SaveSystemProfile(current);
        Require(save.Status == 200, "Saving should back up the older profile.");
        var backup = f.Store.ListBackups().Single(entry => entry.Key == DataKeys.Profile).FileName;
        var restore = f.Service.InvokeBackupOperation(new JsonObject { ["operation"] = "restore", ["fileName"] = backup });
        Require(restore.Status == 200, "A profile saved before gifting must restore: " + restore.Body.ToJsonString());
        Require(JsonNode.DeepEquals(older, f.Store.ReadProfileDataStrict("default", DataKeys.Profile)), "The restored profile must be the saved one.");
    }

    // The profile as a version without gifting would have saved it.
    private static JsonObject Older(JsonObject profile)
    {
        profile.Remove("giftingEnabled");
        profile["commands"]!.AsObject().Remove("gift");
        var messages = profile["messages"]!.AsObject();
        foreach (var key in messages.Select(pair => pair.Key).Where(key => key.StartsWith("gift")).ToList()) messages.Remove(key);
        return profile;
    }

    private static void Says(IReadOnlyList<string> lines, string expected) =>
        Require(lines.Any(line => line.Contains(expected)), $"Expected \"{expected}\" but got \"{string.Join(" / ", lines)}\".");
    private static void Throws(Action action)
    {
        try { action(); } catch { return; }
        throw new Exception("The gift should have failed.");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Check(string name, Action action, List<string> failures)
    {
        try { action(); Console.WriteLine("PASS: " + name); }
        catch (Exception ex) { failures.Add(name + ": " + ex.Message); Console.WriteLine("FAIL: " + failures[^1]); }
    }

    // Passes every call to the real store, counting inventory writes and failing them on request.
    public class StoreSpy : DispatchProxy
    {
        internal IDataStore Inner = null!;
        internal int InventoryWrites;
        internal bool FailInventoryWrites;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IDataStore.WriteProfileData) && (string)args![1]! == DataKeys.Inventory)
            {
                Interlocked.Increment(ref InventoryWrites);
                if (FailInventoryWrites) throw new IOException("Simulated write failure.");
            }
            try { return method.Invoke(Inner, args); }
            catch (TargetInvocationException ex) { throw ex.InnerException!; }
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "CircuitOS-gifts-" + Guid.NewGuid().ToString("N"));
        public LocalFileDataStore Store { get; }
        public StoreSpy Spy { get; }
        public CircuitService Service { get; }

        public Fixture()
        {
            Store = new LocalFileDataStore(_root);
            var proxy = DispatchProxy.Create<IDataStore, StoreSpy>();
            Spy = (StoreSpy)(object)proxy;
            Spy.Inner = Store;
            Service = new CircuitService(proxy);
            SaveRaw(Profile());
            Store.WriteProfileData("default", DataKeys.Catalog, JsonNode.Parse("""
                { "schemaVersion": 1, "collections": {
                  "basic": { "displayName": "Basic", "type": "permanent", "weight": 100, "salvageValue": 1,
                    "variants": [ { "id": "shiny", "label": "SHINY", "chance": 0.1 }, { "id": "foil", "label": "Foil", "chance": 0.1 } ],
                    "parts": [ { "id": "resistor", "name": "Resistor" }, { "id": "capacitor", "name": "Capacitor" },
                               { "id": "inductor", "name": "Inductor" }, { "id": "chip_new", "name": "Chip" } ] },
                  "small": { "displayName": "Small", "type": "permanent", "weight": 100, "salvageValue": 1,
                    "parts": [ { "id": "chip_old", "name": "Chip" } ] } } }
                """)!);
            Store.WriteProfileData("default", DataKeys.Inventory, JsonNode.Parse("""
                { "a": { "displayName": "Alice", "components": { "resistor": 3, "capacitor": 1, "chip_new": 1 }, "wallet": { "scrap": 50 } },
                  "b": { "displayName": "Bob", "components": { "capacitor": 1 }, "wallet": { "scrap": 5 } },
                  "c": { "displayName": "Carol", "components": {} } }
                """)!);
        }

        public JsonObject Profile() => Service.GetSystemProfile()["profile"]!.DeepClone().AsObject();
        public void SaveRaw(JsonObject profile) => Store.WriteProfileData("default", DataKeys.Profile, profile);
        public void Edit(Action<JsonObject> change)
        {
            var inventory = Store.ReadProfileDataStrict("default", DataKeys.Inventory)!;
            change(inventory);
            Store.WriteProfileData("default", DataKeys.Inventory, inventory);
        }
        public JsonObject Viewer(string id) => Store.ReadProfileDataStrict("default", DataKeys.Inventory)![id]!.AsObject();
        public long Count(string id, string item) => JsonUtil.Long(Viewer(id)["components"] as JsonObject, item);
        public long Scrap(string id) => JsonUtil.Long(Viewer(id)["wallet"] as JsonObject, "scrap");
        public byte[] Bytes() => File.ReadAllBytes(Path.Combine(_root, "profiles", "default", "inventory.json"));
        public ServiceResult Dispatch(string command, string argument, string id = "a", string name = "Alice") =>
            Service.DispatchRuntimeAction(new JsonObject
            {
                ["action"] = "command", ["profileId"] = "default", ["command"] = command, ["arg"] = argument,
                ["viewerId"] = id, ["viewerName"] = name
            });
        public IReadOnlyList<string> Gift(string argument, string id = "a", string name = "Alice")
        {
            var result = Dispatch("gift", argument, id, name);
            Require(result.Status == 200, "Gift dispatch failed: " + result.Body.ToJsonString());
            return result.Body["messages"]!.AsArray().Select(line => line!.ToString()).ToList();
        }
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
