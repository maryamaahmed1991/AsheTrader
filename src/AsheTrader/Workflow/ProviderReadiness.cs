using AsheTrader.Integrations;

namespace AsheTrader.Workflow;

public sealed record ProviderReadiness(bool Registered, bool CacheReady, string Detail);

public sealed partial class WorkflowService
{
    private HashSet<ulong>? RegisteredProviderIds;
    private Queue<ulong> providerChecks = new();
    private long nextProviderCheck;
    public IReadOnlyDictionary<ulong, ProviderReadiness> ProviderChecks { get; private set; } = new Dictionary<ulong, ProviderReadiness>();
    public bool CheckingProviders => providerChecks.Count > 0;
    public DateTimeOffset? ProvidersCheckedAt { get; private set; }
    public string ProviderRefreshStatus { get; private set; } = "";

    public void RefreshProviderReadiness()
    {
        if (CheckingProviders) return;
        var previous = plugin.Config.Characters.Select(c => c.ContentId).ToHashSet();
        RefreshLocalRoster();
        ProvidersCheckedAt = DateTimeOffset.UtcNow;
        ProviderChecks = new Dictionary<ulong, ProviderReadiness>();
        if (RegisteredProviderIds == null)
        {
            ProviderRefreshStatus = RosterStatus;
            return; // A failed roster query is unknown, not proof that characters were removed.
        }
        var missing = previous.Except(RegisteredProviderIds).Count();
        ProviderRefreshStatus = $"{RegisteredProviderIds.Count} registered · {RegisteredProviderIds.Except(previous).Count()} added · {missing} previously saved not found. Selections kept.";
        providerChecks = new(plugin.Config.Characters.Select(c => c.ContentId).Where(id => id != 0).Distinct());
        nextProviderCheck = 0;
    }

    private void UpdateProviderReadiness(long now)
    {
        if (providerChecks.Count == 0 || now < nextProviderCheck) return;
        nextProviderCheck = now + 100;
        var id = providerChecks.Dequeue();
        ProviderReadiness result;
        if (RegisteredProviderIds == null)
            result = new(false, false, "AutoRetainer roster could not be read. Refresh to check again.");
        else if (!RegisteredProviderIds.Contains(id))
            result = new(false, false, "Not found in the latest AutoRetainer roster. The saved selection is retained.");
        else
        {
            // Read only cached bags/retainers; no login, inventory windows, or item movement.
            var ready = new AllaganToolsClient().TryReadCharacter(id, 10155, false, out _, out var error);
            result = new(true, ready, ready
                ? "Allagan Tools returned complete carried and AR-known retainer caches. Cached data may be stale; this does not verify travel access or live stock."
                : error);
        }
        var updated = ProviderChecks.ToDictionary(x => x.Key, x => x.Value);
        updated[id] = result;
        ProviderChecks = updated;
    }
}
