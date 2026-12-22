namespace AsheTrader.Core.Ledger;

/// <summary>Detached cache accounting. Never invents losses from missing owners or storage.</summary>
public sealed class LedgerBook
{
    private readonly Dictionary<string, LedgerBucket> buckets = [];
    private readonly List<LedgerBatch> batches = [];
    private readonly HashSet<(Guid, uint, bool)> transfers = [];
    public Guid Source { get; }
    public long Sequence => batches.Count == 0 ? 0 : batches[^1].Sequence;
    public DateTimeOffset? LastAt => batches.Count == 0 ? null : batches[^1].At;
    public IReadOnlyList<LedgerBatch> Batches => batches;
    public IReadOnlyCollection<LedgerBucket> Buckets => buckets.Values;
    public LedgerBook(Guid source) { if (source == Guid.Empty) throw new ArgumentException("Missing ledger source."); Source = source; }

    public LedgerBatch? Prepare(string name, DateTimeOffset at, IReadOnlyList<LedgerBucket> snapshot, IEnumerable<LedgerTransfer>? movements = null)
    {
        if (LastAt.HasValue && at <= LastAt) throw new InvalidDataException("Ledger observation must advance in time.");
        ValidateBuckets(snapshot);
        // ValidateBuckets has already established unique incoming IDs.
        if (snapshot.Count(b => buckets.ContainsKey(b.Id)) != buckets.Count)
            throw new InvalidDataException("An already tracked owner or storage group is unavailable. Previous balances are retained.");
        return Compare(name, at, snapshot, movements);
    }

    // For a complete local read, compare every observed bucket. During history
    // replay/sync, omitted buckets are unchanged by definition and contribute zero.
    private LedgerBatch? Compare(string name, DateTimeOffset at, IReadOnlyList<LedgerBucket> snapshot, IEnumerable<LedgerTransfer>? movements)
    {
        // Newly visible storage may contain items just moved out of already visible
        // storage. Rebase the complete observation rather than inventing a loss on
        // one side and an unrelated opening balance on the other.
        var coverageChanged = snapshot.Any(b => !buckets.TryGetValue(b.Id, out var old) || old.Coverage != b.Coverage);
        var changed = new List<LedgerBucket>();
        var deltas = new Dictionary<(LedgerKey Key, bool Baseline), long>();
        foreach (var bucket in snapshot)
        {
            buckets.TryGetValue(bucket.Id, out var previous);
            if (previous != null && previous.Coverage == bucket.Coverage &&
                previous.Items.AsSpan().SequenceEqual(bucket.Items)) continue;
            var current = bucket.Items.ToDictionary(i => i.Key, i => i.Quantity);
            var old = previous?.Items.ToDictionary(i => i.Key, i => i.Quantity) ?? [];
            var baseline = coverageChanged;
            if (previous != null && previous.Coverage == bucket.Coverage && current.Count == old.Count && current.All(p => old.GetValueOrDefault(p.Key) == p.Value)) continue;
            changed.Add(bucket);
            foreach (var key in current.Keys.Union(old.Keys))
            {
                var delta = checked(current.GetValueOrDefault(key) - old.GetValueOrDefault(key));
                var group = (key, baseline);
                deltas[group] = checked(deltas.GetValueOrDefault(group) + delta);
            }
        }
        var evidence = (movements ?? []).Where(t => !transfers.Contains((t.Id, t.ItemId, t.HighQuality)))
            .DistinctBy(t => (t.Id, t.ItemId, t.HighQuality)).ToArray();
        if (changed.Count == 0 && evidence.Length == 0) return null;
        return new(Source, name, Sequence + 1, at, LastAt, changed.ToArray(), deltas.Where(d => d.Value != 0)
            .Select(d => new LedgerChange(d.Key.Key.ItemId, d.Key.Key.HighQuality, d.Value, d.Key.Baseline)).ToArray()) { Transfers = evidence };
    }

    public void ValidateNext(LedgerBatch batch)
    {
        if (batch.Source != Source || batch.Sequence != Sequence + 1 || batch.Name is null || batch.Name.Length > 128
            || batch.Buckets is null || batch.Changes is null || batch.Changes.Length > 100_000
            || batch.At > DateTimeOffset.UtcNow.AddMinutes(5) || batch.At.Year < 2020 || batch.PreviousAt != LastAt
            || LastAt.HasValue && batch.At <= LastAt)
            throw new InvalidDataException("Invalid ledger sequence or metadata.");
        ValidateBuckets(batch.Buckets);
        if (batch.Transfers == null || batch.Transfers.Length > 100_000 || batch.Transfers.Any(t => t == null || t.Id == Guid.Empty
            || t.ItemId == 0 || t.Sender == 0 || t.Receiver == 0 || t.Sender == t.Receiver || t.Quantity <= 0 || t.Quantity > 100_000_000_000L
            || t.At > batch.At.AddMinutes(5)) || batch.Transfers.Select(t => (t.Id, t.ItemId, t.HighQuality)).Distinct().Count() != batch.Transfers.Length)
            throw new InvalidDataException("Invalid ledger transfer evidence.");
        // Recompute changes from prior persisted buckets. Remote peers cannot send an
        // inconsistent set of claimed gains alongside a different closing balance.
        if (buckets.Count + batch.Buckets.Count(b => !buckets.ContainsKey(b.Id)) > 20_000)
            throw new InvalidDataException("Invalid ledger inventory groups.");
        var expected = Compare(batch.Name, batch.At, batch.Buckets, batch.Transfers);
        if (expected == null || expected.Buckets.Length != batch.Buckets.Length || expected.Transfers.Length != batch.Transfers.Length
            || !expected.Changes.OrderBy(c => c.ItemId).ThenBy(c => c.HighQuality).ThenBy(c => c.Baseline)
                .SequenceEqual(batch.Changes.OrderBy(c => c.ItemId).ThenBy(c => c.HighQuality).ThenBy(c => c.Baseline)))
            throw new InvalidDataException("Ledger changes do not reconcile with stored balances.");
    }
    public void Apply(LedgerBatch batch)
    {
        ValidateNext(batch);
        foreach (var bucket in batch.Buckets) buckets[bucket.Id] = bucket;
        foreach (var transfer in batch.Transfers) transfers.Add((transfer.Id, transfer.ItemId, transfer.HighQuality));
        batches.Add(batch);
    }
    private static void ValidateBuckets(IReadOnlyList<LedgerBucket> values)
    {
        if (values.Count > 20_000 || values.Any(b => b == null || string.IsNullOrEmpty(b.Id) || b.Id.Length > 80
            || b.CharacterId == 0 || b.Character == null || b.Character.Length > 160 || b.Coverage == null || b.Coverage.Length > 128
            || b.Items == null || b.Items.Length > 2000) || values.Select(b => b.Id).Distinct().Count() != values.Count)
            throw new InvalidDataException("Invalid ledger inventory groups.");
        foreach (var bucket in values)
            if (bucket.Items.Any(i => i == null || i.ItemId == 0 || i.Quantity < 0 || i.Quantity > 100_000_000_000L)
                || bucket.Items.Select(i => i.Key).Distinct().Count() != bucket.Items.Length)
                throw new InvalidDataException("Invalid ledger item quantities.");
    }
}

public static class LedgerProjection
{
    public static LedgerRow[] Build(IEnumerable<LedgerBatch> source, LedgerPeriod period)
    {
        var batches = source as LedgerBatch[] ?? source.ToArray();
        var totals = new Dictionary<LedgerKey, long[]>();
        foreach (var batch in batches.Where(b => b.At < period.End))
        foreach (var c in batch.Changes)
        {
            if (!totals.TryGetValue(c.Key, out var t)) totals[c.Key] = t = new long[4];
            var index = batch.At < period.Start ? 0 : c.Baseline ? 1 : c.Delta > 0 ? 2 : 3;
            t[index] = checked(t[index] + (index == 3 ? -c.Delta : c.Delta));
        }
        var rows = totals.Select(p => new LedgerRow(p.Key, p.Value[0], p.Value[1], p.Value[2], p.Value[3],
            checked(p.Value[0] + p.Value[1] + p.Value[2] - p.Value[3]))).OrderBy(r => r.Key.ItemId).ThenBy(r => r.Key.HighQuality).ToArray();
        if (!batches.Any(b => b.Transfers.Length != 0) || batches.All(b => b.Source == batches[0].Source)) return rows;
        var owners = batches.SelectMany(b => b.Buckets.Select(bucket => (bucket.CharacterId, b.Source)))
            .Distinct().GroupBy(p => p.CharacterId).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Source);
        // Validated observations on a source cover disjoint (PreviousAt, At] intervals.
        // Process transfers chronologically so each expired or consumed observation is
        // discarded once, even when many trades of the same item share one interval.
        var candidates = new Dictionary<(Guid Source, LedgerKey Key, bool Gain), Queue<Candidate>>();
        foreach (var batch in batches.Where(b => b.PreviousAt.HasValue && b.At >= period.Start && b.At < period.End).OrderBy(b => b.At))
        foreach (var change in batch.Changes)
        {
            if (change.Baseline || change.Delta == 0) continue;
            var id = (batch.Source, change.Key, change.Delta > 0);
            if (!candidates.TryGetValue(id, out var queue)) candidates.Add(id, queue = new());
            queue.Enqueue(new Candidate(batch, change));
        }
        Candidate? Find(Guid owner, LedgerKey key, bool gain, DateTimeOffset at)
        {
            if (!candidates.TryGetValue((owner, key, gain), out var queue)) return null;
            while (queue.TryPeek(out var candidate))
            {
                if (candidate.Remaining != 0 && candidate.Batch.At >= at)
                    return candidate.Batch.PreviousAt < at ? candidate : null;
                queue.Dequeue();
            }
            return null;
        }
        var matched = new Dictionary<LedgerKey, long>();
        foreach (var t in batches.SelectMany(b => b.Transfers).DistinctBy(t => (t.Id, t.ItemId, t.HighQuality)).OrderBy(t => t.At))
        {
            if (!owners.TryGetValue(t.Sender, out var sender) || !owners.TryGetValue(t.Receiver, out var receiver) || sender == receiver) continue;
            var key = new LedgerKey(t.ItemId, t.HighQuality);
            var outgoing = Find(sender, key, false, t.At);
            var incoming = Find(receiver, key, true, t.At);
            if (outgoing == null || incoming == null) continue;
            var quantity = Math.Min(t.Quantity, Math.Min(-outgoing.Remaining, incoming.Remaining));
            outgoing.Remaining += quantity; incoming.Remaining -= quantity;
            matched[key] = checked(matched.GetValueOrDefault(key) + quantity);
        }
        return rows.Select(r => r with { Gained = r.Gained - matched.GetValueOrDefault(r.Key), Lost = r.Lost - matched.GetValueOrDefault(r.Key),
            MatchedInternal = matched.GetValueOrDefault(r.Key) }).ToArray();
    }
    private sealed class Candidate(LedgerBatch batch, LedgerChange change)
    {
        public LedgerBatch Batch { get; } = batch;
        public long Remaining { get; set; } = change.Delta;
    }
}
