using AsheTrader.Core;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    // Only the supplier coordinates a store delivery. Its inventory stays in process,
    // tied to one send command. It is never written into either journal or sent to the shop.
    private (Guid Command, long At, IReadOnlyDictionary<ItemKey, ulong> Counts)? settledSupplier;

    private void TryUseSettledVisitInventory(PreparedVisit next, PendingCommand[] settled)
    {
        var snapshot = settledSupplier;
        settledSupplier = null;
        var run = Run!;
        if (run.FriendRequestId is not { } order || order != run.Job.Definition.Id
            || run.Paused || run.TradeRecovery != null || next.Recovering
            || next.SenderPeerId != Settings.PeerId || settled.Length != 2
            || next.Sender.Stage != VisitPreparationStage.FinalInspect
            || next.Receiver.Stage != VisitPreparationStage.FinalInspect
            || snapshot is not { } supplier) return;

        var now = Environment.TickCount64;
        if (now - supplier.At is < 0 or > 5000) return;
        bool Live(PendingCommand pending, WorkerCommandKind kind, Guid peer, ulong character, ulong partner) =>
            pending.PeerId == peer && pending.Command.Kind == kind && pending.Command.JobId == order
            && pending.Command.Operation.CharacterId == character && pending.Command.Partner?.ContentId == partner
            && pending.LiveIssuedAt is { } issued && now - issued is >= 0 and <= 30000
            && pending.Response is { Success: true, Ambiguous: false, AutoReconciled: false,
                OperatorReviewed: false, NeverStarted: false, Unchanged: false } receipt
            && receipt.CommandId == pending.Command.Id;

        var send = Array.Find(settled, p => Live(p, WorkerCommandKind.SendBatch, next.SenderPeerId, next.SenderId, next.ReceiverId));
        var receive = Array.Find(settled, p => Live(p, WorkerCommandKind.ReceiveBatch, next.ReceiverPeerId, next.ReceiverId, next.SenderId));
        if (send?.Command.Id != supplier.Command || receive?.Response?.SettledFreeBagSlots is not { } free
            || free is < TradePlanner.MaxItemSlots or > 140) return;

        // With five physical slots free, even a trade with no stack merges fits.
        // At the bag boundary we need the exact per-item merge/overflow inspection.
        foreach (var line in next.Lines)
        {
            var item = run.VisitItems[line.ItemIndex];
            if (line.StackSize == 0 || item.PackedCargo.GetValueOrDefault(next.SenderId) != 0
                || item.PackedCargo.GetValueOrDefault(next.ReceiverId) != 0
                || !supplier.Counts.TryGetValue(new(item.Definition.ItemId, item.Definition.HighQuality), out var count)
                || count is 0 or > uint.MaxValue) return;
        }
        foreach (var line in next.Lines)
        {
            var item = run.VisitItems[line.ItemIndex].Definition;
            line.SenderBagQuantity = (uint)supplier.Counts[new(item.ItemId, item.HighQuality)];
            line.ReceiverFreeBagSlots = free;
            line.ReceiverBagCapacity = (uint)Math.Min(uint.MaxValue, (ulong)free * line.StackSize);
        }
        next.Sender.Stage = next.Receiver.Stage = VisitPreparationStage.Ready;
        RecordDiagnostic($"Shop continuation using verified settlement inventory; items={next.Lines.Count}; freeSlots={free}; skippedRemoteInspects={next.Lines.Count}");
    }
}
