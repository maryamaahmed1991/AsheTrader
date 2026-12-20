using AsheTrader.Core;
using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Newtonsoft.Json;
using Item= Lumina.Excel.Sheets.Item;

namespace AsheTrader.Store;

internal sealed class FriendSettings
{
    public FriendSupplyProfile? Supply {get;set;}
    public SavedTransferJob? Template {get;set;}
    public bool Enabled {get;set;}
    public FriendOrder? Active {get;set;}
    public string AccessUrl {get;set;}="";
    public bool Supplying {get;set;}
    public bool EnableAutoRetainerAfterRequest {get;set;}
    public FriendRecoveryState Recovery {get;set;} = new();
    public FriendDeliveryCloudState? Cloud {get;set;}
    public FriendRequestDraft? Draft {get;set;}
    public SavedTransferJob? PendingTemplate {get;set;}
    public StoreStockItem[] PendingItems {get;set;}=[];
    public long PendingRevision {get;set;}
    public DateTimeOffset? PublishedAt {get;set;}
    public bool AutoRefreshStock {get;set;} = true;
    public int StockRefreshMinutes {get;set;} = 5;
}
internal sealed record FriendRequestDraft(Guid Id,string Source,Guid Peer,FriendRecipient Recipient,StoreStockItem[] Items,long PriceRevision=0);

internal sealed partial class FriendTransferService : IDisposable
{
    private readonly Plugin plugin;
    private readonly FriendTransferApi api=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly SettingsFileStore file;
    private FriendSettings settings=new();
    private bool healthy=true,armed;
    private int stopGeneration;
    private Task<Action>? pending;
    private bool pendingDeliveryOperation;
    private int serviceFailures;
    private long nextPoll;
    private Task? statusPublication;
    private long nextStatusPublication;
    public DateTimeOffset? OffersUpdatedAt { get; private set; }
    public string OffersError { get; private set; } = "";
    private long nextStockRefresh = Environment.TickCount64 + 300_000;
    private bool automaticPublication;
    private bool manualCountRefresh;
    private Task<Action>? supplyOverviewRead;
    private StoreAccess? supplyOverviewAccess;
    private SupplyStockSnapshot? supplyOverview;
    public SupplyStockSnapshot? SupplyOverview => supplyOverviewAccess == plugin.Store.Publisher ? supplyOverview : null;
    public bool ReadingSupplyOverview => supplyOverviewRead != null;
    public string SupplyOverviewError { get; private set; } = "";
    private StoreAccess? publishingAccess;
    private StoreAccess? browsing;
    private StoreCacheReader? cache;
    private SavedTransferJob? publishing;
    private int publishIndex;
    private long publishRevision;
    private readonly List<StoreStockItem> publishItems=[];
    public FriendOffer[] Offers {get;private set;}=[];
    public FriendOrder[] IncomingOrders {get;private set;}=[];
    public FriendOrder[] RequestedOrders {get;private set;}=[];
    public string RequestedOrdersUrl {get;private set;}="";
    public FriendGrant[] Grants {get;private set;}=[];
    public StoreAccess? GrantsOwner {get;private set;}
    public long GrantSaveResultVersion {get;private set;}
    public bool GrantSaveSucceeded {get;private set;}
    public string Status {get;private set;}="Publish a delivery profile and grant a friend request access to get started.";
    public string Error {get;private set;}="";
    public bool Busy=>pending!=null||publishing!=null;
    public bool Enabled=>settings.Enabled;
    public FriendOrder? Active=>settings.Active;
    public bool Supplying=>settings.Supplying;
    public bool EnableAutoRetainerAfterRequest=>settings.EnableAutoRetainerAfterRequest;
    public bool AcceptingCommands=>armed&&settings.Active is {State:"active"} active&&CloudReady(active);
    public bool AutomaticRecoveryEnabled=>healthy&&armed&&settings.Recovery.CanRun&&settings.Active is {} active&&CloudReady(active);
    public bool FinalizingDelivery => settings.Active is { State: "active" } active
        && (CloudClosing(active) || settings.Supplying && plugin.Workflow.IsEndedFriendDelivery(active));
    public bool AutomaticFinalizationEnabled => healthy && FinalizingDelivery && settings.Recovery.CanFinalize;
    public string DeliveryWaitReason { get; private set; } = "";
    public bool PausedByUser=>!FinalizingDelivery && settings.Recovery.UserPaused;
    public string RecoveryAttention=>FinalizingDelivery ? settings.Recovery.FinalizationAttentionReason : settings.Recovery.AttentionReason;
    public string ProfileName=>settings.Template?.Definition.Name??"No delivery profile";
    public bool HasPublishedSupply=>settings.Template!=null;
    public bool SupplyHasChanges=>!Supply.MatchesPublished(settings.Template);
    public DateTimeOffset? PublishedAt=>settings.PublishedAt;
    public bool AutoRefreshStock=>settings.AutoRefreshStock;
    public int StockRefreshMinutes=>Math.Clamp(settings.StockRefreshMinutes,5,10);
    public string StockRefreshStatus {get;private set;}="";
    public FriendSupplyProfile Supply => settings.Supply ??= FriendSupplyProfile.FromLegacy(settings.Template);
    public FriendSupplyProfile? PublishedSupply => settings.Template == null ? null : FriendSupplyProfile.FromLegacy(settings.Template);
    public void RefreshSupplyOverview()
    {
        if (supplyOverviewRead != null || plugin.Store.Publisher is not { } publisher) return;
        if (supplyOverviewAccess != publisher) { supplyOverview = null; SupplyOverviewError = ""; }
        supplyOverviewAccess = publisher;
        supplyOverviewRead = Read();
        async Task<Action> Read()
        {
            try
            {
                var offer = await api.Offer(publisher, lifetime.Token);
                var snapshot = SupplyStockSnapshot.Create(offer, DateTimeOffset.UtcNow);
                return () => { if (publisher == plugin.Store.Publisher) { supplyOverview = snapshot; SupplyOverviewError = ""; } };
            }
            catch (Exception)
            {
                return () => { if (publisher == plugin.Store.Publisher) SupplyOverviewError = "Could not load published counts. Previous counts are retained; availability may have changed."; };
            }
        }
    }
    public void RefreshStockCounts()
    {
        if (Busy || Active != null || !plugin.Workflow.CanStartFriendDelivery)
            throw new InvalidOperationException("Wait for the current job before refreshing inventory counts.");
        if (settings.PendingTemplate != null)
            throw new InvalidOperationException("Resolve the pending publication before refreshing counts.");
        RefreshPublishedStock(true);
    }
    public bool NeedsReconnect=>(settings.Active!=null||settings.Draft!=null)&&(FinalizingDelivery ? !settings.Recovery.CanFinalize : !armed);
    public bool HasPendingRequest=>settings.Draft!=null;
    public StoreAccess? SelectedAccess=>browsing;
    public FriendTransferService(Plugin plugin)
    {
        this.plugin=plugin;file=new(Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName,"friend-transfers.json"));
        try {settings=JsonConvert.DeserializeObject<FriendSettings>(file.Load()??"null")??new();}
        catch {healthy=false;Error="Friend delivery settings could not be read; the file was preserved.";}
        settings.Recovery ??= new();
        ScheduleStockRefresh();
        armed=healthy&&settings.Recovery.CanRun&&(settings.Active!=null||settings.Draft!=null);
        if(settings.Active!=null||settings.Draft!=null)Status=armed?"Restoring the saved request; waiting for both PCs before automatic reconciliation.":"Saved request remains paused. Continue it when ready.";
        if(armed&&settings.Supplying&&settings.Active is {State:"active"} saved&&!settings.Recovery.CanRestoreClaim(saved.Id,plugin.Workflow.Run?.FriendRequestId))
            HoldRecovery("The saved active request has no matching transfer journal. Preserve diagnostics; it cannot be restarted as a new delivery.");
    }
    private void Save()
    {if(!healthy||!file.TrySave(JsonConvert.SerializeObject(settings),out _)){healthy=false;settings.Enabled=false;throw new IOException("Could not save friend request progress.");}}
    private void Start(Func<Task<Action>> operation,bool delivery=false)
    {if(pending!=null)throw new InvalidOperationException("Wait for the current friend request operation.");Error="";pendingDeliveryOperation=delivery;pending=operation();}
    private StoreAccess Access()=>settings.Supplying?plugin.Store.Publisher is {} p&&p.Url==settings.AccessUrl?p:throw new InvalidOperationException("Reconnect this delivery's publisher credential.")
        :plugin.Store.Readers.SingleOrDefault(r=>r.Url==settings.AccessUrl)??throw new InvalidOperationException("Reconnect this delivery's reader invitation.");
    public void Refresh(StoreAccess? access=null)
    {
        if(Busy)return;
        var previous=browsing;
        browsing=access??browsing??plugin.Store.Readers.FirstOrDefault();var selected=browsing;
        if(previous!=selected){Offers=[];RequestedOrders=[];RequestedOrdersUrl="";OffersUpdatedAt=null;OffersError="";}
        Start(async()=>
        {
            try {
            var offers=selected==null?Array.Empty<FriendOffer>():await api.Offers(selected,lifetime.Token);
            var orders=selected!=null?await api.Orders(selected,lifetime.Token):plugin.Store.Publisher is {} p?await api.Orders(p,lifetime.Token):[];
            var owner=plugin.Store.Owner;
            var grants=owner!=null?await api.Grants(owner,lifetime.Token):[];
            return ()=>{Offers=offers;OffersUpdatedAt=DateTimeOffset.UtcNow;OffersError="";if(selected?.Role=="reader"){RequestedOrders=orders;RequestedOrdersUrl=selected.Url;}else if(selected==null||selected.Role=="publisher") IncomingOrders=orders;Grants=grants;GrantsOwner=owner;Status="Shop refreshed. Quantities exclude existing reservations.";};
            } catch { return ()=> OffersError="Could not refresh this store. Showing the last loaded stock; retry before placing a request."; }
        });
    }
    public void RefreshIncoming()
    {
        var publisher=plugin.Store.Publisher??throw new InvalidOperationException("This PC has no publisher access.");
        Start(async()=>{var orders=await api.Orders(publisher,lifetime.Token);return ()=>IncomingOrders=orders;});
    }
    public void RefreshGrants()
    {
        if(Busy||plugin.Store.Owner is not {} owner)return;
        Start(async()=>{var grants=await api.Grants(owner,lifetime.Token);return ()=>{Grants=grants;GrantsOwner=owner;};});
    }
    public void SetGrant(string reader,string source,bool enabled,FriendAllowedItem[]? items=null,bool canRequest=true)
    {
        if(Busy){Error="Another request is in progress. Your selections are kept; try Save access again.";GrantSaveSucceeded=false;GrantSaveResultVersion++;return;}
        var owner=plugin.Store.Owner??throw new InvalidOperationException("Owner access is required.");
        Start(async()=>
        {
            try
            {
                await api.Grant(owner,reader,source,enabled,lifetime.Token,items,canRequest);
                return ()=>
                {
                    // Reflect the acknowledged change immediately; a failed follow-up refresh must not lose it.
                    if(plugin.Store.Owner==owner)
                    {
                        Grants=Grants.Where(g=>g.ReaderId!=reader||g.SourceId!=source)
                            .Concat(enabled?[new FriendGrant(reader,source,items,canRequest)]:Array.Empty<FriendGrant>()).ToArray();
                        GrantsOwner=owner;
                    }
                    Status="Friend item access saved.";GrantSaveSucceeded=true;GrantSaveResultVersion++;RefreshGrants();
                };
            }
            catch(Exception ex)
            {
                return ()=>{Error=ex is InvalidOperationException?ex.Message:"Could not save access. Your selections are kept; retry when connected.";GrantSaveSucceeded=false;GrantSaveResultVersion++;};
            }
        });
    }
    public void SetEnabled(bool enabled)
    {
        if(!enabled&&settings.Active!=null) { plugin.Workflow.Pause("Paused by user."); Pause(); return; }
        if(enabled&&settings.PendingTemplate!=null)
        {
            var access=plugin.Store.Publisher??throw new InvalidOperationException("Publisher unavailable.");
            var generation=stopGeneration;
            Start(async()=>{var offer=await api.Offer(access,lifetime.Token);return ()=>
            {
                var items=System.Text.Json.JsonSerializer.Deserialize<StoreStockItem[]>(offer!.Items,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
                if(offer.PeerId!=plugin.Config.Workflow.PeerId||offer.Revision!=settings.PendingRevision+1||!settings.PendingItems.SequenceEqual(items??[]))
                    throw new InvalidOperationException("Republish the delivery profile before enabling it.");
                settings.Template=settings.PendingTemplate;settings.PendingTemplate=null;settings.PendingItems=[];settings.Enabled=generation==stopGeneration;Save();nextPoll=0;
            };});return;
        }
        if(enabled&&settings.Template==null)throw new InvalidOperationException("Publish a delivery profile first.");settings.Enabled=enabled;Save();nextPoll=0;nextStatusPublication=0;Status=enabled?"This PC will accept permitted requests when idle.":"Automatic friend deliveries paused. Queued stock remains reserved.";
    }
    public void SaveSupplyDraft()
    {
        Save();
        Status="Supply selection saved locally. Publish it when ready to update requestable stock.";
    }
    public void SetStockRefresh(bool enabled,int minutes)
    {
        settings.AutoRefreshStock=enabled;settings.StockRefreshMinutes=Math.Clamp(minutes,5,10);
        Save();ScheduleStockRefresh();StockRefreshStatus="";
    }
    private void ScheduleStockRefresh()=>nextStockRefresh=Environment.TickCount64+StockRefreshMinutes*60_000L;
    private void RefreshPublishedStock(bool manual = false)
    {
        // Refresh the confirmed selection only; never silently publish an edited draft.
        ScheduleStockRefresh();
        if(settings.Template==null||settings.PendingTemplate!=null||plugin.Store.Publisher is not {} publisher)return;
        automaticPublication=true;
        manualCountRefresh=manual;
        var template=settings.Template;
        Start(async()=>
        {
            var orders=await api.Orders(publisher,lifetime.Token);
            if(orders.Any(o=>o.State is "queued" or "active"))return ()=>
            {
                automaticPublication=false;nextStockRefresh=Environment.TickCount64+60_000;
                StockRefreshStatus="Waiting for outstanding requests before refreshing stock.";
            };
            var offer=await api.Offer(publisher,lifetime.Token);
            return ()=>
            {
                if((!settings.AutoRefreshStock&&!manualCountRefresh)||plugin.Store.Publisher!=publisher||offer is not {Enabled:1}||offer.PeerId!=plugin.Config.Workflow.PeerId)
                {automaticPublication=false;return;}
                var local=plugin.Config.Characters.Select(c=>c.ContentId).ToHashSet();
                if(template.ItemDefinitions.Any(d=>d.Sources.Count==0||d.Sources.Any(id=>!local.Contains(id))))
                    throw new InvalidOperationException("A published provider is missing from this PC. Review and publish the provider selection.");
                publishing=JsonConvert.DeserializeObject<SavedTransferJob>(JsonConvert.SerializeObject(template))!;
                publishingAccess=publisher;publishRevision=offer.Revision;publishIndex=0;publishItems.Clear();BeginCache();
                StockRefreshStatus="Refreshing published stock from Allagan Tools…";
            };
        });
    }
    public void CaptureSupplyMeeting()
    {
        if(Busy||settings.Active!=null)throw new InvalidOperationException("Finish the active request before changing its meeting point.");
        if(!Workflow.Native.GameWorkflowExecutor.TryCaptureCurrentLocation(out var location,out var reason)||location==null)
            throw new InvalidOperationException(reason);
        if(location.AetheryteId==0)throw new InvalidOperationException("Record an outdoor meeting territory with a main aetheryte.");
        Supply.Meeting=location;SaveSupplyDraft();
    }
    public void PublishSupply()
    {
        Save();
        PublishProfile(Supply.ToTemplate(plugin.Config.Characters.Select(c=>c.ContentId)));
    }
    private void PublishProfile(SavedTransferJob template)
    {
        if(Busy||settings.Active!=null)throw new InvalidOperationException("Finish the active request first.");
        var publisher=plugin.Store.Publisher??throw new InvalidOperationException("Authorize this PC as a store publisher first.");
        var copy=JsonConvert.DeserializeObject<SavedTransferJob>(JsonConvert.SerializeObject(template))!;
        var local=plugin.Config.Characters.Select(c=>c.ContentId).ToHashSet();
        foreach(var d in copy.ItemDefinitions){d.Sources=d.Sources.Where(local.Contains).Distinct().ToList();if(d.Sources.Count==0)throw new InvalidOperationException("Every profile item must have a provider on this PC.");}
        if(copy.ItemDefinitions.Count()>50||copy.Meeting.AetheryteId==0||copy.Meeting.TerritoryId==0)throw new InvalidOperationException("Choose a meeting point and at most 50 items.");
        automaticPublication=false;publishingAccess=publisher;
        settings.Enabled=false;Save();
        Start(async()=>{var existing=await api.Offer(publisher,lifetime.Token);return ()=>{publishing=copy;publishRevision=existing?.Revision??0;publishIndex=0;publishItems.Clear();BeginCache();};});
    }
    private void BeginCache()
    {
        var d=publishing!.ItemDefinitions.ElementAt(publishIndex);
        var item=Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(d.ItemId);
        if(item==null||item.Value.IsUntradable)throw new InvalidOperationException("Delivery profiles require tradable items.");
        cache=new(plugin.Config.Characters.Where(c=>d.Sources.Contains(c.ContentId)),new Dictionary<uint,string>{{d.ItemId,item.Value.Name.ToString()}},new string('0',64));
    }
    public void Request(FriendOffer offer,ulong recipientId,StoreStockItem[] items,bool enableAutoRetainerAfterRequest=false)
    {
        if(settings.Active!=null||settings.Draft!=null)throw new InvalidOperationException("Finish or cancel your existing request first.");
        if(!plugin.Workflow.CanStartFriendDelivery)throw new InvalidOperationException("Finish the current job on this PC before requesting delivery.");
        var access=browsing??throw new InvalidOperationException("Select a friend's store first.");
        if(access.Role!="reader"||!offer.CanRequest)throw new InvalidOperationException("This stock is view only. Ask the store owner for request access.");
        var recipient=plugin.Config.Characters.Single(c=>c.ContentId==recipientId);
        if(items.Length==0||items.Any(i=>i.Quantity==0||i.Quantity>(offer.Items.SingleOrDefault(s=>s.ItemId==i.ItemId&&s.HighQuality==i.HighQuality)?.Quantity??0)))throw new InvalidOperationException("Choose quantities within available stock.");
        settings.AccessUrl=access.Url;settings.Supplying=false;
        settings.EnableAutoRetainerAfterRequest=enableAutoRetainerAfterRequest;
        settings.Recovery.Resume();serviceFailures=0;DeliveryWaitReason="";
        settings.Draft=new(Guid.NewGuid(),offer.SourceId,plugin.Config.Workflow.PeerId,new(recipientId.ToString(System.Globalization.CultureInfo.InvariantCulture),recipient.Name,recipient.World),items,offer.PriceRevision);
        Save();armed=true;SubmitDraft();
    }
    private void SubmitDraft()
    {
        var draft=settings.Draft!;var access=Access();
        Start(async()=>{var order=await api.Request(access,draft.Id,draft.Source,draft.Peer,draft.Recipient,draft.Items,lifetime.Token,draft.PriceRevision);return ()=>{settings.Active=order;settings.Draft=null;Save();DeliveryWaitReason="";Status="Stock reserved. Waiting for the supplier and this PC to be ready.";nextPoll=0;};},true);
    }
    public void Reconnect()
    {
        settings.Recovery.Resume();Save();armed=true;serviceFailures=0;Error="";nextPoll=0;
        SetDeliveryWait(FinalizingDelivery ? "Closing the ended delivery; waiting for both clients to confirm stopping." : "Connecting the delivery; waiting for both clients to be ready.");
        if(settings.Active is {} active)plugin.Workflow.ReconnectFriendDelivery(Access(),active);
        if(settings.Draft!=null&&pending==null)SubmitDraft();
    }

    private void SetDeliveryWait(string reason)
    {
        if (DeliveryWaitReason != reason && settings.Active is { } active)
            plugin.Workflow.RecordDiagnostic($"friend request={active.Id}; finalizing={FinalizingDelivery}; wait={reason}");
        DeliveryWaitReason = reason;
        Status = reason;
    }
    public void Cancel(FriendOrder order)
    {
        var access=settings.Active?.Id==order.Id?Access():order.GuestPeer==plugin.Config.Workflow.PeerId?browsing??Access():plugin.Store.Publisher??throw new InvalidOperationException("Publisher unavailable.");
        Start(async()=>{await api.Cancel(access,order.Id,lifetime.Token);return ()=>{if(settings.Active?.Id==order.Id){settings.Active=null;Save();}Refresh();};});
    }
    public void ClearUnsubmittedRequest()
    {
        if(settings.Draft is not {} draft)return;
        var access=Access();
        Start(async()=>{var orders=await api.Orders(access,lifetime.Token);return ()=>
        {
            settings.Active=orders.FirstOrDefault(o=>o.Id==draft.Id);settings.Draft=null;armed=false;settings.Recovery.Pause();Save();
            Status=settings.Active==null?"Unsubmitted request cleared. Refresh stock before trying again.":"The request was already accepted. Reconnect it or cancel it while queued.";
        };});
    }
    public void Pause()
    {
        stopGeneration++;armed=false;settings.Enabled=false;settings.Recovery.Pause();
        try {Save();}catch {Error="Friend requests stopped, but their paused state could not be saved. Check diagnostics before reloading.";}
        Status="Friend requests paused. Active stock remains reserved until delivery is reconciled.";
    }
    public void Update()
    {
        try { UpdateCore(); }
        catch(Exception ex)
        {
            if(automaticPublication)
            {
                automaticPublication=false;publishing=null;cache=null;ScheduleStockRefresh();
                StockRefreshStatus="Stock refresh deferred: "+ex.Message;return;
            }
            if(settings.Active!=null||settings.Draft!=null) HoldRecovery(ex.Message);
            else Error=ex.Message;
        }
    }
    public void HoldRecovery(string reason)
    {
        armed=false;
        if(FinalizingDelivery)settings.Recovery.BlockFinalization(reason);else settings.Recovery.Block(reason);
        Error=reason;Status=(FinalizingDelivery?"Closing the delivery needs attention: ":"Delivery needs attention: ")+reason;
        try { Save(); } catch { healthy=false; }
        if(plugin.Workflow.FriendDeliveryConnected&&plugin.Workflow.Busy) plugin.Workflow.Pause("Friend delivery needs attention: "+reason);
    }
    private void UpdateCore()
    {
        UpdateCloudDelivery();
        if (supplyOverviewRead is { IsCompleted: true } overview)
        { supplyOverviewRead = null; overview.GetAwaiter().GetResult()(); }
        UpdateSupplierStatus();
        if(pending is {IsCompleted:true} task)
        {
            pending=null;
            var delivery=pendingDeliveryOperation;pendingDeliveryOperation=false;
            try {task.GetAwaiter().GetResult()();serviceFailures=0;}
            catch(Exception ex)
            {
                if(automaticPublication)
                {
                    automaticPublication=false;publishing=null;cache=null;ScheduleStockRefresh();
                    StockRefreshStatus="Stock refresh deferred; previous published stock retained. "+ex.Message;
                    return;
                }
                var retry=FriendRecoveryState.IsTransientServiceFailure(ex);
                Error=ex is InvalidOperationException or IOException?ex.Message:"Friend request service unavailable.";
                nextPoll=Environment.TickCount64+FriendRecoveryState.RetryDelay(++serviceFailures);publishing=null;cache=null;
                if(delivery&&retry) Status="Connection interrupted; retrying automatically. The original request and reserved stock are retained.";
                else if(delivery) HoldRecovery(Error);
            }
        }
        if(cache is {} reader)
        {
            if(automaticPublication&&!plugin.Workflow.CanStartFriendDelivery)
            {
                cache=null;publishing=null;automaticPublication=false;nextStockRefresh=Environment.TickCount64+60_000;
                StockRefreshStatus="Waiting for the current job before refreshing stock.";return;
            }
            reader.Step();Status=reader.Progress;
            if(reader.Complete)
            {
                cache=null;
                if(reader.Warnings.Count>0)
                {
                    publishing=null;
                    var warning="Could not refresh stock: "+string.Join(" ",reader.Warnings.Take(3));
                    if(automaticPublication){automaticPublication=false;StockRefreshStatus=warning;ScheduleStockRefresh();}else Error=warning;
                    return;
                }
                var d=publishing!.ItemDefinitions.ElementAt(publishIndex);
                var stock=reader.Results.SelectMany(r=>r.Items).Where(i=>i.HighQuality==d.HighQuality).ToArray();
                var total=stock.Aggregate(0UL,(sum,i)=>checked(sum+i.Quantity));
                // Subtract once across the selected providers. The service separately subtracts request reservations.
                var surplus=SupplyStockPolicy.PublishableQuantity(total,d.SourceHoldQuantity);
                if(surplus>0)publishItems.Add(new(d.ItemId,stock[0].Name,d.HighQuality,surplus));
                if(++publishIndex<publishing.ItemDefinitions.Count()){BeginCache();return;}
                var snapshot=publishing;publishing=null;var items=publishItems.ToArray();var access=publishingAccess!;
                if(automaticPublication)
                {
                    if((!settings.AutoRefreshStock&&!manualCountRefresh)||plugin.Store.Publisher!=access)
                    {automaticPublication=false;return;}
                    // The server checks revision and reservations atomically, including requests made during this cache read.
                    // No profile change: keep delivery permission and recovery journals untouched.
                    Start(async()=>{await api.Publish(access,publishRevision,plugin.Config.Workflow.PeerId,snapshot.Definition.Name,items,lifetime.Token);return ()=>
                    {
                        settings.PublishedAt=DateTimeOffset.UtcNow;Save();automaticPublication=false;ScheduleStockRefresh();
                        StockRefreshStatus=$"Published counts refreshed at {settings.PublishedAt.Value.ToLocalTime():t}.";
                        RefreshSupplyOverview();
                    };});
                    return;
                }
                // Persist the profile before publication; do not accept requests until its publication is acknowledged.
                settings.PendingTemplate=snapshot;settings.PendingItems=items;settings.PendingRevision=publishRevision;settings.Enabled=false;Save();
                Start(async()=>{await api.Publish(access,publishRevision,plugin.Config.Workflow.PeerId,snapshot.Definition.Name,items,lifetime.Token);return ()=>{settings.Template=snapshot;settings.PublishedAt=DateTimeOffset.UtcNow;settings.PendingTemplate=null;settings.PendingItems=[];Save();ScheduleStockRefresh();Status="Requestable stock published. Enable automatic deliveries on this PC when ready.";Refresh();};});
            }
        }
        if(pending!=null||publishing!=null||!healthy)return;
        if(settings.Active is {} active)
        {
            if (CloudClosing(active) || !CloudReady(active)) return;
            var finalizing = FinalizingDelivery;
            if(finalizing ? !settings.Recovery.CanFinalize : !armed&&!(settings.Supplying&&plugin.Workflow.FriendDeliveryFinished))return;
            if(finalizing)plugin.Workflow.ValidateEndedFriendDeliveryCleanup(active);
            if(active.State=="active"&&!plugin.Workflow.FriendDeliveryConnected)
            {
                var canConnect = finalizing ? plugin.Workflow.CanRestoreEndedFriendDelivery(active)
                    : plugin.Workflow.CanStartFriendDelivery || plugin.Workflow.CanRestoreFriendDelivery(active);
                if(!canConnect)
                {
                    SetDeliveryWait(finalizing
                        ? "Waiting for this client's current task to finish before closing the ended delivery."
                        : plugin.Workflow.WaitingForEndStop
                            ? "Waiting for the previous job's stop confirmation before connecting this delivery."
                            : "Waiting for this client's current task to finish before connecting the delivery.");
                    return;
                }
                SetDeliveryWait(finalizing ? "Connecting to the friend to confirm the ended delivery has stopped." : "Connecting to the friend delivery…");
                plugin.Workflow.ConnectFriendDelivery(Access(),active,settings.Supplying?settings.Template:null);
            }
            if(settings.Supplying&&active.State=="active")
            {
                plugin.Workflow.StartFriendDelivery();
                if(settings.Recovery.PendingClaimId==active.Id&&plugin.Workflow.Run?.FriendRequestId==active.Id)
                {settings.Recovery.PendingClaimId=null;Save();}
                if(plugin.Workflow.FriendDeliveryFinished)
                {
                    var receipt=TradeHistoryProjection.Create(plugin.Workflow.Run!);var access=Access();
                    // The complete movement log stays on the supplier. Hosted receipts retain item totals and outcome.
                    receipt.Movements=[];receipt.Notes=receipt.Notes.TakeLast(10).ToList();
                    if(Environment.TickCount64<nextPoll)return;
                    nextPoll=Environment.TickCount64+5000;
                    SetDeliveryWait("Publishing the final delivery receipt and settling its reservation…");
                    Start(async()=>{await api.Finish(access,active.Id,JsonConvert.SerializeObject(receipt),lifetime.Token);return ()=>{plugin.Workflow.ReleaseFriendDelivery();settings.Active=null;Save();DeliveryWaitReason="";Status="Friend delivery recorded in Past Trades.";nextStockRefresh=Environment.TickCount64+60_000;};},true);
                }
                else if(finalizing)
                    SetDeliveryWait(plugin.Workflow.WaitingForEndStop
                        ? "Delivery ended. Waiting for the friend's client to confirm its actions have stopped."
                        : "Delivery ended. Waiting for local actions to stop before publishing the receipt.");
                else DeliveryWaitReason="";
                return;
            }
            if(plugin.Workflow.FriendDeliveryTransportReady)
                DeliveryWaitReason="";
            if(Environment.TickCount64<nextPoll)return;nextPoll=Environment.TickCount64+5000;
            if(active.State=="queued"&&!plugin.Workflow.CanStartFriendDelivery)return;
            var guestAccess=Access();
            Start(async()=>{var latest=await api.Presence(guestAccess,active.Id,lifetime.Token);return ()=>
            {
                settings.Active=latest;Save();
                if(latest.State=="completed"&&plugin.Workflow.FriendWorkerIdle)
                {
                    if(latest.Receipt is {} json)
                    {
                        var receipt=JsonConvert.DeserializeObject<TradeReceipt>(json,new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None,MaxDepth=32})
                            ??throw new InvalidDataException("Missing delivery receipt.");
                        if(receipt.Id==Guid.Empty||receipt.Items==null||receipt.Items.Count>50||receipt.Items.Any(i=>!active.Items.Any(a=>a.ItemId==i.ItemId&&a.HighQuality==i.HighQuality)))throw new InvalidDataException("Invalid delivery receipt.");
                        plugin.Workflow.TradeHistory.Record(receipt);
                        if(!plugin.Workflow.TradeHistory.Records.Any(r=>r.Id==receipt.Id))throw new IOException("Could not save the delivery receipt.");
                    }
                    plugin.Workflow.ReleaseFriendDelivery();settings.Active=null;Save();DeliveryWaitReason="";Status="Delivery finished. See Past Trades for delivered quantities and any shortfall.";
                }
                else if(latest.State=="cancelled"){settings.Active=null;Save();DeliveryWaitReason="";Status="Request cancelled; no delivery was started.";}
            };},true);
            return;
        }
        if(settings.Draft!=null)
        {
            if(armed&&Environment.TickCount64>=nextPoll) {nextPoll=Environment.TickCount64+10000;SubmitDraft();}
            return;
        }
        if(settings.Enabled&&settings.Template!=null&&plugin.Store.Publisher is {} publisher&&Environment.TickCount64>=nextPoll)
        {
            nextPoll=Environment.TickCount64+10000;
            var canClaim=plugin.Workflow.CanStartFriendDelivery;
            var generation=stopGeneration;var peerId=plugin.Config.Workflow.PeerId;
            Start(async()=>
            {
                var orders=await api.Orders(publisher,lifetime.Token);
                var interrupted=orders.FirstOrDefault(o=>o.HostPeer==peerId&&o.State=="active");
                if(interrupted!=null)return ()=>
                {
                    settings.Active=interrupted;settings.AccessUrl=publisher.Url;settings.Supplying=true;DeliveryWaitReason="";
                    if(!settings.Recovery.CanRestoreClaim(interrupted.Id,plugin.Workflow.Run?.FriendRequestId)) {HoldRecovery("An active request has no matching local transfer journal. Preserve diagnostics; it cannot be restarted as a new delivery.");return;}
                    armed=settings.Enabled&&generation==stopGeneration&&settings.Recovery.CanRun;Save();Status="Restored the active request; reconnecting and reconciling automatically.";
                };
                if(!canClaim)return ()=>IncomingOrders=orders;
                var candidate=orders.Where(o=>o.HostPeer==peerId&&o.State=="queued"&&o.GuestSeen>DateTimeOffset.UtcNow.AddSeconds(-40)).OrderBy(o=>o.CreatedAt).FirstOrDefault();
                if(candidate==null)return ()=>IncomingOrders=orders;
                return ()=>
                {
                    IncomingOrders=orders;
                    if(!settings.Enabled||generation!=stopGeneration)return;
                    settings.Recovery.Resume();settings.Recovery.PendingClaimId=candidate.Id;Save();
                    Start(async()=>
                    {
                        var claimed=await api.Claim(publisher,candidate.Id,lifetime.Token);
                        return ()=>{settings.Active=claimed;settings.AccessUrl=publisher.Url;settings.Supplying=true;Save();DeliveryWaitReason="";armed=settings.Enabled&&generation==stopGeneration&&settings.Recovery.CanRun;Status=armed?"Friend request claimed; preparing both accounts.":"Request claimed while stopping. Continue it explicitly to begin.";};
                    },true);
                };
            },true);
        }
        if(!Busy&&settings.AutoRefreshStock&&settings.Template!=null&&settings.PendingTemplate==null&&
           plugin.Store.Publisher!=null&&plugin.Workflow.CanStartFriendDelivery&&Environment.TickCount64>=nextStockRefresh)
            RefreshPublishedStock();
    }
    private void UpdateSupplierStatus()
    {
        if(statusPublication is {IsCompleted:true} finished)
        { try { finished.GetAwaiter().GetResult(); } catch { /* Advisory only. Failure must not stop a delivery. */ } statusPublication=null; }
        if(statusPublication!=null||Environment.TickCount64<nextStatusPublication||plugin.Store.Publisher is not {} publisher||settings.Template==null)return;
        nextStatusPublication=Environment.TickCount64+60000;
        var state=!healthy||!settings.Enabled?"disabled":settings.Active!=null||settings.Draft!=null||!plugin.Workflow.CanStartFriendDelivery?"busy":"ready";
        statusPublication=api.SupplierStatus(publisher,state,lifetime.Token);
    }
    public void Dispose(){lifetime.Cancel();api.Dispose();lifetime.Dispose();}
}
