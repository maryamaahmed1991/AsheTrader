using AsheTrader.Core;
using AsheTrader.Core.Store;

namespace AsheTrader.Store;

/// <summary>Read-only invoices for the selected friend invitation. Poll only while viewed.</summary>
internal sealed class OwedInvoiceService(Plugin plugin) : IDisposable
{
    private readonly StoreApi api = new();
    private readonly CancellationTokenSource lifetime = new();
    private Task<OwedInvoicePage>? pending;
    private StoreAccess? pendingAccess;
    private StoreAccess? selected;
    private long nextRefresh;
    private long refreshedAt;
    public OwedInvoicePage? Snapshot { get; private set; }
    public string SelectedStoreUrl => selected?.Url ?? "";
    public bool Busy => pending != null;
    public string Error { get; private set; } = "";
    public string TravelStatus { get; private set; } = "";
    public DateTimeOffset? UpdatedAt { get; private set; }
    public bool Fresh => Snapshot != null && Error.Length == 0 && Environment.TickCount64 - refreshedAt < 60000;

    public void EnsureLoaded(StoreAccess? access)
    {
        if (access != selected)
        {
            selected = access; Snapshot = null; Error = ""; TravelStatus = ""; UpdatedAt = null; nextRefresh = 0;
        }
        if (!Busy && access != null && Environment.TickCount64 >= nextRefresh) Refresh();
    }
    public void Refresh()
    {
        if (Busy || selected is not { Role: "reader" } access || !plugin.Store.Readers.Contains(access)) return;
        nextRefresh = Environment.TickCount64 + 30000;
        pendingAccess = access;
        pending = OwedInvoiceReader.Read(api, access, lifetime.Token);
    }
    public void Update()
    {
        if (selected != null && !plugin.Store.Readers.Contains(selected)) EnsureLoaded(null);
        if (pending is not { IsCompleted: true } task) return;
        pending = null;
        try
        {
            var result = task.GetAwaiter().GetResult();
            if (pendingAccess != selected) return;
            Snapshot = result; Error = ""; UpdatedAt = DateTimeOffset.Now;
            refreshedAt = Environment.TickCount64; nextRefresh = refreshedAt + 30000;
        }
        catch (Exception ex)
        {
            if (pendingAccess != selected) return;
            Error = ex is InvalidOperationException or InvalidDataException ? ex.Message : "Could not refresh invoices. Check the store connection and try again.";
            nextRefresh = Environment.TickCount64 + 30000;
        }
    }
    // Called on the framework thread. No request, login, listing or payment is started.
    public void Travel(StoreAccess access, Guid invoiceId)
    {
        TravelStatus = "";
        if (selected != access || !plugin.Store.Readers.Contains(access) || !Fresh)
        { TravelStatus = "Refresh this store's invoices before travelling."; return; }
        var invoice = Snapshot?.Items.FirstOrDefault(i => i.Id == invoiceId);
        if (invoice?.CanTravel != true) { TravelStatus = "This invoice does not have an unpaid, ready payment listing."; return; }
        if (plugin.Workflow.Busy || plugin.Workflow.Run is { Step: not AsheTrader.Workflow.CoordinatorStep.Finished }
            || plugin.FuelQueue.HasUnfinishedRun || plugin.Utilities.HasUnfinishedRun || plugin.Trader.IsRunning
            || plugin.Fuel.Active || plugin.Listings.Busy || plugin.Friends.Active != null || plugin.Friends.HasPendingRequest
            || plugin.CompletionHandoff.Pending)
        { TravelStatus = "Finish the current task before travelling to pay an invoice."; return; }
        var ar = plugin.AutoRetainer.GetStatus();
        if (ar.Ready && (ar.Busy != false || ar.MultiModeEnabled != false))
        { TravelStatus = "Turn off AutoRetainer Multi Mode and let its current action finish before travelling."; return; }
        var p = invoice.Payment!;
        if (!plugin.Lifestream.TryTravel(new HouseProfile { Name = p.Mannequin, Address = p.HouseAddress }, out var error))
        { TravelStatus = error; return; }
        TravelStatus = "Lifestream travel started to the house plot. Enter the house and buy the listed item manually; the store owner records payment.";
    }
    public void Dispose() { lifetime.Cancel(); api.Dispose(); lifetime.Dispose(); }
}
