using AsheTrader.Core;
using AsheTrader.Core.Jobs;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    // The sender can move items while the peer arms. Reuse the worker's live
    // baseline to protect each Hold again before any game action is queued.
    private void CheckShopSend(WorkerCommand command, IReadOnlyDictionary<ItemKey, uint> startingCounts)
    {
        if (Run is not { FriendRequestId: { } order, VisitMode: true } run) return;
        var sender = command.Operation.CharacterId;
        if (order != command.JobId || run.Visit?.SenderId != sender || run.Visit.SenderPeerId != Settings.PeerId
            || run.VisitBatch == null || command.TradeItems.Count != run.VisitBatch.Lines.Count)
            throw new InvalidDataException("This shop offer no longer matches the active provider and order.");
        foreach (var offered in run.VisitBatch.Lines)
        {
            var state = run.VisitItems[offered.ItemIndex];
            var key = new ItemKey(state.Definition.ItemId, state.Definition.HighQuality);
            if (!startingCounts.TryGetValue(key, out var bags) || bags < offered.Quantity
                || !command.TradeItems.Any(line => line.ItemId == key.ItemId && line.HighQuality == key.HighQuality
                    && line.Quantity == offered.Quantity))
                throw new InvalidOperationException("The prepared shop items changed before the trade. No offer was sent.");
            if (SourceHoldBatchQuantity(state.Journal!.Plan, offered.LegIndex, sender, bags, offered.Quantity,
                    state.Snapshots, state.Withdrawn, state.Deposited, state.PackedCargo.GetValueOrDefault(sender),
                    planningOnly: true) < offered.Quantity)
                throw new InvalidOperationException("Personal Hold preserved. The provider's available stock changed before sending.");
        }
    }

    private uint SourceHoldBatchQuantity(TransferPlan plan, int legIndex, ulong sourceId,
        uint bagQuantity, uint requested, IReadOnlyDictionary<ulong, JobCharacterSnapshot> snapshots,
        IReadOnlyDictionary<ulong, ulong> withdrawn, IReadOnlyDictionary<ulong, ulong> deposited,
        uint packedCargo = 0, bool planningOnly = false)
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
        if (available == 0 && !planningOnly)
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
