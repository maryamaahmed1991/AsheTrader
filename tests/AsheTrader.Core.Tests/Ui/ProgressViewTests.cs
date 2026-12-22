using AsheTrader.Core.Jobs;
using AsheTrader.Core.Ledger;
using AsheTrader.Core.Ui;
using static AsheTrader.Core.Tests.Jobs.JobPlannerTests;

namespace AsheTrader.Core.Tests.Ui;

public sealed class ProgressViewTests
{
    [Fact]
    public void StoreViewRebuildsOnlyOnSnapshotOrFilterChanges()
    {
        var scans = 0;
        var view = new SnapshotView<(int[] Items, int Minimum), int[]>(key =>
        {
            scans++;
            return key.Items.Where(item => item >= key.Minimum).ToArray();
        });
        var first = Enumerable.Range(0, 10_000).ToArray();
        var all = view.Get((first, 0));
        for (var i = 0; i < 1000; i++) Assert.Same(all, view.Get((first, 0)));
        Assert.Equal(1, scans);
        Assert.Single(view.Get((first, 9999)));
        Assert.Empty(view.Get(([7], 9999)));
        Assert.Equal(3, scans);
    }

    [Fact]
    public void ProgressReusesValidatedTotalsAndRefreshesForNewOperationsAndCheckpoints()
    {
        var job = Job([1], (2, 80));
        job.RelayCharacters[PeerB] = 3;
        var ledger = TransferJobLedger.Create(JobPlanner.Plan(job, [Character(1, PeerA, 80), Character(2, PeerA), Character(3, PeerB)]));
        var cache = new TransferProgressCache();
        var journal = ledger.Journal;
        var allocation = Assert.Single(journal.Plan.Allocations);
        var empty = cache.Get(journal, 1);
        Assert.Equal(new TransferProgressView.Recipient(80, 0), empty.ForRecipient(2));
        for (var i = 0; i < 1000; i++) Assert.Same(empty, cache.Get(journal, 1));
        foreach (var (legIndex, amount) in new (int, uint)[] { (0, 60), (1, 15), (1, 20) })
        {
            var operation = ledger.PrepareBatch(allocation.Id, legIndex, amount);
            ledger.MarkIssued(operation.Id);
            var before = cache.Get(journal, 1);
            var leg = allocation.Legs[legIndex];
            ledger.RecordObservation(operation.Id, ObservationSide.Sender, new()
                { PeerId = leg.SenderPeerId, CharacterId = leg.SenderId, Quantity = amount, Verified = true });
            ledger.RecordObservation(operation.Id, ObservationSide.Receiver, new()
                { PeerId = leg.ReceiverPeerId, CharacterId = leg.ReceiverId, Quantity = amount, Verified = true });
            Assert.True(ledger.TryCommit(operation.Id, out var error), error);
            var after = cache.Get(journal, 1);
            Assert.NotSame(before, after);
            Assert.Equal(ledger.DeliveredTo(2), after.ForRecipient(2).Delivered);
            Assert.Equal(ledger.RelayCargo(3), after.RelayCargo(3));
            Assert.Equal(ledger.RemainingForLeg(allocation.Id, 0), after.ForPickup(allocation.Id).Remaining);
        }
        var last = cache.Get(journal, 1);
        Assert.Equal(3, last.CommittedBatches);
        Assert.Equal(35UL, last.ForRecipient(2).Delivered);
        Assert.Equal(25UL, last.RelayCargo(3));
        Assert.NotSame(last, cache.Get(journal, 2));
        var other = TransferJobLedger.Create(journal.Plan).Journal;
        Assert.Equal(0, cache.Get(other, 2).CommittedBatches);
        journal.Operations[0].SenderObservation = null;
        Assert.Throws<InvalidDataException>(() => cache.Get(journal, 3));
    }

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HistoryCachesOneSelectionAndKeepsFullQualityAndCoverageData()
    {
        var observations = Enumerable.Range(1, 40).Reverse().Select(i =>
            new LedgerBatch(PeerA, "a", i, Start.AddMinutes(i), Start.AddMinutes(i - 1), [],
                [new(1, false, 42, true), new(1, false, -i, false), new(15, true, i, false), new(15, false, -i, true)])).ToArray();
        var history = new LedgerHistoryView(observations);
        Assert.Equal(new LedgerHistoryView.Summary(2, -40), history.SummaryAt(0));
        Assert.Equal(new LedgerHistoryView.Summary(2, -1), history.SummaryAt(39));
        var hq = history.ForItem(new(15, true));
        for (var i = 0; i < 1000; i++) Assert.Same(hq, history.ForItem(new(15, true)));
        Assert.Equal(12, hq.Length);
        Assert.Equal(29, hq[^1].Batch.Sequence);
        Assert.Equal(40, Assert.Single(hq[0].Changes).Delta);
        Assert.True(Assert.Single(history.ForItem(new(15, false))[0].Changes).Baseline);
        Assert.Empty(history.ForItem(new(20, false)));
        Assert.Empty(new LedgerHistoryView([]).ForItem(new(15, true)));
    }

    [Fact]
    public void IndexedMatchingHandlesRepeatedItemsSharedIntervalsAndOutOfOrderEvidence()
    {
        LedgerBatch Batch(Guid source, ulong character, int minute, long delta) => new(
            source, "a", minute, Start.AddMinutes(minute), Start.AddMinutes(minute - 1),
            [new(character.ToString(), character, "x", "", [])], [new(5, false, delta, false), new(5, true, delta, false)]);
        LedgerTransfer Movement(int second, long quantity) => new(Guid.NewGuid(), 5, false, 1, 2, quantity, Start.AddSeconds(second));
        var late = Movement(120, 6);
        var evidence = new[] { late, Movement(60, 5), Movement(0, 4), Movement(1, 3), Movement(45, 50), late };
        var rows = LedgerProjection.Build([Batch(PeerB, 2, 2, 7), Batch(PeerA, 1, 2, -7) with { Transfers = evidence },
            Batch(PeerB, 2, 1, 9), Batch(PeerA, 1, 1, -10)], new(Start, Start.AddDays(1)));
        // The first receiver can cover only 9. The next interval can cover 6.
        Assert.Equal(15, rows[0].MatchedInternal);
        Assert.Equal(2, rows[0].Lost);
        Assert.Equal(1, rows[0].Gained);
        Assert.Equal(0, rows[1].MatchedInternal);
        Assert.Equal(17, rows[1].Lost);
    }
}
