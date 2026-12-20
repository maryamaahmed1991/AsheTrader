using AsheTrader.Core.Search;

namespace AsheTrader.Core.Ledger;

public readonly record struct LedgerKey(uint ItemId, bool HighQuality);
public sealed record LedgerAmount(uint ItemId, bool HighQuality, long Quantity)
{
    public LedgerKey Key => new(ItemId, HighQuality);
}
public sealed record LedgerBucket(string Id, ulong CharacterId, string Character, string Coverage, LedgerAmount[] Items);
public sealed record LedgerChange(uint ItemId, bool HighQuality, long Delta, bool Baseline)
{
    public LedgerKey Key => new(ItemId, HighQuality);
}
/// <summary>Immutable, sequenced observation. At is cache retrieval time, not game-event time.</summary>
public sealed record LedgerTransfer(Guid Id, uint ItemId, bool HighQuality, ulong Sender, ulong Receiver, long Quantity, DateTimeOffset At);
public sealed record LedgerBatch(Guid Source, string Name, long Sequence, DateTimeOffset At,
    DateTimeOffset? PreviousAt, LedgerBucket[] Buckets, LedgerChange[] Changes)
{
    public LedgerTransfer[] Transfers { get; init; } = [];
}
public sealed record LedgerItemInfo(string Name, uint Icon, uint VendorPrice, string TreasureGroup);
public sealed record LedgerPriceItem(uint ItemId, string Name);
public sealed record LedgerRow(LedgerKey Key, long Opening, long AddedBaseline, long Gained, long Lost, long Closing)
{
    public long Net => Gained - Lost;
    public long MatchedInternal { get; init; }
}
public sealed record LedgerPeriod(DateTimeOffset Start, DateTimeOffset End)
{
    public static LedgerPeriod Create(DateOnly date, bool monthly, TimeZoneInfo zone)
    {
        var first = monthly ? new DateOnly(date.Year, date.Month, 1) : date;
        var last = monthly ? first.AddMonths(1) : first.AddDays(1);
        static DateTimeOffset Boundary(DateOnly day, TimeZoneInfo zone)
        {
            var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
        }
        return new(Boundary(first, zone), Boundary(last, zone));
    }
}
public sealed class LedgerPreferences
{
    public bool Enabled { get; set; } = true;
    public bool Monthly { get; set; }
    public int Tab { get; set; }
    public Guid? SelectedSource { get; set; }
    public Guid? SelectedList { get; set; }
    public string Query { get; set; } = "";
    public List<SavedItemSearch> Lists { get; set; } = [];
    // A view-only estimate, scoped to each saved list. NQ and HQ share the item ID's unit value.
    public Dictionary<Guid, Dictionary<uint, long>> ListPrices { get; set; } = [];
    public void Normalize()
    {
        var searches = new ItemSearchPreferences { LastQuery = Query, Saved = Lists };
        searches.Normalize(); Query = searches.LastQuery; Lists = searches.Saved;
        var listIds = Lists.Select(l => l.Id).ToHashSet();
        ListPrices = (ListPrices ?? []).Where(p => listIds.Contains(p.Key) && p.Value != null)
            .ToDictionary(p => p.Key, p => p.Value.Where(i => i.Key > 1 && i.Value >= 0).ToDictionary(i => i.Key, i => i.Value));
        Tab = Math.Clamp(Tab, 0, 2);
        if (!Lists.Any(l => l.Id == SelectedList)) SelectedList = null;
    }
}
