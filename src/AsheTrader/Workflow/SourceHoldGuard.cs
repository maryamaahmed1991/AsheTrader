using AsheTrader.Core.Jobs;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    private uint SourceHoldBatchQuantity(TransferPlan plan, int legIndex, ulong sourceId,
        uint bagQuantity, uint requested, IReadOnlyDictionary<ulong, JobCharacterSnapshot> snapshots,
        IReadOnlyDictionary<ulong, ulong> withdrawn, IReadOnlyDictionary<ulong, ulong> deposited,
        uint packedCargo = 0)
    {
        // Preserve the existing path for regular transfers, and never treat relay cargo
        // as that relay's personal source stock. Observations/cargo capacity stay unchanged.
        if (requested == 0 || plan.Definition.SourceHoldQuantity == 0 || legIndex != 0
            || !plan.Definition.Sources.Contains(sourceId)) return requested;
        var protectedStock = plan.ProtectedStock.GetValueOrDefault(sourceId);
        if (protectedStock == 0) return requested;
        if (!snapshots.TryGetValue(sourceId, out var snapshot))
            throw new InvalidDataException("Cannot verify the provider's personal Hold without its saved inventory snapshot. No held stock was offered.");
        var cachedRetainers = snapshot.Retainers.Aggregate(0UL, (sum, retainer) => checked(sum + retainer.Quantity));
        var available = SourceHoldRuntimePolicy.AvailableCarried(bagQuantity, protectedStock, cachedRetainers,
            withdrawn.GetValueOrDefault(sourceId), deposited.GetValueOrDefault(sourceId), packedCargo);
        if (available == 0)
        {
            var reason = $"Personal Hold preserved: provider {snapshot.Name} has no observed carried surplus for item {plan.Definition.ItemId}. Stock changed since planning. Refresh stock before starting another request. No held stock was offered.";
            // Repeating the same prepared allowance cannot resolve a depleted reserve.
            // Keep friend recovery in attention instead of repeatedly resuming this stop.
            BlockAutomaticFriendRecovery(reason);
            throw new InvalidOperationException(reason);
        }
        return Math.Min(requested, available);
    }
}
