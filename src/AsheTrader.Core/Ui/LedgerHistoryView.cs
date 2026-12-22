using AsheTrader.Core.Ledger;

namespace AsheTrader.Core.Ui;

/// <summary>Derived rows for one immutable period snapshot, in most-recent-first order.</summary>
public sealed class LedgerHistoryView(LedgerBatch[] batches)
{
    public readonly record struct Summary(int Changes, long Gil);
    public readonly record struct ItemObservation(LedgerBatch Batch, LedgerChange[] Changes);

    private readonly Summary?[] summaries = new Summary?[batches.Length];
    private LedgerKey? detailKey;
    private ItemObservation[] details = [];

    // A baseline can contain tens of thousands of inventory lines. Only read a
    // batch when its page is shown, and only once during this snapshot's lifetime.
    public Summary SummaryAt(int index)
    {
        if (summaries[index] is { } cached) return cached;
        int count = 0;
        long gil = 0;
        foreach (var change in batches[index].Changes)
        {
            if (change.Baseline) continue;
            count++;
            if (change.ItemId == 1) gil = checked(gil + change.Delta);
        }
        var summary = new Summary(count, gil);
        summaries[index] = summary;
        return summary;
    }

    // Keep only the selected item's details, including an empty result.
    public ItemObservation[] ForItem(LedgerKey key)
    {
        if (detailKey == key) return details;
        var matches = new List<ItemObservation>(12);
        foreach (var batch in batches)
        {
            List<LedgerChange>? lines = null;
            foreach (var change in batch.Changes)
                if (change.Key == key) (lines ??= []).Add(change);
            if (lines == null) continue;
            matches.Add(new(batch, lines.ToArray()));
            if (matches.Count == 12) break;
        }
        details = matches.ToArray();
        detailKey = key;
        return details;
    }
}
