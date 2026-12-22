using AsheTrader.Core;

namespace AsheTrader.Workflow;

public sealed partial class WorkflowService
{
    // Full bag contents stay in process. For a remote sender the existing verified
    // receipt only proves counts for the exact item/quality lines just traded.
    private (Guid Command, long At, IReadOnlyDictionary<ItemKey, ulong>? Counts)? localSettlement;

    private void TryUseSettledVisitInventory(PreparedVisit next, PendingCommand[] settled)
    {
        var snapshot = localSettlement;
        localSettlement = null;
        var run = Run!;
        var order = run.Job.Definition.Id;
        var localSender = next.SenderPeerId == Settings.PeerId;
        if (run.FriendRequestId.HasValue && (run.FriendRequestId != order || !localSender)
            || run.Paused || run.TradeRecovery != null || next.Recovering
            || settled.Length != 2
            || next.Sender.Stage != VisitPreparationStage.FinalInspect
            || next.Receiver.Stage != VisitPreparationStage.FinalInspect
            || snapshot is not { } local) return;

        var now = Environment.TickCount64;
        if (now - local.At is < 0 or > 5000) return;
        bool Live(PendingCommand pending, WorkerCommandKind kind, Guid peer, ulong character, ulong partner) =>
            pending.PeerId == peer && pending.Command.Kind == kind && pending.Command.JobId == order
            && pending.Command.Operation.CharacterId == character && pending.Command.Partner?.ContentId == partner
            && pending.LiveIssuedAt is { } issued && now - issued is >= 0 and <= 30000
            && pending.Response is { Success: true, Ambiguous: false, AutoReconciled: false,
                OperatorReviewed: false, NeverStarted: false, Unchanged: false } receipt
            && receipt.CommandId == pending.Command.Id;

        var send = Array.Find(settled, p => Live(p, WorkerCommandKind.SendBatch, next.SenderPeerId, next.SenderId, next.ReceiverId));
        var receive = Array.Find(settled, p => Live(p, WorkerCommandKind.ReceiveBatch, next.ReceiverPeerId, next.ReceiverId, next.SenderId));
        if (send == null || receive?.Response?.SettledFreeBagSlots is not { } free
            || local.Command != (localSender ? send : receive).Command.Id
            || free is < TradePlanner.MaxItemSlots or > 140) return;

        var counts = localSender ? local.Counts : send.Response!.TradeItems
            .ToDictionary(i => new ItemKey(i.ItemId, i.HighQuality), i => (ulong)i.CurrentQuantity.GetValueOrDefault());
        if (counts == null) return;
        // With five physical slots free, even a trade with no stack merges fits.
        // Relays also need exact merge room and saddlebag capacity to plan their next pickup.
        foreach (var line in next.Lines)
        {
            var item = run.VisitItems[line.ItemIndex];
            if (line.StackSize == 0 || item.PackedCargo.GetValueOrDefault(next.SenderId) != 0
                || item.PackedCargo.GetValueOrDefault(next.ReceiverId) != 0
                || item.Journal!.Plan.Allocations.Any(a => a.Legs.Count == 2
                    && (a.Legs[0].ReceiverId == next.SenderId || a.Legs[0].ReceiverId == next.ReceiverId))
                || !counts.TryGetValue(new(item.Definition.ItemId, item.Definition.HighQuality), out var count)
                || count is 0 or > uint.MaxValue) return;
        }
        foreach (var line in next.Lines)
        {
            var item = run.VisitItems[line.ItemIndex].Definition;
            line.SenderBagQuantity = (uint)counts[new(item.ItemId, item.HighQuality)];
            line.ReceiverFreeBagSlots = free;
            line.ReceiverBagCapacity = (uint)Math.Min(uint.MaxValue, (ulong)free * line.StackSize);
        }
        next.Sender.Stage = next.Receiver.Stage = VisitPreparationStage.Ready;
        RecordDiagnostic($"Trade continuation using verified settlement inventory; items={next.Lines.Count}; freeSlots={free}; skippedRemoteInspects={next.Lines.Count}");
    }
}
