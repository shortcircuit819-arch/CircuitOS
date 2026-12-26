using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

internal sealed partial class CircuitService
{
    // Commands added after 1.0. Profiles saved before them have no word for them yet.
    private static readonly string[] LaterCommandFields = ["badges", "gift"];

    // On unless the streamer turned it off. A damaged value counts as off rather than on.
    private static bool GiftingEnabled(JsonObject? profile) =>
        JsonUtil.Bool(profile, "giftingEnabled", profile?["giftingEnabled"] is null);

    // Gives an older profile a free word for each newer command, leaving its existing words alone.
    private static bool AddMissingCommands(JsonObject commands, HashSet<string> usedCommands)
    {
        var added = false;
        foreach (var field in LaterCommandFields)
        {
            if (commands[field] is not null) continue;
            var alias = field;
            for (var suffix = 2; usedCommands.Contains(alias); suffix++) alias = $"{field}-{suffix}";
            commands[field] = alias;
            usedCommands.Add(alias);
            added = true;
        }
        return added;
    }

    // A copy of a saved profile with only the settings newer than it filled in, so a backup made by an
    // older version still validates and can be restored. Fields that are present are checked as they are.
    private static JsonObject WithLaterFields(JsonObject saved)
    {
        var profile = (JsonObject)saved.DeepClone();
        if (profile["commands"] is JsonObject commands)
            AddMissingCommands(commands, commands.Select(pair => pair.Value?.ToString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (profile["messages"] is JsonObject messages)
            foreach (var (field, template) in (JsonObject)DefaultProfile()["messages"]!)
                if (field.StartsWith("gift", StringComparison.Ordinal) && !messages.ContainsKey(field)) messages[field] = template?.DeepClone();
        return profile;
    }

    // Both viewers are in one inventory document: re-read it under the lock, change both, write it once.
    // If anything throws, the changed copy is dropped and the saved inventory is untouched.
    // Returns null when gifting is off, so the word is ignored like any command this profile doesn't have.
    private IReadOnlyList<string>? GiveGift(string profileId, string viewerId, string viewerName, string argument)
    {
        lock (InventoryLock(profileId))
        {
            var profile = _store.ReadProfileDataStrict(profileId, DataKeys.Profile);
            if (!GiftingEnabled(profile)) return null;
            var defaults = (JsonObject)DefaultProfile()["messages"]!;
            var messages = JsonUtil.Object(profile, "messages");
            var ctx = new GiftContext(
                JsonUtil.String(profile, "itemSingular"), JsonUtil.String(profile, "itemPlural"),
                JsonUtil.String(profile, "collectionSingular"), JsonUtil.String(profile, "currencyName"),
                JsonUtil.String(profile, "redemptionName"), JsonUtil.String(JsonUtil.Object(profile, "commands"), "gift"),
                field => JsonUtil.String(messages, field) is { Length: > 0 } saved ? saved : JsonUtil.String(defaults, field));

            var catalog = _store.ReadProfileDataStrict(profileId, DataKeys.Catalog) ?? throw new InvalidDataException("Catalog is missing.");
            var live = _store.ReadProfileDataStrict(profileId, DataKeys.Inventory) ?? new JsonObject();
            var gift = GiftEngine.Gift(catalog, live, AchievementSettings(profile), ctx, viewerId, viewerName, argument, DateTimeOffset.UtcNow);
            if (gift.Mutated) WriteProfileData(profileId, DataKeys.Inventory, live);
            return gift.Messages;
        }
    }
}
