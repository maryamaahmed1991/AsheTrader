namespace AsheTrader.Core;

public static class TradePlanner
{
    public const int MaxItemSlots = 5;

    /// <summary>Check one agreed offer against the receiver's current shared bag space.</summary>
    public static bool CanFitIncoming(IReadOnlyList<TradeLine> lines, IReadOnlyList<InventoryStack> bags,
        uint freeSlots, Func<uint, uint> stackSizeFor)
    {
        if (lines.Count is 0 or > MaxItemSlots) return false;
        ulong slots = 0;
        foreach (var (key, quantity) in ValidateLines(lines))
        {
            var stackSize = stackSizeFor(key.ItemId);
            if (stackSize == 0) return false;
            var remaining = quantity;
            foreach (var stack in bags)
            {
                if (stack.Key != key || !stack.Tradable || stack.StackSize != stackSize || stack.Quantity >= stackSize) continue;
                remaining -= Math.Min(remaining, stackSize - stack.Quantity);
                if (remaining == 0) break;
            }
            slots += ((ulong)remaining + stackSize - 1) / stackSize;
            if (slots > freeSlots) return false;
        }
        return true;
    }

    /// <summary>
    /// Plans from a fresh inventory snapshot without changing the trade list or inventory.
    /// Shortages describe the entire remaining list, independently of the five-slot batch limit.
    /// The caller decides whether to stop or explicitly permit a partial run when shortages exist.
    /// </summary>
    public static TradeBatch Plan(IEnumerable<TradeLine> remaining, IEnumerable<InventoryStack> inventory) =>
        Plan(remaining, inventory, mixed: false);

    /// <summary>
    /// Preview a visit in rounds across item/quality keys. Each key uses the same
    /// prefix of physical stacks as an ordinary send, so replaying the agreed
    /// per-key totals needs no extra slot and splits only at a request boundary.
    /// </summary>
    public static TradeBatch PlanMixed(IEnumerable<TradeLine> remaining, IEnumerable<InventoryStack> inventory) =>
        Plan(remaining, inventory, mixed: true);

    private static TradeBatch Plan(IEnumerable<TradeLine> remaining, IEnumerable<InventoryStack> inventory, bool mixed)
    {
        var requests = ValidateLines(remaining);
        ArgumentNullException.ThrowIfNull(inventory);
        var stacks = inventory.ToArray();
        if (stacks.Any(stack => stack is null))
            throw new ArgumentException("Inventory must not contain null entries.", nameof(inventory));
        if (stacks.GroupBy(stack => (stack.Container, stack.Slot)).Any(group => group.Count() > 1))
            throw new ArgumentException("Inventory contains the same physical slot more than once.", nameof(inventory));

        var usable = stacks.Where(stack => stack.Tradable && stack.ItemId != 0 && stack.Quantity > 0).ToArray();
        if (usable.Any(stack => stack.Slot < 0 || stack.Container < 0 || stack.StackSize == 0 || stack.Quantity > stack.StackSize))
            throw new ArgumentException("Inventory contains an invalid slot, quantity, or stack size.", nameof(inventory));

        var entries = new List<TradeAllocation>(MaxItemSlots);
        var laterRounds = mixed && requests.Count > 1 ? new List<TradeAllocation>?[MaxItemSlots - 1] : null;
        var shortages = new List<TradeShortage>();
        foreach (var (key, requested) in requests)
        {
            var matches = usable.Where(stack => stack.Key == key).ToArray();
            var available = matches.Aggregate(0UL, (total, stack) => total + stack.Quantity);
            if (available < requested)
                shortages.Add(new TradeShortage(key, requested, available));

            var unallocated = requested;
            var round = 0;
            foreach (var stack in matches)
            {
                if (unallocated == 0 || entries.Count == MaxItemSlots || round == MaxItemSlots)
                    break;

                var quantity = Math.Min(stack.Quantity, unallocated);
                var target = laterRounds == null || round == 0 ? entries : laterRounds[round - 1] ??= [];
                target.Add(new TradeAllocation(stack.Container, stack.Slot, stack.ItemId, stack.HighQuality, quantity));
                round++;
                unallocated -= quantity;
            }
        }

        if (laterRounds != null && entries.Count < MaxItemSlots)
        {
            foreach (var round in laterRounds)
            {
                if (round == null || entries.Count == MaxItemSlots) break;
                foreach (var extra in round)
                {
                    entries.Add(extra);
                    if (entries.Count == MaxItemSlots) break;
                }
            }
            return new TradeBatch(entries.GroupBy(entry => entry.Key).SelectMany(group => group), shortages);
        }
        return new TradeBatch(entries, shortages);
    }

    internal static Dictionary<ItemKey, uint> ValidateLines(IEnumerable<TradeLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var result = new Dictionary<ItemKey, uint>();
        foreach (var line in lines)
        {
            if (line is null || line.ItemId == 0 || line.Quantity == 0)
                throw new ArgumentException("Each trade line must have a nonzero item ID and positive quantity.", nameof(lines));

            var key = new ItemKey(line.ItemId, line.HighQuality);
            if (!result.TryAdd(key, line.Quantity))
                throw new ArgumentException($"Item {key} occurs more than once. Combine duplicate lines first.", nameof(lines));
        }
        return result;
    }

    public static IReadOnlyDictionary<ItemKey, ulong> Count(IEnumerable<InventoryStack> inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var result = new Dictionary<ItemKey, ulong>();
        foreach (var stack in inventory)
        {
            if (stack.ItemId == 0 || stack.Quantity == 0)
                continue;
            result[stack.Key] = checked(result.GetValueOrDefault(stack.Key) + stack.Quantity);
        }
        return result;
    }
}
