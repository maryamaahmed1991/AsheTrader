namespace AsheTrader.Core.Store;

/// <summary>Personal stock is excluded before the service applies outstanding request reservations.</summary>
public static class SupplyStockPolicy
{
    public const ulong MaximumPublishedQuantity = 1_000_000_000;

    public static ulong PublishableQuantity(ulong total, ulong hold) =>
        Math.Min(total > hold ? total - hold : 0, MaximumPublishedQuantity);
}
