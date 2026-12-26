using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

// The one way to change a viewer's Scrap. Record() moves wallet["scrap"] and appends the matching
// history entry on the same in-memory viewer, so both land in the caller's single inventory write.
// Callers own the InventoryLock and the persist, and must discard the inventory if this throws.
//
// viewer["scrapHistory"] is an array, oldest first:
//   { atUtc, amount (signed), reason, balance (after the change), detail? }
internal static class ScrapLedger
{
    // Per viewer. The oldest entries drop off first, which bounds the growth of inventory.json,
    // its retained backups, and the Appwrite json column.
    public const int MaxEntries = 50;
    public const int MaxDetailLength = 120;

    public const string Salvage = "salvage";
    public const string Achievement = "achievement";
    // Written by the ledger itself, never passed to Record.
    public const string Opening = "opening";       // balance that existed before history began
    public const string Untracked = "untracked";   // balance changed without an entry (older version, hand edit)

    private const string HistoryKey = "scrapHistory";
    private const string WalletKey = "wallet";
    private const string CurrencyKey = "scrap";

    // Applies a signed change and returns the new balance. Everything is validated before the viewer
    // is touched. A zero amount is not a change and records nothing.
    public static long Record(JsonObject viewer, long amount, string reason, DateTimeOffset now, string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason is Opening or Untracked)
            throw new ArgumentException("A Scrap change needs its own reason.", nameof(reason));
        var balance = Balance(viewer);
        if (amount == 0) return balance;
        var newBalance = checked(balance + amount);
        if (newBalance < 0) throw new InvalidOperationException("Not enough Scrap for this change.");

        SyncHistory(viewer, now);
        if (viewer[WalletKey] is not JsonObject wallet) { wallet = new JsonObject(); viewer[WalletKey] = wallet; }
        wallet[CurrencyKey] = newBalance;
        Append(viewer, now, amount, reason, newBalance, detail);
        return newBalance;
    }

    // Makes history agree with the wallet without changing the balance: a wallet with no history gets
    // an opening entry, and a balance that moved without an entry gets an "untracked" one. Idempotent.
    public static void SyncHistory(JsonObject viewer, DateTimeOffset now)
    {
        var balance = Balance(viewer);
        if (viewer[HistoryKey] is JsonArray { Count: > 0 } history)
        {
            var last = EntryBalance(history[^1]);
            if (last != balance) Append(viewer, now, balance - last, Untracked, balance, null);
        }
        else if ((viewer[WalletKey] as JsonObject)?.ContainsKey(CurrencyKey) == true)
            Append(viewer, now, 0, Opening, balance, null);
    }

    // Current balance. Throws on a damaged wallet or history instead of treating it as empty.
    public static long Balance(JsonObject viewer)
    {
        var wallet = viewer[WalletKey] as JsonObject;
        if (viewer.ContainsKey(WalletKey) && wallet is null) throw new InvalidDataException("Viewer wallet must be an object.");
        long balance = 0;
        if (wallet?.ContainsKey(CurrencyKey) == true && (!TryInteger(wallet[CurrencyKey], out balance) || balance < 0))
            throw new InvalidDataException("Viewer Scrap balance is invalid.");
        if (viewer.ContainsKey(HistoryKey))
        {
            if (viewer[HistoryKey] is not JsonArray history) throw new InvalidDataException("Viewer Scrap history must be an array.");
            if (history.Count > 0) _ = EntryBalance(history[^1]);
        }
        return balance;
    }

    // Read-only copy for display, newest first.
    public static JsonArray Recent(JsonObject viewer) => new(
        (viewer[HistoryKey] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Reverse()
        .Take(MaxEntries).Select(entry => entry.DeepClone()).ToArray());

    private static void Append(JsonObject viewer, DateTimeOffset now, long amount, string reason, long balance, string? detail)
    {
        if (viewer[HistoryKey] is not JsonArray history) { history = new JsonArray(); viewer[HistoryKey] = history; }
        var entry = new JsonObject
        {
            ["atUtc"] = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["amount"] = amount, ["reason"] = reason, ["balance"] = balance
        };
        if (!string.IsNullOrWhiteSpace(detail)) entry["detail"] = Shorten(detail.Trim());
        history.Add(entry);
        while (history.Count > MaxEntries) history.RemoveAt(0);
    }

    private static string Shorten(string text)
    {
        if (text.Length <= MaxDetailLength) return text;
        // Never cut an emoji in half: a lone surrogate is not valid JSON text.
        var length = char.IsHighSurrogate(text[MaxDetailLength - 1]) ? MaxDetailLength - 1 : MaxDetailLength;
        return text[..length];
    }

    private static long EntryBalance(JsonNode? entry)
        => entry is JsonObject row && TryInteger(row["balance"], out var balance) && balance >= 0
            ? balance
            : throw new InvalidDataException("Viewer Scrap history is invalid.");

    private static bool TryInteger(JsonNode? node, out long value)
    {
        value = 0;
        return node is JsonValue number && (number.TryGetValue(out value)
            || (number.GetValueKind() is JsonValueKind.Number or JsonValueKind.String
                && long.TryParse(number.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)));
    }
}
