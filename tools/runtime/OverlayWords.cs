using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitOS.Runtime;

// Puts a game's own words on its stream overlay ("NEW TREAT" instead of "NEW COMPONENT"). Only labels that
// still match the previous automatic wording are replaced, so anything a streamer typed stays as it is.
internal static partial class OverlayWords
{
    private static readonly string[] Colors =
        ["backgroundColor", "panelColor", "accentColor", "textColor", "mutedColor", "labelColor", "barColor"];

    public static Dictionary<string, string> For(JsonObject? profile)
    {
        string Word(string key, string fallback)
        {
            var value = JsonUtil.String(profile, key).Trim();
            return (value.Length == 0 ? fallback : value).ToUpperInvariant();
        }
        var item = Word("itemSingular", "component");
        var collection = Word("collectionSingular", "collection");
        // The original game keeps its original wording.
        var original = item == "COMPONENT";
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["eyebrow"] = Fit(original ? "CIRCUIT SCAN" : Word("redemptionName", "circuit scan")),
            ["componentAcquired"] = Fit(original ? "COMPONENT ACQUIRED" : $"{item} FOUND"),
            ["collectionProgress"] = Fit($"{collection} PROGRESS"),
            ["newItem"] = Fit($"NEW {item}"),
            ["collectionComplete"] = Fit($"{collection} COMPLETE")
        };
    }

    // Returns only the labels that changed.
    public static JsonObject Apply(JsonObject config, JsonObject? before, JsonObject? after)
    {
        var changed = new JsonObject();
        if (config["labels"] is not JsonObject labels) return changed;
        var old = For(before);
        foreach (var (key, text) in For(after))
        {
            if (JsonUtil.String(labels, key) != old[key] || old[key] == text) continue;
            labels[key] = text;
            changed[key] = text;
        }
        return changed;
    }

    public static void ApplyColors(JsonObject config, JsonObject? colors)
    {
        if (colors is null || config["appearance"] is not JsonObject appearance) return;
        foreach (var key in Colors)
            if (colors[key] is JsonValue && HexColor().IsMatch(JsonUtil.String(colors, key))) appearance[key] = JsonUtil.String(colors, key);
    }

    private static string Fit(string text) => text.Length > 60 ? text[..60].TrimEnd() : text;

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}
