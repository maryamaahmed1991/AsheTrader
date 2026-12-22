namespace AsheTrader.Integrations;

public sealed record CachedInventorySlot(ulong OwnerId, uint Container, uint Slot, uint ItemId, uint Quantity, bool HighQuality)
{
    internal bool Ordinary { get; init; } = true;
    internal bool Mergeable { get; init; } = true;
}
public sealed record AllaganInventorySnapshot(ulong OwnerId, DateTimeOffset RetrievedAt, IReadOnlyList<CachedInventorySlot> Items)
{
    // The IPC supplies retrieval time, not a trustworthy last-observed timestamp.
    public bool Verified => false;
}

public sealed record AllaganRetainerInventorySnapshot(ulong RetainerId, string Name, uint Quantity, uint AdditionalCapacity);
public sealed record AllaganCharacterInventorySnapshot(
    ulong CharacterId, uint BagQuantity, uint BagCapacity, uint StackSize, DateTimeOffset RetrievedAt,
    IReadOnlyList<AllaganRetainerInventorySnapshot> Retainers);

internal sealed record CachedContainerInventory(uint Quantity, uint Capacity, IReadOnlyList<CachedInventorySlot> Items);

internal sealed record PlanningFamily(DateTimeOffset RetrievedAt, CachedInventorySlot[] Bags,
    (ulong Id, string Name, CachedInventorySlot[] Slots)[] Retainers);

/// <summary>One short-lived, detached inventory per character during a multi-item planning pass.</summary>
internal sealed class InventoryPlanningPass
{
    private Guid? pass;
    private long started;
    private readonly Dictionary<ulong, PlanningFamily> families = [];

    public void Clear() { pass = null; families.Clear(); }
    public PlanningFamily Read(Guid? id, ulong character, long now, Func<ulong, PlanningFamily> load)
    {
        if (id == null || id == Guid.Empty) { Clear(); return load(character); }
        if (id != pass || now - started is < 0 or >= 30_000)
        {
            Clear(); pass = id; started = now;
        }
        if (families.TryGetValue(character, out var cached)) return cached;
        var observed = load(character); // A failed or incomplete read is never cached as zero.
        if (families.Count < 128) families.Add(character, observed);
        return observed;
    }
}

/// <summary>
/// Uses complete owner-scoped Allagan IPC groups as cached planning estimates, including
/// returned empty placeholders. Missing pages are rejected; cache contents are not live verification.
/// </summary>
internal static class AllaganInventoryCache
{
    // CriticalCommonLib InventoryItem.ToNumeric: sorted container/slot are 20/22 and owner is 23.
    // AT represents retainer inventory as five sorted pages of 35 (175 total), even though
    // the game's native container API exposes seven pages of 25.
    public static CachedContainerInventory Read(ulong ownerId, IEnumerable<ulong[]> records, bool retainer,
        uint itemId, bool highQuality, uint stackSize)
    {
        if (ownerId == 0 || itemId == 0 || stackSize == 0) throw new ArgumentException("Inventory identity and stack size are required.");
        return Measure(ReadSlots(ownerId, records, retainer), itemId, highQuality, stackSize);
    }

    internal static CachedInventorySlot[] ReadSlots(ulong ownerId, IEnumerable<ulong[]> records, bool retainer)
    {
        if (ownerId == 0) throw new ArgumentException("Inventory owner is required.");
        ArgumentNullException.ThrowIfNull(records);
        var firstContainer = retainer ? 10000U : 0U;
        var pages = retainer ? 5U : 4U;
        var slots = new CachedInventorySlot[pages * 35];
        var count = 0;
        foreach (var record in records)
        {
            if (record == null || record.Length < 25) throw new InvalidDataException("Allagan Tools returned an incompatible inventory record.");
            if (record[20] < firstContainer || record[20] >= firstContainer + pages) continue;
            if (record[22] >= 35 || record[2] > uint.MaxValue || record[3] > uint.MaxValue)
                throw new InvalidDataException("Allagan Tools returned an invalid cached bag slot.");
            var empty = record[2] == 0 && record[3] == 0;
            // GetCharacterItems is scoped to ownerId. FillSlots creates owner=0 empty placeholders
            // on cache load, and an unchanged live refresh can retain those placeholder records.
            // Trust these returned empty slots as cache estimates, never as proof of live observation.
            if (record[23] != ownerId && !(record[23] == 0 && empty))
                throw new InvalidDataException("Allagan Tools returned inventory belonging to a different owner.");
            if ((record[2] == 0) != (record[3] == 0)) throw new InvalidDataException("Allagan Tools returned an inconsistent cached item quantity.");
            var container = (uint)record[20]; var slot = (uint)record[22];
            var offset = (container - firstContainer) * 35 + slot;
            if (slots[offset] != null) throw new InvalidDataException("Allagan Tools returned duplicate cached inventory slots.");
            slots[offset] = new(ownerId, container, slot, (uint)record[2], (uint)record[3], record[6] == 1)
            {
                Ordinary = record[6] <= 1, Mergeable = record[4] == 0 && record[19] == 0,
            };
            count++;
        }
        // Allagan does not expose category-observation history through this IPC. A complete
        // returned group is its planning baseline, even when all entries are empty placeholders.
        // Do not manufacture slots for an absent owner, page or incomplete response.
        if (count != slots.Length)
            throw new InvalidDataException(retainer
                ? "Allagan Tools has no complete cached inventory for this retainer."
                : "Allagan Tools has no complete cached carried inventory for this character.");
        return slots;
    }

    internal static CachedContainerInventory Measure(CachedInventorySlot[] slots, uint itemId, bool highQuality, uint stackSize)
    {
        if (itemId == 0 || stackSize == 0) throw new ArgumentException("Inventory identity and stack size are required.");
        ulong quantity = 0, capacity = 0;
        foreach (var slot in slots)
        {
            if (slot.ItemId == 0) { capacity += stackSize; continue; }
            if (!slot.Ordinary || slot.ItemId != itemId || slot.HighQuality != highQuality) continue;
            if (slot.Quantity > stackSize) throw new InvalidDataException("The cached item exceeds its stack size.");
            quantity += slot.Quantity;
            if (slot.Mergeable) capacity += stackSize - slot.Quantity;
        }
        return new(checked((uint)quantity), (uint)Math.Min(uint.MaxValue, capacity), slots);
    }
}
