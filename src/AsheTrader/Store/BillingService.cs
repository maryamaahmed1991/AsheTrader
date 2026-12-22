using System.Text.Json;
using AsheTrader.Core.Store;

namespace AsheTrader.Store;

internal sealed class BillingService(Plugin plugin) : IDisposable
{
    private readonly StoreApi api = new();
    private readonly CancellationTokenSource lifetime = new();
    private Task<Action>? pending;
    private StoreAccess? loadedAccess;
    private long nextLoadAttempt;
    private long nextDeviceRegistration;
    private Task? deviceRegistration;
    public string SharingStatus { get; private set; } = "";
    public bool Busy => pending != null;
    public string Status { get; private set; } = "";
    public PriceBook? Prices { get; private set; }
    public Dictionary<(uint, bool), int> PriceDraft { get; } = [];
    public bool PricesDirty { get; private set; }
    public BillableRequest[] Requests { get; private set; } = [];
    public FriendOrder[] Activity { get; private set; } = [];
    public StoreInvoice[] Invoices { get; private set; } = [];
    public ListingProfile[] Profiles { get; private set; } = [];
    public InvoiceListing[] Listings { get; private set; } = [];
    public StoreAccess? Access => plugin.Store.Publisher is { } publisher
        ? plugin.Store.Owner is { } owner && owner.Url == publisher.Url ? owner : publisher
        : plugin.Store.Owner;
    public bool CanEditPrices => Access?.Role == "owner";
    public bool Current => loadedAccess == Access;

    public void EnsureLoaded() { if (!Busy && Access != null && Environment.TickCount64 >= nextLoadAttempt) Refresh(); }
    public void SetPrice(uint id, bool hq, int? value)
    {
        if (!CanEditPrices || !Current) return;
        if (value is { } price) PriceDraft[(id, hq)] = Math.Clamp(price, 0, InvoicePricing.MaximumUnitPrice);
        else PriceDraft.Remove((id, hq));
        PricesDirty = true;
    }
    public void Refresh()
    {
        if (Access is not { } access) return;
        nextLoadAttempt = Environment.TickCount64 + 30000;
        Start(async () =>
        {
            // Overlap independent reads, keep each cursor chain ordered, and only
            // publish a complete refresh after all reads succeed for this access.
            var prices = Get<PriceBook>(access, "prices");
            var requests = Pages<BillableRequest>(access, "requests");
            var activity = Pages<FriendOrder>(access, "activity");
            await Task.WhenAll(prices, requests, activity).ConfigureAwait(false);
            var invoices = Pages<StoreInvoice>(access, "invoices");
            var profiles = Get<ListingProfile[]>(access, "profiles");
            var listings = Get<InvoiceListing[]>(access, "listings?shared=true");
            await Task.WhenAll(invoices, profiles, listings).ConfigureAwait(false);
            return () =>
            {
                if (Access != access) return;
                var different = loadedAccess != access;
                loadedAccess = access; Requests = requests.Result; Activity = activity.Result;
                Invoices = invoices.Result; Profiles = profiles.Result; Listings = listings.Result;
                nextLoadAttempt = Environment.TickCount64 + 30000;
                // An explicit save conflict must not destroy the user's pending edits.
                if (!PricesDirty || different) ApplyPrices(prices.Result);
                Status = PricesDirty ? "Deliveries refreshed. Unsaved prices retained; discard edits to reload current prices." : "Billing is up to date.";
            };
        }, "Loading prices and invoices…");
    }
    private void ApplyPrices(PriceBook prices)
    {
        Prices = prices; PriceDraft.Clear();
        foreach (var p in prices.Items) PriceDraft[(p.ItemId, p.HighQuality)] = checked((int)p.UnitPrice);
        PricesDirty = false;
    }
    public void DiscardPrices() { PricesDirty = false; Refresh(); }
    public void SavePrices()
    {
        if (!CanEditPrices || !Current || Prices == null || Access is not { } access) return;
        var items = DraftPrices(); var revision = Prices.Revision;
        Start(async () =>
        {
            var saved = await api.Send<PriceBook>(access, HttpMethod.Put, "v1/billing/prices", new { revision, items }, lifetime.Token);
            return () => { if (Access == access) { ApplyPrices(saved); Status = "Prices saved. Existing requests retain their original prices."; } };
        }, "Saving unit prices…");
    }
    public ItemPrice[] DraftPrices() => PriceDraft.Select(p => new ItemPrice(p.Key.Item1, p.Key.Item2, p.Value)).ToArray();
    public void CreateInvoice(Guid id, Guid[] requestIds, ItemPrice[] legacyPrices)
    {
        if (Access is not { } access || !Current) return;
        Start(async () =>
        {
            var invoice = await api.Send<StoreInvoice>(access, HttpMethod.Post, "v1/billing/invoices", new { id, requestIds, prices = legacyPrices }, lifetime.Token);
            return () => { if (Access == access) { Invoices = Invoices.Where(x => x.Id != invoice.Id).Prepend(invoice).ToArray(); Requests = Requests.Select(x => requestIds.Contains(x.Id) ? x with { InvoiceId = invoice.Id } : x).ToArray(); Status = $"Invoice created: {invoice.Total:N0} gil."; } };
        }, "Creating invoice…");
    }
    public void SetPaid(StoreInvoice invoice, bool paid)
    {
        if (Access is not { } access || !Current) return;
        Start(async () => { await api.Send<JsonElement>(access, HttpMethod.Put, $"v1/billing/invoices/{invoice.Id:D}/payment", new { paid, note = invoice.Note, revision = invoice.Revision }, lifetime.Token); return Refresh; }, "Saving manual payment status…");
    }
    private readonly Dictionary<Guid, Guid> listingIntents = [];
    public void RemoveProfile(ListingProfile profile)
    {
        if (!Current || Access is not { } access) return;
        Start(async () =>
        {
            await api.Send<JsonElement>(access, HttpMethod.Delete, $"v1/billing/profiles/{profile.Id:D}", null, lifetime.Token);
            return () =>
            {
                if (Access != access) return;
                Profiles = Profiles.Where(p => p.Id != profile.Id).ToArray();
                Status = "Mannequin registration removed. Invoice history and in-game listings are unchanged.";
            };
        }, "Removing mannequin registration…");
    }
    public void SavePaymentPatterns(ListingProfile profile, string patterns, bool highQuality)
    {
        if (!Current || profile.PeerId != plugin.Config.Workflow.PeerId || plugin.Store.Publisher is not { } publisher) return;
        try { patterns = string.Join(", ", MannequinEquipmentSlots.ParsePatterns(patterns)); }
        catch (ArgumentException ex) { Status = ex.Message; return; }
        var updated = profile with { PaymentPatterns = patterns, ItemId = 0, HighQuality = highQuality };
        Start(async () =>
        {
            await api.Send<JsonElement>(publisher, HttpMethod.Put, "v1/billing/profiles", updated, lifetime.Token);
            return () => { Profiles = Profiles.Select(p => p.Id == updated.Id ? updated : p).ToArray(); Status = "Payment item rules saved. Existing queued tasks keep their original rules."; };
        }, "Saving payment item rules…");
    }
    public void QueueListing(StoreInvoice invoice, ListingProfile profile)
    {
        if (Access is not { } access || !Current) return;
        if (!listingIntents.TryGetValue(invoice.Id, out var id)) listingIntents[invoice.Id] = id = Guid.NewGuid();
        Start(async () =>
        {
            var listing = await api.Send<InvoiceListing>(access, HttpMethod.Post, "v1/billing/listings", new { id, invoiceId = invoice.Id, profileId = profile.Id }, lifetime.Token);
            return () => { Listings = Listings.Where(l => l.Id != listing.Id).Prepend(listing).ToArray(); Status = "Listing queued on the mannequin character's PC. Keep its game running."; };
        }, "Queueing mannequin listing…");
    }
    public void CancelListing(InvoiceListing listing)
    {
        if (Access is not { } access || !Current) return;
        Start(async () => { await api.Send<JsonElement>(access, HttpMethod.Post, $"v1/billing/listings/{listing.Id:D}/cancel", new { }, lifetime.Token); return () => { listingIntents.Remove(listing.InvoiceId); Refresh(); }; }, "Cancelling the inspected listing task…");
    }
    private Task<T> Get<T>(StoreAccess a, string path) => api.Send<T>(a, HttpMethod.Get, "v1/billing/" + path, null, lifetime.Token);
    private async Task<T[]> Pages<T>(StoreAccess a, string path)
    {
        var result = new List<T>(); string? next = null; var cursors = new HashSet<string>();
        do { var page = await Get<BillingPage<T>>(a, path + (next == null ? "" : "?before=" + Uri.EscapeDataString(next))); result.AddRange(page.Items); next = page.Next; }
        while (next != null && cursors.Add(next));
        return result.ToArray();
    }
    private void Start(Func<Task<Action>> work, string status)
    {
        if (Busy) return;
        Status = status; pending = work();
    }
    public void Update()
    {
        if (deviceRegistration is { IsCompleted: true } registration)
        {
            deviceRegistration = null;
            try { registration.GetAwaiter().GetResult(); SharingStatus = "Shared with trusted publisher PCs in this store."; nextLoadAttempt = 0; }
            catch { SharingStatus = "Shared history is waiting for trusted PC registration. Local history remains available."; }
        }
        if (deviceRegistration == null && Environment.TickCount64 >= nextDeviceRegistration)
        {
            nextDeviceRegistration = Environment.TickCount64 + 60000;
            if (plugin.Store.Publisher is { } publisher && plugin.Workflow.StoreDeviceLink(publisher.Url) is { } link)
                deviceRegistration = api.Send<JsonElement>(publisher, HttpMethod.Post, "v1/billing/device", new { deviceToken = link.Token }, lifetime.Token);
            else SharingStatus = "For shared history, connect each PC as a publisher to this store and pair them using a trusted PC invitation.";
        }
        if (pending is not { IsCompleted: true } task) return;
        pending = null;
        try { task.GetAwaiter().GetResult()(); }
        catch (Exception ex) { Status = ex is InvalidOperationException or IOException ? ex.Message : "Billing service unavailable. Retry to refresh; no game task was started."; }
    }
    public void Dispose() { lifetime.Cancel(); api.Dispose(); lifetime.Dispose(); }
}
