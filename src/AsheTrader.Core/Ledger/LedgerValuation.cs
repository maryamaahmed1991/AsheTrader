using System.Globalization;
using System.Numerics;
using AsheTrader.Core.Search;

namespace AsheTrader.Core.Ledger;

public sealed record LedgerValuationSummary(BigInteger NetValue, int ObservedItems, int PricedItems)
{
    public int UnpricedItems => ObservedItems - PricedItems;
}

/// <summary>Optional list-specific estimates; never changes gil, stock history or store prices.</summary>
public static class LedgerValuation
{
    public static LedgerPriceItem[] ResolveItems(IEnumerable<LedgerPriceItem> catalogue, string query)
    {
        var terms = ItemSearchQuery.Parse(query);
        return catalogue.Where(i => i.ItemId > 1 && (terms.Count == 0 || terms.Any(t => i.Name.Contains(t, StringComparison.OrdinalIgnoreCase))))
            .DistinctBy(i => i.ItemId).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ItemId).ToArray();
    }

    public static LedgerValuationSummary Evaluate(IEnumerable<LedgerRow> rows, IReadOnlyDictionary<uint, long> prices)
    {
        var observed = new HashSet<uint>();
        var priced = new HashSet<uint>();
        var value = BigInteger.Zero;
        foreach (var row in rows)
        {
            if (row.Key.ItemId <= 1) continue;
            observed.Add(row.Key.ItemId);
            if (!prices.TryGetValue(row.Key.ItemId, out var price) || price < 0) continue;
            priced.Add(row.Key.ItemId);
            // Opening stock and newly discovered storage are deliberately excluded.
            value += (new BigInteger(row.Gained) - row.Lost) * price;
        }
        return new(value, observed.Count, priced.Count);
    }

    public static bool TryReadUnitPrice(string text, out long? price)
    {
        price = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount < 0) return false;
        price = amount;
        return true;
    }

    public static Dictionary<Guid, Dictionary<uint, long>> CopyPrices(IReadOnlyDictionary<Guid, Dictionary<uint, long>> prices) =>
        prices.ToDictionary(p => p.Key, p => new Dictionary<uint, long>(p.Value));
}
