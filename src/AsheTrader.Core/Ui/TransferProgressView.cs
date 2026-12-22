using AsheTrader.Core.Jobs;

namespace AsheTrader.Core.Ui;

/// <summary>Read-only, validated totals for a rendered job. Never used to authorize game operations.</summary>
public sealed class TransferProgressView
{
    public readonly record struct Recipient(ulong Planned, ulong Delivered);
    public readonly record struct Pickup(ulong SourceId, ulong RecipientId, ulong Remaining);
    private readonly Dictionary<ulong, Recipient> recipients = [];
    private readonly Dictionary<ulong, ulong> cargo = [];
    private readonly Dictionary<Guid, Pickup> pickups = [];
    private readonly (TransferJobState State, int Count, Guid? Id, TransferOperationState? Last) marker;
    public int CommittedBatches { get; }
    public Recipient ForRecipient(ulong id) => recipients.GetValueOrDefault(id);
    public ulong RelayCargo(ulong id) => cargo.GetValueOrDefault(id);
    public Pickup ForPickup(Guid id) => pickups[id];
    private static (TransferJobState, int, Guid?, TransferOperationState?) Marker(TransferJobJournal journal)
    {
        var last = journal.Operations.LastOrDefault();
        return (journal.State, journal.Operations.Count, last?.Id, last?.State);
    }
    internal bool Current(TransferJobJournal journal) => marker == Marker(journal);

    internal TransferProgressView(TransferJobJournal journal)
    {
        // Preserve all journal validation, including two-sided commit evidence.
        _ = new TransferJobLedger(journal);
        marker = Marker(journal);
        var totals = new Dictionary<(Guid, int), ulong>();
        foreach (var op in journal.Operations)
        {
            if (op.State != TransferOperationState.Committed) continue;
            var key = (op.AllocationId, op.LegIndex);
            totals[key] = checked(totals.GetValueOrDefault(key) + op.Quantity);
            CommittedBatches++;
        }
        foreach (var allocation in journal.Plan.Allocations)
        {
            var recipient = allocation.RecipientCharacterId;
            var collected = totals.GetValueOrDefault((allocation.Id, 0));
            var delivered = totals.GetValueOrDefault((allocation.Id, allocation.Legs.Count - 1));
            pickups.Add(allocation.Id, new(allocation.SourceCharacterId, recipient, checked(allocation.Quantity - collected)));
            var current = ForRecipient(recipient);
            recipients[recipient] = new(checked(current.Planned + allocation.Quantity), checked(current.Delivered + delivered));
            if (allocation.Legs.Count == 2)
            {
                var relay = allocation.Legs[0].ReceiverId;
                cargo[relay] = checked(RelayCargo(relay) + (collected - delivered));
            }
        }
    }
}

/// <summary>SaveRun advances the revision for both private transfers and store deliveries.</summary>
public sealed class TransferProgressCache
{
    private long revision;
    private readonly Dictionary<TransferJobJournal, TransferProgressView> snapshots = new(ReferenceEqualityComparer.Instance);

    public TransferProgressView Get(TransferJobJournal journal, long journalRevision)
    {
        if (revision != journalRevision)
        {
            snapshots.Clear();
            revision = journalRevision;
        }
        // A newly issued operation can be displayed while its checkpoint is being saved.
        if (!snapshots.TryGetValue(journal, out var view) || !view.Current(journal)) snapshots[journal] = view = new(journal);
        return view;
    }
}
