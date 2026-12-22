using AsheTrader.Core;
using AsheTrader.Core.Store;
using AsheTrader.Integrations;

namespace AsheTrader.Store;

/// <summary>One IPC per frame. Reads only explicitly selected characters and their retainers.</summary>
internal sealed class StoreCacheReader
{
    private readonly Queue<CharacterProfile> characters;
    private readonly Queue<(ulong Id, bool Retainer, string Label, ulong Provider)> owners = new();
    private readonly Dictionary<ulong, ulong> ownerProviders = [];
    private readonly IReadOnlyDictionary<uint,string> items;
    private readonly string? salt;
    private readonly SupplyStockScan? supply;
    private bool ready;
    public List<StoreOwnerStock> Results { get; } = [];
    public List<string> Warnings { get; } = [];
    public bool Complete { get; private set; }
    public string Progress { get; private set; } = "Reading selected inventories…";

    private StoreCacheReader(IEnumerable<CharacterProfile> selected, IReadOnlyDictionary<uint,string> items)
    {
        if (items.Count == 0) throw new ArgumentException("Select at least one item to publish.", nameof(items));
        characters = new(selected); this.items = items;
    }

    public StoreCacheReader(IEnumerable<CharacterProfile> selected, IReadOnlyDictionary<uint,string> items, string salt)
        : this(selected, items) => this.salt = salt;

    public StoreCacheReader(IEnumerable<CharacterProfile> roster, IReadOnlyDictionary<uint,string> items, SupplyStockScan supply)
        : this(roster.Where(c => supply.ProviderIds.Contains(c.ContentId)).DistinctBy(c => c.ContentId), items)
    {
        if (characters.Count != supply.ProviderIds.Count)
            throw new InvalidOperationException("A published provider is missing from this PC. Review the provider selection.");
        this.supply = supply;
    }

    public StoreStockItem[] PublishedSupply() =>
        Complete && Warnings.Count == 0 && supply != null ? supply.Publishable(items)
            : throw new InvalidOperationException("Complete the stock refresh before publishing.");

    public void Step()
    {
        if(Complete) return;
        if(!Plugin.Framework.IsInFrameworkUpdateThread) throw new InvalidOperationException("Inventory cache must be read on the framework thread.");
        try
        {
            if(!ready)
            {
                if(!Plugin.PluginInterface.GetIpcSubscriber<bool>("AllaganTools.IsInitialized").InvokeFunc()) throw new InvalidOperationException();
                ready=true; return;
            }
            if(characters.TryDequeue(out var character))
            {
                Progress=$"Reading retainer roster for {character.Name}…";
                var data=Plugin.PluginInterface.GetIpcSubscriber<ulong,CharacterData?>("AutoRetainer.GetOfflineCharacterData").InvokeFunc(character.ContentId);
                if(data?.CID!=character.ContentId || data.RetainerData==null) {Warnings.Add($"{character.Name}: retainer roster unavailable.");return;}
                Add(character.ContentId,false,character.Name,character.ContentId);
                foreach(var retainer in data.RetainerData) Add(retainer.RetainerID,true,retainer.Name ?? "Retainer",character.ContentId);
                return;
            }
            if(!owners.TryDequeue(out var owner)) {Complete=true;return;}
            Progress=$"Reading cached inventory: {owner.Label}…";
            try
            {
                var records=Plugin.PluginInterface.GetIpcSubscriber<ulong,HashSet<ulong[]>>("AllaganTools.GetCharacterItems").InvokeFunc(owner.Id) ?? throw new InvalidDataException();
                // Require complete personal bag pages. Missing cache must not erase published stock.
                var slots=AllaganInventoryCache.ReadSlots(owner.Id,records,owner.Retainer);
                if (supply != null)
                {
                    foreach (var slot in slots)
                        if (slot.Quantity > 0 && slot.Ordinary)
                            supply.Observe(owner.Provider, new(slot.ItemId, slot.HighQuality), slot.Quantity);
                    return;
                }
                var entries=slots.Where(x=>x.ItemId!=0 && items.ContainsKey(x.ItemId) && x.Quantity>0 && x.Ordinary)
                    .GroupBy(x=>(x.ItemId,x.HighQuality))
                    .Select(g=>new StoreStockItem(g.Key.ItemId,items[g.Key.ItemId],g.Key.HighQuality,g.Aggregate(0UL,(sum,x)=>checked(sum+x.Quantity))))
                    .ToArray();
                Results.Add(new(StorePrivacy.OwnerKey(salt!,owner.Id),entries));
            }
            catch { Warnings.Add($"{owner.Label}: complete cached inventory unavailable. Visit this inventory in-game, then refresh."); }
        }
        catch { Warnings.Add("Allagan Tools or AutoRetainer is unavailable. Previous published stock is retained."); Complete=true; }
    }
    private void Add(ulong id, bool retainer, string label, ulong provider)
    {
        if (id == 0) return;
        if (ownerProviders.TryAdd(id, provider)) owners.Enqueue((id, retainer, label, provider));
        else if (ownerProviders[id] != provider) Warnings.Add($"{label}: conflicting retainer ownership. Refresh your roster.");
    }
    private sealed class CharacterData {public ulong CID {get;set;} public List<RetainerData>? RetainerData {get;set;}}
    private sealed class RetainerData {public ulong RetainerID {get;set;} public string? Name {get;set;}}
}
