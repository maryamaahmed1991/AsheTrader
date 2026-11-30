namespace AsheTrader.Core.Store;

public sealed record HostingStore(string Id, string Label, string Name, string State,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RedeemedAt,
    int MaxPublishers, int MaxReaders, int MaxQueued, int DailyRequests,
    long Requests, long RowsRead, long RowsWritten);
public sealed record HostingOverview(int StoreLimit, HostingStore[] Stores);
public sealed record HostingInvitation(string Id, string Token, DateTimeOffset ExpiresAt);
public sealed record HostingRedemption(string Url, string Name);
public sealed record StoreSetupPending(StoreAccess Invitation, string Name, string OwnerToken, string PublisherToken)
{
    public override string ToString() => "Pending store setup (credentials hidden)";
}
