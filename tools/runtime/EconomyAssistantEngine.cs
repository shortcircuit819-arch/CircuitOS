using System.Globalization;
using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

// Snapshot estimates and bounded configuration proposals. Never mutates viewer inventory.
internal static class EconomyAssistantEngine
{
    public const string StateKey = "economyAssistant";
    public static JsonObject DefaultSettings(JsonObject catalog)
    {
        var collections = catalog["collections"] as JsonObject ?? new JsonObject();
        var weights = collections.Select(p => p.Value as JsonObject).Where(c => c is not null && Number(c["weight"]) > 0).ToList();
        var sum = weights.Sum(c => Number(c!["weight"]));
        var target = sum > 0 ? weights.Sum(c => Number(c!["weight"]) / sum * Number(c["salvageValue"])) : 1;
        return new JsonObject { ["goal"] = "balanced", ["automatic"] = false, ["targetScrapPerDuplicate"] = (long)Math.Clamp(Math.Round(target), 1, 1000000) };
    }

    public static List<string> ValidateSettings(JsonObject settings)
    {
        var errors = new List<string>();
        if (Text(settings, "goal") is not ("relaxed" or "balanced" or "long")) errors.Add("Choose relaxed, balanced, or long.");
        if (settings["automatic"] is not JsonValue flag || !flag.TryGetValue<bool>(out _)) errors.Add("Automatic adjustment must be true or false.");
        if (!long.TryParse(settings["targetScrapPerDuplicate"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var target) || target is < 1 or > 1000000)
            errors.Add("Target Scrap per duplicate must be a whole number from 1 to 1,000,000.");
        return errors;
    }

    public static long TrackedPulls(JsonObject inventory)
    {
        long count = 0;
        foreach (var (_, node) in inventory)
        {
            if (node is not JsonObject viewer) throw new InvalidDataException("Viewer inventory must contain objects.");
            var stats = viewer["achievementStats"] as JsonObject;
            if (viewer.ContainsKey("achievementStats") && stats is null) throw new InvalidDataException("Tracked pull statistics are invalid.");
            if (stats is null) continue;
            if (!long.TryParse(stats["lifetimePulls"]?.ToString(), out var pulls) || pulls < 0) throw new InvalidDataException("Tracked pull count is invalid.");
            count = checked(count + pulls);
        }
        return count;
    }

    public static JsonObject Baseline(JsonObject catalog) => new((catalog["collections"] as JsonObject ?? new JsonObject())
        .Where(p => p.Value is JsonObject).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, JsonValue.Create(Number(p.Value!["weight"])))));

    public static JsonObject Plan(JsonObject catalog, JsonObject inventory, JsonObject profile, JsonObject boost, DateTimeOffset now)
    {
        var state = catalog[StateKey] as JsonObject;
        if (catalog.ContainsKey(StateKey) && state is null) throw new InvalidDataException("Economy Assistant state must be an object.");
        if (state is not null && (state["settings"] is not JsonObject || state["baselineWeights"] is not JsonObject || state["history"] is not JsonArray
            || !long.TryParse(state["lastSamplePulls"]?.ToString(), out var storedSample) || storedSample < 0
            || !DateTimeOffset.TryParse(Text(state, "lastAdjustedAtUtc"), out _))) throw new InvalidDataException("Economy Assistant state is invalid.");
        var settings = state?["settings"] as JsonObject ?? DefaultSettings(catalog);
        var errors = ValidateSettings(settings);
        if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));
        var baseline = state?["baselineWeights"] as JsonObject ?? Baseline(catalog);
        var collections = catalog["collections"] as JsonObject ?? new JsonObject();
        var viewers = inventory.Select(p => p.Value as JsonObject ?? throw new InvalidDataException("Invalid viewer record.")).ToList();
        foreach (var viewer in viewers)
        {
            if (viewer.ContainsKey("components") && viewer["components"] is not JsonObject) throw new InvalidDataException("Viewer item counts are invalid.");
            foreach (var (_, value) in viewer["components"] as JsonObject ?? new JsonObject())
                if (!long.TryParse(value?.ToString(), out var quantity) || quantity < 0) throw new InvalidDataException("Viewer item count is invalid.");
        }
        var tracked = TrackedPulls(inventory);
        var rows = new List<(string Key, JsonObject Collection, double Weight, double Base, double NewChance, double Completion)>();
        foreach (var (key, node) in collections)
        {
            if (node is not JsonObject collection) continue;
            if (!double.TryParse(collection["weight"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var checkedWeight) || !double.IsFinite(checkedWeight) || checkedWeight < 0
                || !long.TryParse(collection["salvageValue"]?.ToString(), out var checkedSalvage) || checkedSalvage <= 0) throw new InvalidDataException("Collection weights or salvage values are invalid.");
            if (collection["parts"] is not JsonArray partArray || partArray.Any(n => n is not JsonObject)) throw new InvalidDataException("Collection items are invalid.");
            if (collection.ContainsKey("tiers") && collection["tiers"] is not JsonArray) throw new InvalidDataException("Collection tiers are invalid.");
            foreach (var tier in collection["tiers"] as JsonArray ?? new JsonArray())
                if (tier is not JsonObject tierObject || !double.TryParse(tierObject["weight"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var tierWeight) || !double.IsFinite(tierWeight) || tierWeight <= 0)
                    throw new InvalidDataException("Collection tier weights are invalid.");
            var parts = (collection["parts"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            var probability = ItemProbabilities(collection, parts);
            if (parts.Count == 0 || Number(collection["weight"]) <= 0 || Text(collection, "type", "permanent") != "permanent") continue;
            double newChance = 0, completion = 0;
            foreach (var viewer in viewers)
            {
                var owned = viewer["components"] as JsonObject;
                newChance += probability.Where(p => Number(owned?[p.Key]) <= 0).Sum(p => p.Value);
                completion += parts.Count(p => Number(owned?[Text(p, "id")]) > 0) / (double)parts.Count;
            }
            rows.Add((key, collection, Number(collection["weight"]), Number(baseline[key], Number(collection["weight"])), viewers.Count == 0 ? 1 : newChance / viewers.Count, viewers.Count == 0 ? 0 : completion / viewers.Count));
        }
        var recommendations = new JsonArray();
        var baseSum = rows.Sum(r => r.Base);
        var currentSum = rows.Sum(r => r.Weight);
        var activeEvent = collections.Any(p => p.Value is JsonObject c && IsActiveEvent(c, now));
        var allWeight = collections.Where(p => p.Value is JsonObject c && (Text(c, "type", "permanent") != "event" || IsActiveEvent(c, now))).Sum(p => Number((p.Value as JsonObject)?["weight"]));
        if (!double.IsFinite(baseSum) || !double.IsFinite(currentSum) || !double.IsFinite(allWeight)) throw new InvalidDataException("Collection weight totals are too large.");
        var duplicateWeight = rows.Sum(r => r.Weight * (1 - r.NewChance));
        var payoutWeight = duplicateWeight > 0 ? duplicateWeight : currentSum;
        var currentPayout = payoutWeight > 0 ? rows.Sum(r => (duplicateWeight > 0 ? r.Weight * (1 - r.NewChance) : r.Weight) / payoutWeight * Number(r.Collection["salvageValue"])) : 0;
        if (state is null) settings["targetScrapPerDuplicate"] = (long)Math.Clamp(Math.Round(currentPayout), 1, 1000000);
        var payoutScale = currentPayout > 0 && Math.Abs(Number(settings["targetScrapPerDuplicate"]) - currentPayout) >= .5 ? Number(settings["targetScrapPerDuplicate"]) / currentPayout : 1;
        var weightedNew = baseSum > 0 ? rows.Sum(r => r.Base / baseSum * r.NewChance) : 1;
        var maxBase = rows.Count > 0 ? rows.Max(r => r.Base) : 1;
        var rarityMean = baseSum > 0 ? rows.Sum(r => r.Base / baseSum * (maxBase > 0 ? r.Base / maxBase : 0)) : 0;
        var goal = Text(settings, "goal");
        var targets = rows.ToDictionary(r => r.Key, r =>
        {
            var score = goal == "long" ? (maxBase > 0 ? r.Base / maxBase : 0) - rarityMean : r.NewChance - weightedNew;
            var strength = goal == "relaxed" ? .5 : .25;
            return r.Base * (1 + strength * score);
        });
        // The centered targets preserve baseline total. A manual edit captures a fresh baseline.
        var step = 1.0;
        foreach (var r in rows)
        {
            var delta = Math.Abs(targets[r.Key] - r.Weight);
            if (delta > 0) step = Math.Min(step, .1 * r.Weight / delta);
        }
        var plannedWeights = rows.ToDictionary(r => r.Key, r => r.Weight + step * (targets[r.Key] - r.Weight));
        // Refuse drift if external files changed weights without resetting the baseline.
        var baselineMatchesTotal = Math.Abs(baseSum - currentSum) <= Math.Max(1, baseSum) * .000001;
        var withinBaseline = rows.All(r => r.Weight >= r.Base * .5 && r.Weight <= r.Base * 1.5
            && plannedWeights[r.Key] >= r.Base * .5 && plannedWeights[r.Key] <= r.Base * 1.5);
        foreach (var row in rows)
        {
            var after = plannedWeights[row.Key];
            if (viewers.Count > 0 && rows.Count > 1 && baselineMatchesTotal && withinBaseline && Math.Abs(after - row.Weight) > .000001
                && after >= row.Base * .5 && after <= row.Base * 1.5)
            {
                recommendations.Add(Change(row.Key, row.Collection, "weight", row.Weight, after,
                    allWeight > 0 ? row.Weight / allWeight : 0, allWeight > 0 ? after / allWeight : 0,
                    goal == "long" ? "Gently reinforce the starting rarity differences for a longer collection journey."
                        : "Give collections with more missing items a small share of permanent base pulls; estimated from current inventories."));
            }
            var beforeScrap = Number(row.Collection["salvageValue"]);
            var target = Math.Clamp(Math.Round(beforeScrap * payoutScale), 1, 1000000);
            var maxChange = Math.Max(1, Math.Floor(beforeScrap * .2));
            var afterScrap = Math.Clamp(target, Math.Max(1, beforeScrap - maxChange), Math.Min(1000000, beforeScrap + maxChange));
            if (beforeScrap is >= 1 and <= 1000000 && afterScrap != beforeScrap)
                recommendations.Add(Change(row.Key, row.Collection, "salvageValue", beforeScrap, afterScrap, 0, 0,
                    "Scale relative payouts toward your target average, rounded to whole Scrap. Existing duplicate items also use the new payout; earned balances stay unchanged."));
        }
        var limitations = new JsonArray("Estimates use current inventories and tier weights, not historical pull outcomes. They are not promised completion times or exact live odds.",
            "Only permanent collections with positive base weights are adjusted. Events, tiers, variants, items, badges, and earned balances stay unchanged.",
            "The baseline odds shown exclude featured boosts and duplicate protection. Spending and inflation are not inferred.");
        var automatic = settings["automatic"]?.GetValue<bool>() == true;
        var lastSample = Number(state?["lastSamplePulls"]);
        var enough = tracked >= lastSample && tracked - lastSample >= 100;
        var lastAt = DateTimeOffset.TryParse(Text(state, "lastAdjustedAtUtc"), out var parsed) ? parsed : now;
        var cooled = now - lastAt >= TimeSpan.FromHours(24);
        var protections = Number(profile["redeemDupProtectionTurns"]) > 0;
        var boosted = boost["enabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var active) && active;
        var reason = !automatic ? "Automatic adjustment is off." : !baselineMatchesTotal || !withinBaseline ? "Paused because base weights changed outside the assistant. Save settings to capture a new baseline." : boosted ? "Paused while a featured boost is enabled." : activeEvent ? "Paused while an event collection is active." : protections ? "Paused while duplicate protection is enabled." : !enough ? "Waiting for 100 new tracked pulls since the last settings change or adjustment." : !cooled ? "Waiting for the 24-hour adjustment cooldown." : recommendations.Count == 0 ? "Current values already match the bounded suggestions." : "Ready for a small automatic adjustment after a successful pull.";
        return new JsonObject
        {
            ["settings"] = settings.DeepClone(), ["recommendations"] = recommendations,
            ["summary"] = new JsonObject { ["viewerCount"] = viewers.Count, ["trackedPulls"] = tracked,
                ["estimatedDuplicateChance"] = currentSum > 0 ? rows.Sum(r => r.Weight / currentSum * (1 - r.NewChance)) : 0,
                ["meanCompletion"] = rows.Count > 0 ? rows.Average(r => r.Completion) : 0, ["currentScrapPerDuplicate"] = currentPayout,
                ["payoutWeighting"] = duplicateWeight > 0 ? "Estimated duplicate pull probabilities from current inventories" : "Permanent base pull probabilities (no duplicate evidence)", ["limitations"] = limitations },
            ["automatic"] = new JsonObject { ["eligible"] = automatic && baselineMatchesTotal && withinBaseline && !boosted && !activeEvent && !protections && enough && cooled && recommendations.Count > 0,
                ["reason"] = reason, ["minimumPulls"] = 100, ["cooldownHours"] = 24 }, ["status"] = reason
        };
    }

    private static bool IsActiveEvent(JsonObject collection, DateTimeOffset now)
        => Text(collection, "type") == "event" && collection["enabled"] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) && enabled
            && DateTimeOffset.TryParse(Text(collection, "activeFromUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start)
            && DateTimeOffset.TryParse(Text(collection, "activeUntilUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var end) && now >= start && now < end;

    private static JsonObject Change(string key, JsonObject collection, string field, double before, double after, double beforeProbability, double afterProbability, string reason)
        => new() { ["collectionKey"] = key, ["name"] = Text(collection, "displayName", key), ["field"] = field, ["before"] = before,
            ["after"] = after, ["beforeProbability"] = beforeProbability, ["afterProbability"] = afterProbability, ["reason"] = reason };

    private static Dictionary<string, double> ItemProbabilities(JsonObject collection, List<JsonObject> parts)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (parts.Count == 0) return result;
        var tiers = (collection["tiers"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(t => Number(t["weight"]) > 0 && parts.Any(p => Text(p, "tier") == Text(t, "id"))).ToList();
        var total = tiers.Sum(t => Number(t["weight"]));
        if (!double.IsFinite(total)) throw new InvalidDataException("Tier weight total is too large.");
        if (total <= 0) foreach (var part in parts) result[Text(part, "id")] = 1.0 / parts.Count;
        else foreach (var tier in tiers)
        {
            var group = parts.Where(p => Text(p, "tier") == Text(tier, "id")).ToList();
            foreach (var part in group) result[Text(part, "id")] = Number(tier["weight"]) / total / group.Count;
        }
        return result;
    }
    internal static string Text(JsonObject? obj, string key, string fallback = "") => obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;
    internal static double Number(JsonNode? node, double fallback = 0) => double.TryParse(node?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? value : fallback;
}
