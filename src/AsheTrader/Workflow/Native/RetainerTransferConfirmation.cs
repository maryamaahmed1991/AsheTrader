using AsheTrader.Core;

namespace AsheTrader.Workflow.Native;

/// <summary>
/// Confirms one issued retainer movement from both inventories without scheduling another command.
/// Pacing is measured from dispatch, so verification does not add a second fixed delay.
/// </summary>
internal sealed class RetainerTransferConfirmation
{
    public const int MinimumIntervalMilliseconds = 350;
    internal const int TimeoutMs = 15_000;
    private readonly Dictionary<ItemKey, ulong> beforeBags;
    private readonly Dictionary<ItemKey, ulong> beforeRetainer;
    private readonly ItemKey item;
    private readonly uint quantity;
    private readonly bool deposit;
    private long startedAt;
    private long? lastMatchAt;
    private int matchingObservations;

    public RetainerTransferConfirmation(long startedAt, IReadOnlyDictionary<ItemKey, ulong> beforeBags,
        IReadOnlyDictionary<ItemKey, ulong> beforeRetainer, ItemKey item, uint quantity, bool deposit)
    {
        ArgumentNullException.ThrowIfNull(beforeBags);
        ArgumentNullException.ThrowIfNull(beforeRetainer);
        if (quantity == 0) throw new ArgumentOutOfRangeException(nameof(quantity), "A positive transfer quantity is required.");
        this.startedAt = startedAt;
        this.beforeBags = new(beforeBags);
        this.beforeRetainer = new(beforeRetainer);
        this.item = item;
        this.quantity = quantity;
        this.deposit = deposit;
    }

    public bool Observe(long now, Dictionary<ItemKey, ulong> bags, Dictionary<ItemKey, ulong> retainer)
    {
        ArgumentNullException.ThrowIfNull(bags);
        ArgumentNullException.ThrowIfNull(retainer);
        if (ElapsedMilliseconds(now) > TimeoutMs)
            throw new InvalidOperationException("Retainer movement could not be reconciled exactly. It was not retried; inspect the inventories before resuming.");

        if (!MatchesDelta(beforeBags, bags, increase: !deposit) || !MatchesDelta(beforeRetainer, retainer, increase: deposit))
        {
            lastMatchAt = null;
            matchingObservations = 0;
            return false;
        }

        // Re-reading in the same update cannot prove the state survived another update.
        if (!lastMatchAt.HasValue || now > lastMatchAt.Value)
        {
            matchingObservations = Math.Min(2, matchingObservations + 1);
            lastMatchAt = now;
        }
        return matchingObservations >= 2 && ElapsedMilliseconds(now) >= MinimumIntervalMilliseconds;
    }

    public long ElapsedMilliseconds(long now) => Math.Max(0, now - startedAt);

    internal static bool SameInventory(Dictionary<ItemKey, ulong>? previous, Dictionary<ItemKey, ulong> current)
    {
        if (previous == null || previous.Count != current.Count) return false;
        foreach (var (item, count) in previous)
            if (!current.TryGetValue(item, out var observed) || count != observed) return false;
        return true;
    }

    public void Suspend(long elapsed)
    {
        if (elapsed < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
        startedAt = checked(startedAt + elapsed);
        // Observe fresh state after a cutscene rather than reusing a pre-scene match.
        lastMatchAt = null;
        matchingObservations = 0;
    }

    private bool MatchesDelta(Dictionary<ItemKey, ulong> before, Dictionary<ItemKey, ulong> after, bool increase)
    {
        // Most observations are still waiting for the target stack to change.
        // Check it first, then prove that no other stack changed or appeared.
        var oldValue = before.GetValueOrDefault(item);
        var newValue = after.GetValueOrDefault(item);
        if (increase
            ? newValue < oldValue || newValue - oldValue != quantity
            : oldValue < newValue || oldValue - newValue != quantity)
            return false;
        foreach (var (key, value) in before)
            if (key != item && after.GetValueOrDefault(key) != value) return false;
        foreach (var (key, value) in after)
            if (key != item && value != 0 && !before.ContainsKey(key)) return false;
        return true;
    }
}
