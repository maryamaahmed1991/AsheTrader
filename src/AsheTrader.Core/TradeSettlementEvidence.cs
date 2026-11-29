namespace AsheTrader.Core;

/// <summary>Closed UI alone never proves a trade; require our accepted offer and exact inventory changes.</summary>
public static class TradeSettlementEvidence
{
    public static bool CanVerify(bool receiver, bool incomingAccepted, bool finalConfirmationSent) =>
        finalConfirmationSent || receiver && incomingAccepted;

    public static bool InventoryMatches(bool receiver, IReadOnlyDictionary<ItemKey, ulong> before,
        IReadOnlyDictionary<ItemKey, ulong> after, IReadOnlyDictionary<ItemKey, ulong> expected)
    {
        if (expected.Count == 0 || expected.Values.Any(quantity => quantity == 0)) return false;
        foreach (var key in before.Keys.Union(after.Keys).Union(expected.Keys))
        {
            var old = before.GetValueOrDefault(key);
            var current = after.GetValueOrDefault(key);
            var quantity = expected.GetValueOrDefault(key);
            if (receiver ? current < old || current - old != quantity : old < current || old - current != quantity)
                return false;
        }
        return true;
    }
}
