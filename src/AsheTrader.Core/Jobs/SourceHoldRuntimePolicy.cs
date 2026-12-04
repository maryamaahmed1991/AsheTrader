namespace AsheTrader.Core.Jobs;

/// <summary>Applies a planned personal reserve to an already observed carried balance.</summary>
public static class SourceHoldRuntimePolicy
{
    /// <summary>
    /// Retainer stock is the planning cache less this job's confirmed withdrawals, plus
    /// confirmed deposits. Packed cargo is only stock moved into saddlebags by this job;
    /// pre-existing personal saddlebag stock is not part of the source budget.
    /// This deliberately adds no storage scans and cannot detect changes to unseen retainers.
    /// </summary>
    public static uint AvailableCarried(uint bagQuantity, ulong protectedStock,
        ulong cachedRetainerQuantity, ulong withdrawn, ulong deposited, ulong packedCargo = 0)
    {
        var remainingRetainers = cachedRetainerQuantity > withdrawn ? cachedRetainerQuantity - withdrawn : 0;
        // Reduce the reserve rather than adding potentially large cached balances together.
        var carriedReserve = protectedStock - Math.Min(protectedStock, remainingRetainers);
        carriedReserve -= Math.Min(carriedReserve, deposited);
        carriedReserve -= Math.Min(carriedReserve, packedCargo);
        return carriedReserve >= bagQuantity ? 0 : bagQuantity - (uint)carriedReserve;
    }
}
