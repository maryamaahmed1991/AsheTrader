using AsheTrader.Core.Jobs;

namespace AsheTrader.Core.Store;

/// <summary>Each provider and its retainers can be read once, even if items have different provider overrides.</summary>
public sealed class SupplyStockScan
{
    private sealed class Line(ItemKey key, ulong hold)
    {
        public ItemKey Key { get; } = key;
        public ulong Hold { get; } = hold;
        public ulong Quantity;
    }

    private readonly Dictionary<ulong, Dictionary<ItemKey, Line>> providers = [];
    private readonly List<Line> lines = [];
    public IReadOnlyCollection<ulong> ProviderIds => providers.Keys;

    public SupplyStockScan(IEnumerable<TransferJobDefinition> definitions)
    {
        var keys = new HashSet<ItemKey>();
        foreach (var definition in definitions)
        {
            var key = new ItemKey(definition.ItemId, definition.HighQuality);
            if (key.ItemId <= 1 || !keys.Add(key) || definition.Sources.Count == 0 || definition.Sources.Contains(0))
                throw new InvalidOperationException("Review the items and providers in your supply profile.");
            var line = new Line(key, definition.SourceHoldQuantity);
            lines.Add(line);
            foreach (var id in definition.Sources)
            {
                if (!providers.TryGetValue(id, out var allowed)) providers[id] = allowed = [];
                allowed[key] = line;
            }
        }
        if (lines.Count is < 1 or > 50) throw new InvalidOperationException("Choose 1–50 supply items.");
    }

    // Use the character ID even for retainer inventory. A different provider may sell
    // this same item, but that must never make the current provider's copies available.
    public void Observe(ulong provider, ItemKey key, uint quantity)
    {
        if (providers.TryGetValue(provider, out var allowed) && allowed.TryGetValue(key, out var line))
            line.Quantity = checked(line.Quantity + quantity);
    }

    public StoreStockItem[] Publishable(IReadOnlyDictionary<uint, string> names)
    {
        var items = new List<StoreStockItem>(lines.Count);
        foreach (var line in lines)
        {
            // Apply the hold once across all eligible owners. Hosted reservations are separate.
            var surplus = SupplyStockPolicy.PublishableQuantity(line.Quantity, line.Hold);
            if (surplus > 0) items.Add(new(line.Key.ItemId, names[line.Key.ItemId], line.Key.HighQuality, surplus));
        }
        return items.ToArray();
    }
}
