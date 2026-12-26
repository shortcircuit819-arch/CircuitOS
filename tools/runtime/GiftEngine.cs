using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitOS.Runtime;

internal sealed record GiftContext(
    string ItemSingular,
    string ItemPlural,
    string CollectionSingular,
    string CurrencyName,
    string RedemptionName,
    string GiftCommand,
    Func<string, string> Message);   // message field -> template

internal sealed record GiftResult(
    IReadOnlyList<string> Messages,  // chat lines to send
    bool Mutated);                   // true when inventory changed (caller must persist it once)

// One-way gifts between two viewers: a single copy of an item, or an amount of currency.
//
// Pure over the inventory JSON, like CommandEngine.Salvage. Both viewers live in the same inventory
// document, so the caller makes a gift atomic by holding the inventory lock and writing that document
// ONCE when Mutated is true. If this throws, the caller must discard the inventory object it passed in.
//
// Every rejection is decided before anything is changed. Damaged data throws InvalidDataException
// rather than being treated as zero, so a gift can never overwrite a record it could not read.
//
// Variants (SHINY, FOIL, …) are a reveal label: inventories only count copies of the base item. A gift
// therefore always moves one base copy; naming a variant is accepted and selects the base item.
internal static class GiftEngine
{
    private const string WalletCurrencyKey = "scrap";
    private const int MaxVariantLabels = 2;   // PullEngine never reveals more than two on one pull

    private sealed record Item(string Id, string Name, IReadOnlyList<string> VariantLabels);

    public static GiftResult Gift(
        JsonObject catalog, JsonObject inventory, JsonObject achievementSettings, GiftContext ctx,
        string viewerId, string viewerName, string argument, DateTimeOffset now)
    {
        GiftResult Reject(string field, params (string Key, string Value)[] values) =>
            new([Format(ctx.Message(field), [("viewer", viewerName), .. values])], false);
        GiftResult RejectText(string text) => new([$"@{viewerName} {text}"], false);

        // Some chat clients append an invisible U+E0000 so Twitch accepts a repeated message.
        var words = (argument ?? "").Replace("\U000E0000", "")
            .Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var recipientName = words.Length > 0 ? words[0].TrimStart('@') : "";
        if (words.Length < 2 || recipientName.Length == 0)
            return Reject("giftUsage", ("giftCommand", ctx.GiftCommand), ("itemSingular", ctx.ItemSingular), ("currency", ctx.CurrencyName));
        var wanted = Regex.Replace(words[1], @"\s+", " ");

        if (Same(recipientName, viewerName)) return Reject("giftSelf");
        if (inventory[viewerId] is null)
            return Reject("noInventory", ("itemPlural", ctx.ItemPlural), ("redemption", ctx.RedemptionName), ("collectionSingular", ctx.CollectionSingular));
        var sender = inventory[viewerId] as JsonObject ?? throw new InvalidDataException("Existing viewer record must be an object.");

        // Inventories are keyed by Twitch user id; chat only gives us a name. Names can be reused after a
        // rename, so when two saved viewers share one, refuse instead of guessing who gets the gift.
        var matches = inventory.Where(pair => pair.Value is JsonObject record && Same(JsonUtil.String(record, "displayName"), recipientName)).ToList();
        if (matches.Count == 0) return Reject("giftUnknownViewer", ("itemPlural", ctx.ItemPlural));
        if (matches.Count > 1) return RejectText("more than one saved viewer has that name, so the gift was not sent.");
        if (matches[0].Key == viewerId) return Reject("giftSelf");
        var recipient = (JsonObject)matches[0].Value!;
        var recipientDisplay = JsonUtil.String(recipient, "displayName");

        // An exact item name wins, so an item called "50" can still be gifted. Then amounts, then looser names.
        var items = LoadItems(catalog);
        var found = items.Where(item => Same(item.Name, wanted) || Same(item.Id, wanted)).ToList();
        if (found.Count == 0 && ReadAmount(wanted, ctx.CurrencyName) is { } requested)
        {
            if (!BigInteger.TryParse(requested, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                return Reject("giftInvalidAmount", ("currency", ctx.CurrencyName));
            var balance = ReadBalance(sender);
            if (amount > balance)
                return Reject("giftInsufficientFunds", ("currency", ctx.CurrencyName), ("balance", balance.ToString(CultureInfo.InvariantCulture)));
            var newBalance = MoveCurrency(sender, recipient, (long)amount);
            return new([Format(ctx.Message("giftCurrencySuccess"), ("viewer", viewerName), ("recipient", recipientDisplay),
                ("amount", amount.ToString(CultureInfo.InvariantCulture)), ("currency", ctx.CurrencyName),
                ("balance", newBalance.ToString(CultureInfo.InvariantCulture)))], true);
        }
        if (found.Count == 0) found = FindLoosely(items, wanted);
        if (found.Count == 0) return RejectText($"unknown {ctx.ItemSingular}.");

        // Item names may repeat across collections. Narrow to what the sender owns before asking for an id.
        var owned = sender["components"] is null ? new JsonObject()
            : sender["components"] as JsonObject ?? throw new InvalidDataException("Viewer components must be an object.");
        var held = found.Where(item => ReadCount(owned[item.Id], item.Id) > 0).ToList();
        if (held.Count == 0) return Reject("giftItemNotOwned", ("item", found[0].Name));
        if (held.Count > 1)
            return RejectText($"you own more than one {ctx.ItemSingular} with that name. Use its ID: {string.Join(", ", held.Take(5).Select(item => item.Id))}");

        return GiveItem(catalog, achievementSettings, ctx, sender, recipient, held[0], viewerName, recipientDisplay, now);
    }

    private static GiftResult GiveItem(
        JsonObject catalog, JsonObject achievementSettings, GiftContext ctx, JsonObject sender, JsonObject recipient,
        Item item, string viewerName, string recipientName, DateTimeOffset now)
    {
        var collections = JsonUtil.Object(catalog, "collections")!;

        // Record what each viewer has already reached BEFORE the copy moves. The sender may be giving away
        // the item that completed a collection, and must keep the badge and completion it earned them.
        RecordProgress(catalog, collections, sender, achievementSettings, now, backfill: true);
        RecordProgress(catalog, collections, recipient, achievementSettings, now, backfill: true);

        MoveItem(sender, recipient, item.Id);

        // Received items count toward progress, exactly like any other holding, so award it in this write.
        var (completed, awards) = RecordProgress(catalog, collections, recipient, achievementSettings, now, backfill: false);

        var lines = new List<string>
        {
            Format(ctx.Message("giftItemSuccess"), ("viewer", viewerName), ("recipient", recipientName), ("item", item.Name))
        };
        foreach (var key in completed)
            lines.Add(Format(ctx.Message("collectionComplete"), ("viewer", recipientName),
                ("collection", JsonUtil.String(collections[key] as JsonObject, "displayName", key))));
        if (JsonUtil.Bool(achievementSettings, "announce") && awards.Count > 0)
            lines.Add(AchievementEngine.Announcement(recipientName, awards));
        return new(lines, true);
    }

    private static (List<string> Completed, JsonArray Awards) RecordProgress(
        JsonObject catalog, JsonObject collections, JsonObject viewer, JsonObject settings, DateTimeOffset now, bool backfill)
    {
        var completions = Section(viewer, "completedCollections");
        var before = completions.Where(pair => pair.Value is not null).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        RedemptionEngine.SeedExistingCompletions(Section(viewer, "components"), collections, completions, now);
        var added = completions.Where(pair => pair.Value is not null && !before.Contains(pair.Key)).Select(pair => pair.Key).ToList();
        return (added, AchievementEngine.Evaluate(catalog, viewer, settings, now, backfill));
    }

    private static void MoveItem(JsonObject sender, JsonObject recipient, string itemId)
    {
        var from = Section(sender, "components");
        var to = Section(recipient, "components");
        var remaining = ReadCount(from[itemId], itemId) - 1;
        if (remaining < 0) throw new InvalidDataException($"No copy of '{itemId}' is available to gift.");
        var received = checked(ReadCount(to[itemId], itemId) + 1);
        if (remaining == 0) from.Remove(itemId); else from[itemId] = remaining;
        to[itemId] = received;
    }

    // The only place a gift changes balances. Returns the sender's new balance.
    private static long MoveCurrency(JsonObject sender, JsonObject recipient, long amount)
    {
        var senderBalance = checked(ReadBalance(sender) - amount);
        var recipientBalance = checked(ReadBalance(recipient) + amount);
        if (amount <= 0 || senderBalance < 0) throw new InvalidDataException("Gift amount is invalid.");
        Section(sender, "wallet")[WalletCurrencyKey] = senderBalance;
        Section(recipient, "wallet")[WalletCurrencyKey] = recipientBalance;
        return senderBalance;
    }

    // ── Reading ──────────────────────────────────────────────────────────────────

    // Returns the number part of "50", "50 scrap" or "50 <currency name>"; null when it isn't an amount.
    private static string? ReadAmount(string text, string currencyName)
    {
        var parts = text.Split(' ', 2);
        if (!Regex.IsMatch(parts[0], @"^[+-]?[0-9.,]*[0-9][0-9.,]*$")) return null;
        return parts.Length == 1 || Same(parts[1], currencyName) || Same(parts[1], WalletCurrencyKey) ? parts[0] : null;
    }

    private static List<Item> LoadItems(JsonObject catalog)
    {
        var collections = catalog["collections"] as JsonObject
            ?? throw new InvalidDataException("Catalog is missing a top-level 'collections' object.");
        var items = new List<Item>();
        foreach (var (_, node) in collections)
        {
            if (node is not JsonObject collection) continue;
            var labels = JsonUtil.Array(collection["variants"]).OfType<JsonObject>()
                .Select(variant => Normalize(JsonUtil.String(variant, "label"))).Where(label => label.Length > 0).ToList();
            foreach (var part in JsonUtil.Array(collection["parts"]).OfType<JsonObject>())
            {
                var id = JsonUtil.String(part, "id");
                var name = JsonUtil.String(part, "name").Trim();
                if (!string.IsNullOrWhiteSpace(id) && name.Length > 0) items.Add(new Item(id, name, labels));
            }
        }
        return items;
    }

    // Ignores case, spacing and punctuation; then tries "<variant label(s)> <item name>".
    private static List<Item> FindLoosely(List<Item> items, string wanted)
    {
        var normalized = Normalize(wanted);
        if (normalized.Length == 0) return [];
        var found = items.Where(item => Normalize(item.Name) == normalized).ToList();
        return found.Count > 0 ? found : items.Where(item => NamesVariantOf(item, normalized)).ToList();
    }

    private static bool NamesVariantOf(Item item, string wanted)
    {
        var name = Normalize(item.Name);
        return name.Length > 0 && wanted.EndsWith(name, StringComparison.Ordinal)
            && IsLabels(wanted[..^name.Length], MaxVariantLabels);

        bool IsLabels(string text, int left) => text.Length == 0
            || (left > 0 && item.VariantLabels.Any(label => text.StartsWith(label, StringComparison.Ordinal) && IsLabels(text[label.Length..], left - 1)));
    }

    private static JsonObject Section(JsonObject viewer, string key)
    {
        if (viewer[key] is null) viewer[key] = new JsonObject();
        return viewer[key] as JsonObject ?? throw new InvalidDataException($"Viewer {key} must be an object.");
    }

    private static long ReadBalance(JsonObject viewer)
    {
        if (viewer["wallet"] is null) return 0;
        var wallet = viewer["wallet"] as JsonObject ?? throw new InvalidDataException("Viewer wallet must be an object.");
        return ReadCount(wallet[WalletCurrencyKey], "wallet balance");
    }

    private static long ReadCount(JsonNode? node, string label)
    {
        if (node is null) return 0;
        return long.TryParse(node.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0
            ? value : throw new InvalidDataException($"Invalid saved quantity for '{label}'.");
    }

    private static bool Same(string left, string right) => string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string value)
    {
        var builder = new StringBuilder();
        foreach (var character in value.ToLowerInvariant()) if (char.IsLetterOrDigit(character)) builder.Append(character);
        return builder.ToString();
    }

    // Single pass, so a viewer or item name containing "{…}" is never expanded as a placeholder.
    private static string Format(string template, params (string Key, string Value)[] values) =>
        Regex.Replace(template, @"\{([a-zA-Z][a-zA-Z0-9]*)\}", match =>
        {
            foreach (var (key, value) in values) if (key == match.Groups[1].Value) return value;
            return match.Value;
        });
}
