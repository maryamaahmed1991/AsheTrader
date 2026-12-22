using System.Text.Json;
using AsheTrader.Core.Networking;

namespace AsheTrader.Core.Store;

public sealed record FriendRecipient(string ContentId, string Name, string World);
public sealed record FriendAllowedItem(uint ItemId, bool HighQuality);
public sealed record FriendGrant(string ReaderId, string SourceId, FriendAllowedItem[]? Items = null, bool CanRequest = true);
public sealed record FriendStockCount(uint ItemId, bool HighQuality, ulong Published, ulong Reserved);
public sealed record FriendSupplierStatus(string State, DateTimeOffset? SeenAt);
public sealed record FriendOffer(string SourceId, string Label, long Revision, DateTimeOffset UpdatedAt, StoreStockItem[] Items, long PriceRevision = 0, ItemPrice[]? Prices = null,
    FriendStockCount[]? Stock = null, FriendSupplierStatus? Delivery = null, bool CanRequest = false);
public sealed record FriendOfferState(long Revision, int Enabled, string Label, Guid PeerId, string Items, FriendStockCount[]? Stock = null);
public sealed record FriendOrder(Guid Id, string SourceId, string ReaderId, Guid HostPeer, Guid GuestPeer,
    FriendRecipient Recipient, StoreStockItem[] Items, string State, DateTimeOffset CreatedAt, string? Receipt,DateTimeOffset? GuestSeen=null,
    FriendDeliveryControl? Control=null);
public sealed record FriendDeliveryStop(Guid RunId, Guid JobId, Guid PeerId, Guid[] Commands);
public sealed record FriendDeliveryCheckpointStatus(string Kind, string Detail);
public sealed record FriendDeliveryProgress(long Sequence, DateTimeOffset UpdatedAt, string Receipt, bool HasUncertain);
public sealed record FriendDeliveryEvent(long Sequence, DateTimeOffset At, string Kind, string Side, string Detail);
public sealed record FriendDeliveryControl
{
    public Guid OrderId { get; init; }
    public string State { get; init; } = "";
    public Guid? RunId { get; init; }
    public Guid? JobId { get; init; }
    public DateTimeOffset? StopRequestedAt { get; init; }
    public string? StopRequestedBy { get; init; }
    public FriendDeliveryStop? Stop { get; init; }
    public DateTimeOffset? HostStoppedAt { get; init; }
    public DateTimeOffset? GuestStoppedAt { get; init; }
    public FriendDeliveryProgress? Progress { get; init; }
    public FriendDeliveryProgress? LastUncertainProgress { get; init; }
    public FriendDeliveryEvent[] Events { get; init; } = [];

    // Record equality compares arrays by reference. Compare the two array fields by
    // value instead of serializing two complete receipt and event histories on each poll.
    public bool SameSnapshot(FriendDeliveryControl? other)
    {
        if (other == null || !(this with { Events = other.Events, Stop = other.Stop }).Equals(other)
            || !Events.AsSpan().SequenceEqual(other.Events)) return false;
        if (Stop == null || other.Stop == null) return Stop == other.Stop;
        return (Stop with { Commands = other.Stop.Commands }).Equals(other.Stop)
            && Stop.Commands.AsSpan().SequenceEqual(other.Stop.Commands);
    }
}
public sealed record FriendDeliveryCheckpoint(Guid RunId, Guid JobId, long Sequence, string Receipt,
    bool HasUncertain, FriendDeliveryCheckpointStatus? Status=null);
public sealed record FriendEnvelope(long Sequence, PeerMessage Message);
public sealed record FriendExchange(FriendEnvelope[] Messages);

public sealed class FriendTransferApi : IDisposable
{
    private readonly StoreApi api = new();
    public Task<FriendGrant[]> Grants(StoreAccess a,CancellationToken ct) => api.Send<FriendGrant[]>(a,HttpMethod.Get,"v1/transfers/grants",null,ct);
    public Task<JsonElement> Grant(StoreAccess a,string reader,string source,bool enable,CancellationToken ct,FriendAllowedItem[]? items=null,bool canRequest=true) => api.Send<JsonElement>(a,enable?HttpMethod.Put:HttpMethod.Delete,"v1/transfers/grants",new {readerId=reader,sourceId=source,items,canRequest},ct);
    public Task<FriendOfferState?> Offer(StoreAccess a,CancellationToken ct) => api.Send<FriendOfferState?>(a,HttpMethod.Get,"v1/transfers/offer",null,ct);
    public Task<JsonElement> Publish(StoreAccess a,long revision,Guid peer,string label,StoreStockItem[] items,CancellationToken ct) => api.Send<JsonElement>(a,HttpMethod.Put,"v1/transfers/offer",new {revision,peerId=peer,label,items,enabled=true},ct);
    public Task<FriendOffer[]> Offers(StoreAccess a,CancellationToken ct) => api.Send<FriendOffer[]>(a,HttpMethod.Get,"v1/transfers/shop",null,ct);
    public Task<JsonElement> SupplierStatus(StoreAccess a,string state,CancellationToken ct) => api.Send<JsonElement>(a,HttpMethod.Put,"v1/transfers/supplier-status",new {state},ct);
    public Task<FriendOrder[]> Orders(StoreAccess a,CancellationToken ct) => api.Send<FriendOrder[]>(a,HttpMethod.Get,"v1/transfers/orders",null,ct);
    public Task<FriendOrder[]> PollOrders(StoreAccess a,CancellationToken ct) => api.Send<FriendOrder[]>(a,HttpMethod.Get,"v1/transfers/orders?poll=1",null,ct);
    public Task<FriendOrder> Order(StoreAccess a,Guid id,CancellationToken ct) => api.Send<FriendOrder>(a,HttpMethod.Get,$"v1/transfers/orders/{id:D}",null,ct);
    public Task<FriendOrder> Request(StoreAccess a,Guid id,string source,Guid peer,FriendRecipient recipient,StoreStockItem[] items,CancellationToken ct,long priceRevision=0) => api.Send<FriendOrder>(a,HttpMethod.Post,"v1/transfers/orders",new {id,sourceId=source,guestPeer=peer,recipient,items,priceRevision},ct);
    public Task<FriendOrder> Claim(StoreAccess a,Guid id,CancellationToken ct) => api.Send<FriendOrder>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/claim",new {},ct);
    public Task<FriendOrder> Presence(StoreAccess a,Guid id,CancellationToken ct) => api.Send<FriendOrder>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/presence",new {},ct);
    public Task<JsonElement> Cancel(StoreAccess a,Guid id,CancellationToken ct) => api.Send<JsonElement>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/cancel",new {},ct);
    public Task<JsonElement> Finish(StoreAccess a,Guid id,string receipt,CancellationToken ct) => api.Send<JsonElement>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/finish",new {receipt},ct);
    public Task<FriendDeliveryControl> Control(StoreAccess a,Guid id,CancellationToken ct) => api.Send<FriendDeliveryControl>(a,HttpMethod.Get,$"v1/transfers/orders/{id:D}/control",null,ct);
    public Task<FriendDeliveryControl> Progress(StoreAccess a,Guid id,FriendDeliveryCheckpoint checkpoint,CancellationToken ct) => api.Send<FriendDeliveryControl>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/progress",checkpoint,ct);
    public Task<FriendDeliveryControl> Stop(StoreAccess a,Guid id,FriendDeliveryStop? stop,CancellationToken ct,bool notStarted=false) => api.Send<FriendDeliveryControl>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/stop",(object?)stop??new {notStarted},ct);
    public Task<FriendDeliveryControl> Stopped(StoreAccess a,Guid id,Guid runId,Guid jobId,CancellationToken ct) => api.Send<FriendDeliveryControl>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/stopped",new {runId,jobId},ct);
    public Task<FriendExchange> Exchange(StoreAccess a,Guid id,long after,PeerMessage[] messages,CancellationToken ct) => api.Send<FriendExchange>(a,HttpMethod.Post,$"v1/transfers/orders/{id:D}/exchange",new {after,messages},ct);
    public void Dispose()=>api.Dispose();
}
