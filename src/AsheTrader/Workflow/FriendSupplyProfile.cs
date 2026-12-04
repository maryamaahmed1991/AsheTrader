using AsheTrader.Core.Jobs;
using AsheTrader.Workflow.Native;

namespace AsheTrader.Workflow;

/// <summary>A standalone stock selection. No saved job or recipient is needed to publish it.</summary>
public sealed class FriendSupplyProfile
{
    public string Name { get; set; } = "My supplies";
    public List<ulong> Providers { get; set; } = [];
    public List<FriendSupplyItem> Items { get; set; } = [];
    public TravelLocation Meeting { get; set; } = new();

    public ProviderRemovalImpact PreviewProviderRemoval(IEnumerable<ulong> ids)
    {
        var removed = ids.ToHashSet();
        var affected = Items.Where(i => (i.Providers ?? Providers).Any(removed.Contains)).ToArray();
        return new(affected, affected.Where(i => !(i.Providers ?? Providers).Any(id => !removed.Contains(id))).ToArray());
    }

    public void RemoveProviders(IEnumerable<ulong> ids)
    {
        var removed = ids.ToHashSet();
        Providers.RemoveAll(removed.Contains);
        // An empty override stays explicit: never silently widen it to every remaining provider.
        foreach (var item in Items) item.Providers?.RemoveAll(removed.Contains);
    }

    public void RestoreProviders(FriendSupplyProfile baseline)
    {
        Providers = baseline.Providers.ToList();
        foreach (var item in Items)
        {
            var original = baseline.Items.FirstOrDefault(i => i.ItemId == item.ItemId && i.HighQuality == item.HighQuality);
            if (original != null) item.Providers = original.Providers?.ToList();
            else item.Providers?.RemoveAll(id => !Providers.Contains(id));
        }
    }

    public bool MatchesPublished(SavedTransferJob? template)
    {
        if(template==null||Name.Trim()!=template.Definition.Name.Trim())return false;
        var definitions=template.ItemDefinitions.ToArray();
        if(Items.Count!=definitions.Length)return false;
        if(Items.Any(i=>i.Providers?.Any(id=>!Providers.Contains(id))==true))return false;
        foreach(var item in Items)
        {
            var definition=definitions.SingleOrDefault(d=>d.ItemId==item.ItemId&&d.HighQuality==item.HighQuality);
            if(definition==null||item.HoldQuantity!=definition.SourceHoldQuantity
                ||!(item.Providers??Providers).ToHashSet().SetEquals(definition.Sources))return false;
        }
        var location=template.Meeting;
        return Meeting.WorldId==location.WorldId&&Meeting.TerritoryId==location.TerritoryId&&Meeting.AetheryteId==location.AetheryteId
            &&Meeting.X==location.X&&Meeting.Y==location.Y&&Meeting.Z==location.Z;
    }

    public static FriendSupplyProfile FromLegacy(SavedTransferJob? template)
    {
        if (template == null) return new();
        var definitions = template.ItemDefinitions.ToArray();
        var providers = definitions.SelectMany(d => d.Sources).Distinct().ToList();
        return new()
        {
            Name = template.Definition.Name,
            Providers = providers,
            Meeting = CopyMeeting(template.Meeting),
            Items = definitions.Select(d => new FriendSupplyItem
            {
                ItemId = d.ItemId, HighQuality = d.HighQuality, HoldQuantity = d.SourceHoldQuantity,
                Providers = d.Sources.ToHashSet().SetEquals(providers) ? null : d.Sources.Distinct().ToList()
            }).ToList()
        };
    }

    public SavedTransferJob ToTemplate(IEnumerable<ulong> localCharacters)
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 80)
            throw new InvalidOperationException("Give the supply profile a name of up to 80 characters.");
        var local = localCharacters.ToHashSet();
        var providers = Providers.Distinct().ToArray();
        if (providers.Length == 0 || providers.Any(id => id == 0 || !local.Contains(id)))
            throw new InvalidOperationException("Select available provider characters on this PC. Refresh AutoRetainer if a selected character is missing.");
        if (Items.Count is < 1 or > 50 || Items.Any(i => i.ItemId <= 1)
            || Items.Select(i => (i.ItemId, i.HighQuality)).Distinct().Count() != Items.Count)
            throw new InvalidOperationException("Select 1–50 unique item and quality combinations.");
        if (Meeting.TerritoryId == 0 || Meeting.AetheryteId == 0)
            throw new InvalidOperationException("Record an outdoor meeting point with a main aetheryte.");
        var definitions = Items.Select(item =>
        {
            var selected = item.Providers?.Distinct().ToArray() ?? providers;
            if (selected.Length == 0 || selected.Any(id => !providers.Contains(id)))
                throw new InvalidOperationException("Each item's providers must include at least one of the selected characters.");
            return new TransferJobDefinition
            {
                Name = Name.Trim(), ItemId = item.ItemId, HighQuality = item.HighQuality,
                Sources = selected.ToList(), QuantityMode = JobQuantityMode.MoveAll, SourceHoldQuantity = item.HoldQuantity,
                Recipients = []
            };
        }).ToArray();
        return new() { Definition = definitions[0], AdditionalItems = definitions.Skip(1).ToList(), Meeting = CopyMeeting(Meeting) };
    }

    private static TravelLocation CopyMeeting(TravelLocation location) => new()
    {
        WorldId = location.WorldId, TerritoryId = location.TerritoryId, AetheryteId = location.AetheryteId,
        X = location.X, Y = location.Y, Z = location.Z
    };
}

public sealed record ProviderRemovalImpact(IReadOnlyList<FriendSupplyItem> Affected, IReadOnlyList<FriendSupplyItem> WithoutProviders);

public sealed class FriendSupplyItem
{
    public uint ItemId { get; set; }
    public bool HighQuality { get; set; }
    /// <summary>Personal stock kept across this item's selected providers, once per supplying client.</summary>
    public ulong HoldQuantity { get; set; }
    // Null uses every provider in the profile; an explicit list narrows this item only.
    public List<ulong>? Providers { get; set; }
}
