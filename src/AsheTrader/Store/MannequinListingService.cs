using System.Numerics;
using System.Text.Json;
using AsheTrader.Core;
using AsheTrader.Core.Store;
using AsheTrader.Fuel;
using AsheTrader.Workflow;
using AsheTrader.Workflow.Native;

namespace AsheTrader.Store;

internal sealed class ListingJournal
{
    public bool Paused { get; set; }
    public string Url { get; set; } = "";
    public InvoiceListing? Task { get; set; }
    public Guid Claim { get; set; }
    public bool SubmissionIssued { get; set; }
    public bool ApplyIssued { get; set; }
    public ListingProfile? SelectedPayment { get; set; }
    public MannequinSlotBinding? SelectedSlot { get; set; }
    public bool EnableAutoRetainerAfter { get; set; }
    public string? Result { get; set; }
    public string Detail { get; set; } = "";
    public string LastStopDiagnostics { get; set; } = "";
}

internal sealed partial class MannequinListingService : IDisposable
{
    private readonly Plugin plugin;
    private readonly StoreApi api = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SettingsFileStore file;
    private ListingJournal journal = new();
    private readonly GameWorkflowExecutor login = new();
    private readonly FuelDestinationRunner route = new();
    private Task<Action>? pending;
    private bool healthy = true, navigationOwned;
    private long nextPoll, actionAfter, stageStarted;
    private uint before;
    private ListingProfile[] paymentCandidates = [];
    private int paymentSlotIndex;
    private ulong target;
    private enum Stage { Idle, Claim, Settle, Login, Travel, Approach, Menu, Slot, Gear, Price, Submit, Verify, Apply, CloseForVerification, Reopen, VerifySaved, Closing }
    private Stage stage;
    public string Status { get; private set; } = "No mannequin listing running.";
    public string Diagnostics { get; private set; } = "";
    public bool Busy => stage != Stage.Idle || registration != null;
    public bool ExpectsLogout => stage == Stage.Login;
    public bool Paused => journal.Paused;
    public bool EnableAutoRetainerAfter { get => journal.EnableAutoRetainerAfter; set { journal.EnableAutoRetainerAfter = value; Save(); } }

    public MannequinListingService(Plugin plugin)
    {
        this.plugin = plugin; file = new(Path.Combine(Plugin.PluginInterface.ConfigDirectory.FullName, "mannequin-listing.json"));
        login.Diagnostic = TraceListing;
        route.Diagnostic = TraceListing;
        try
        {
            journal = JsonSerializer.Deserialize<ListingJournal>(file.Load() ?? "{}") ?? throw new InvalidDataException();
            if (journal.Task != null && journal.Result == null)
            { journal.Result = "attention"; journal.Detail = "Interrupted listing. Inspect the mannequin before creating another listing; nothing was repeated."; Save(); }
        }
        catch { healthy = false; Status = "The mannequin journal is unreadable. It was not overwritten."; }
        nextPoll = Environment.TickCount64 + 10000;
    }
    private bool Available => !plugin.Workflow.Busy && plugin.Workflow.Run is not { Step: not CoordinatorStep.Finished }
        && !plugin.FuelQueue.HasUnfinishedRun && !plugin.Utilities.HasUnfinishedRun && !plugin.Fuel.Active
        && !plugin.Trader.IsRunning && plugin.Friends.Active == null && !plugin.Friends.HasPendingRequest;
    public void ResumeQueue() { if (!healthy) return; journal.Paused = false; Save(); nextPoll = 0; Status = "Waiting for queued listings."; }
    public void Stop()
    {
        try
        {
            if (registration != null) CancelRegistration();
            journal.Paused = true;
            if (Busy) Finish("attention", journal.SubmissionIssued ? "Stopped after listing submission. Inspect the mannequin; submission will not be repeated." : "Listing stopped before submission.");
            Save();
        }
        catch { PersistenceFailure(); }
    }
    public void CaptureDiagnostics()
    {
        login.CaptureDiagnosticSnapshot("Mannequin diagnostics requested");
        route.CaptureDiagnosticSnapshot("Mannequin diagnostics requested");
        Diagnostics = BuildDiagnosticSnapshot() + "\n--- Last stopped operation on this PC ---\n"
            + (string.IsNullOrEmpty(journal.LastStopDiagnostics) ? "None recorded.\n" : journal.LastStopDiagnostics)
            + "\n--- Recent mannequin trace on this PC ---\n" + string.Join("\n", listingTrace);
    }
    public void Update()
    {
        if (!healthy) return;
        try { Tick(); }
        catch (Exception ex)
        {
            if (registration != null)
            {
                try { CaptureDiagnostics(); } catch { }
                CancelRegistration(); Status = "Registration stopped: " + ex.Message; plugin.Record(Status); return;
            }
            try { Finish("attention", ex.Message); } catch { PersistenceFailure(); }
        }
    }
    private void Tick()
    {
        if (pending is { IsCompleted: true } task)
        {
            pending = null;
            try { task.GetAwaiter().GetResult()(); }
            catch (Exception ex)
            {
                if (registration != null) CancelRegistration();
                Status = ex.Message; nextPoll = Environment.TickCount64 + 15000;
                if (stage == Stage.Claim) { journal.Result = "attention"; journal.Detail = "Listing claim could not be confirmed. No game action was taken."; stage = Stage.Idle; Save(); }
            }
        }
        if (pending != null) return;
        if (registration != null) { UpdateRegistration(); return; }
        var now = Environment.TickCount64;
        if (stage == Stage.Idle)
        {
            if (now < nextPoll || plugin.Store.Publisher is not { } access) return;
            nextPoll = now + 15000;
            if (journal.Task is { } saved && journal.Result is { } result)
            {
                if (journal.Url != access.Url) { Status = "Reconnect the original store to publish the listing result."; return; }
                var claim = journal.Claim; var detail = journal.Detail;
                var paymentItem = result == "created" && journal.SelectedPayment is { } gear
                    ? new PaymentItem(gear.ItemId, gear.HighQuality, NativeMannequin.ItemName(gear.ItemId)) : null;
                pending = Work(async () => { await api.Send<JsonElement>(access, HttpMethod.Put, $"v1/billing/listings/{saved.Id:D}", new { state = result, detail, claimId = claim, paymentItem }, lifetime.Token); return () => { journal.Task = null; journal.Result = null; Save(); Status = detail; plugin.Billing.Refresh(); }; });
                return;
            }
            if (journal.Paused || !Available) return;
            pending = Work(async () =>
            {
                var tasks = await api.Send<InvoiceListing[]>(access, HttpMethod.Get, "v1/billing/listings?poll=1", null, lifetime.Token);
                return () =>
                {
                    if (journal.Paused || !Available || plugin.Store.Publisher != access) return;
                    var selected = tasks.Where(t => t.State == "queued" && t.Profile.PeerId == plugin.Config.Workflow.PeerId).OrderBy(t => t.CreatedAt).FirstOrDefault();
                    if (selected == null) return;
                    journal.Task = selected; journal.Url = access.Url; journal.Claim = Guid.NewGuid(); journal.SubmissionIssued = journal.ApplyIssued = false; journal.Result = null; journal.Detail = "";
                    journal.SelectedPayment = null; journal.SelectedSlot = null; paymentCandidates = []; paymentSlotIndex = 0;
                    Save(); Set(Stage.Claim, "Claiming mannequin listing…");
                    pending = Work(async () => { await api.Send<JsonElement>(access, HttpMethod.Put, $"v1/billing/listings/{selected.Id:D}", new { state = "active", detail = "Assigned PC preparing listing.", claimId = journal.Claim }, lifetime.Token); return () => { if (journal.Paused) Finish("attention", "Stopped before travel."); else Set(Stage.Settle, "Waiting for AutoRetainer to finish its current action…"); }; });
                };
            });
            return;
        }
        if (now < actionAfter) return;
        actionAfter = now + 250;
        if (now - stageStarted > (stage is Stage.Travel or Stage.Login or Stage.Settle ? 600000 : 90000)) throw new TimeoutException($"Mannequin listing timed out during {stage}. Use Copy mannequin diagnostics.");
        var p = journal.SelectedPayment ?? journal.Task!.Profile;
        if (stage == Stage.Settle)
        {
            if (!plugin.AutoRetainer.TryDisableMultiMode(out var error)) { Status = error; return; }
            if (plugin.AutoRetainer.GetStatus().Busy != false) return;
            if (!plugin.Config.Characters.Any(c => c.ContentId.ToString() == p.CharacterId && c.Name == p.CharacterName && c.World == p.World)) throw new InvalidOperationException("The listing character is no longer in this PC's AutoRetainer roster.");
            if (!login.Execute(new() { Kind = GameOperationKind.Login, CharacterId = ulong.Parse(p.CharacterId), CharacterName = p.CharacterName, World = p.World })) return;
            Set(Stage.Login, $"Logging in {p.CharacterName}@{p.World}…"); return;
        }
        if (stage == Stage.Login)
        {
            login.Update(); if (!login.TryTakeResult(out var result)) { Status = login.Status; return; }
            if (!result.Success) throw new InvalidOperationException(result.Error);
            paymentCandidates = NativeMannequin.PaymentCandidates(p);
            TraceListing($"Payment search patterns={p.PaymentPatterns ?? "exact item"}; eligible carried items={paymentCandidates.Length}; HQ={p.HighQuality}");
            if (paymentCandidates.Length == 0) throw new InvalidOperationException("No matching tradable payment equipment is available in this character's inventory or Armoury Chest.");
            if (!route.Start(new FuelQueueEntry { CharacterId = ulong.Parse(p.CharacterId), World = p.World, HouseAddress = p.HouseAddress, HouseName = p.Label }, out var error, plugin.Config.Characters, estateOnly: true)) throw new InvalidOperationException(error);
            Set(Stage.Travel, "Traveling to the mannequin's FC house…"); return;
        }
        if (stage == Stage.Travel)
        {
            route.Update(); Status = route.Status; if (route.Active) return;
            if (!route.Success) throw new InvalidOperationException(route.Error);
            Set(Stage.Approach, "Approaching the registered mannequin…"); return;
        }
        NativeMannequin.VerifyLocation(p);
        var mannequin = NativeMannequin.Find(p, requireTargetable: stage == Stage.Approach);
        if (mannequin == null) throw new InvalidOperationException("The registered mannequin was moved or could not be identified. Record it again.");
        if (stage == Stage.Approach)
        {
            if (Vector3.Distance(Plugin.ObjectTable.LocalPlayer!.Position, mannequin.Position) > 3)
            {
                if (navigationOwned) return;
                if (!Plugin.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc()) { Status = "Waiting for vnavmesh…"; return; }
                navigationOwned = Plugin.PluginInterface.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo").InvokeFunc(mannequin.Position, false);
                return;
            }
            StopNavigation(); target = mannequin.GameObjectId; NativeMannequin.Interact(mannequin); Set(Stage.Menu, "Opening mannequin sale settings…"); return;
        }
        if (stage == Stage.Reopen)
        {
            if (!mannequin.IsTargetable) return;
            NativeMannequin.Interact(mannequin); Set(Stage.VerifySaved, "Reopening settings to verify the saved listing…"); actionAfter = now + 750; return;
        }
        if (stage is not (Stage.Closing or Stage.CloseForVerification) && Plugin.TargetManager.Target?.GameObjectId != target) throw new InvalidOperationException("The mannequin target changed during listing.");
        if (stage is Stage.Menu or Stage.Closing or Stage.CloseForVerification or Stage.VerifySaved && NativeMannequin.HandleOpeningDialogue(mannequin, target, [p.RetainerName], plugin.Record))
        {
            actionAfter = now + 750;
            Status = "Continuing the mannequin dialogue…";
            return;
        }
        if (stage == Stage.Menu)
        {
            if (NativeMannequin.HasRetainer(p.RetainerName)) { Set(Stage.Slot, "Selecting an empty equipment slot…"); return; }
            if (NativeMannequin.OpenSettings()) actionAfter = now + 1000;
        }
        else if (stage == Stage.Slot)
        {
            if (!NativeMannequin.HasRetainer(p.RetainerName)) throw new InvalidOperationException("Mannequin retainer assignment does not match its profile.");
            if (NativeMannequin.EquipmentPickerOpen) return;
            while (paymentSlotIndex < MannequinEquipmentSlots.Ordered.Length)
            {
                var binding = MannequinEquipmentSlots.Ordered[paymentSlotIndex];
                if (!paymentCandidates.Any(c => NativeMannequin.FitsSlot(c, binding)) || !NativeMannequin.EmptySlot(binding)) { paymentSlotIndex++; continue; }
                if (NativeMannequin.OpenSlot(p, binding))
                {
                    journal.SelectedSlot = binding; Save();
                    TraceListing($"Opened empty payment slot node={binding.Node}; click={binding.ClickParameter}");
                    Set(Stage.Gear, "Checking usable payment equipment in this slot…"); actionAfter = now + 750;
                }
                return;
            }
            throw new InvalidOperationException("No empty mannequin slot has a usable matching payment item. Existing equipment was left untouched.");
        }
        else if (stage == Stage.Gear)
        {
            var candidates = paymentCandidates.Where(c => NativeMannequin.FitsSlot(c, journal.SelectedSlot!.Value)).ToArray();
            var counts = candidates.ToDictionary(c => c.ItemId, NativeMannequin.PaymentCount);
            if (!NativeMannequin.ChoosePaymentGear(candidates, out var selected)) return;
            if (selected == null) { paymentSlotIndex++; Set(Stage.Slot, "Checking the next open equipment slot…"); actionAfter = now + 500; return; }
            journal.SelectedPayment = selected; before = counts[selected.ItemId]; Save();
            TraceListing($"Selected payment item={selected.ItemId}; name={NativeMannequin.ItemName(selected.ItemId)}; HQ={selected.HighQuality}; slot={journal.SelectedSlot}; countBefore={before}");
            Set(Stage.Price, "Setting the invoice amount…");
        }
        else if (stage == Stage.Price) { if (NativeMannequin.PreparePrice(p, checked((int)journal.Task!.Amount))) Set(Stage.Submit, "Verifying listing price…"); }
        else if (stage == Stage.Submit)
        {
            if (before == 0) throw new InvalidOperationException("The payment item is no longer carried.");
            journal.SubmissionIssued = true; Save(); // Persist before any command that can create a listing.
            var submitted = NativeMannequin.ConfirmPrice(p, checked((int)journal.Task!.Amount));
            if (!submitted) throw new InvalidOperationException("Could not submit the verified price dialog. Inspect the mannequin before retrying.");
            Set(Stage.Verify, "Checking the staged payment item and price…");
        }
        else if (stage == Stage.Verify && NativeMannequin.HasListing(p, journal.Task!.Amount, journal.SelectedSlot))
            Set(Stage.Apply, "Applying the mannequin sale settings…");
        else if (stage == Stage.Apply)
        {
            if (journal.ApplyIssued) throw new InvalidOperationException("Apply was already issued; inspect the mannequin before retrying.");
            journal.ApplyIssued = true; Save();
            if (!NativeMannequin.ApplySettings(p, journal.Task!.Amount, journal.SelectedSlot)) throw new InvalidOperationException("Could not apply the verified mannequin settings. Inspect the mannequin before retrying.");
            Set(Stage.CloseForVerification, "Closing settings before checking the saved listing…"); actionAfter = now + 1500;
        }
        else if (stage == Stage.CloseForVerification && NativeMannequin.CloseCompletedListing(p))
            Set(Stage.Reopen, "Verifying that the listing was saved…");
        else if (stage == Stage.VerifySaved)
        {
            if (!NativeMannequin.SettingsOpen) { if (NativeMannequin.OpenSettings()) actionAfter = now + 750; return; }
            if (!NativeMannequin.HasRetainer(p.RetainerName)) throw new InvalidOperationException("The retainer changed while verifying the listing.");
            if (NativeMannequin.PaymentCount(p) + 1 != before || !NativeMannequin.HasListing(p, journal.Task!.Amount, journal.SelectedSlot)) return;
            journal.Result = "created"; journal.Detail = $"Listed {NativeMannequin.ItemName(p.ItemId)}{(p.HighQuality ? " HQ" : "")} for {journal.Task.Amount:N0} gil. Payment is not monitored."; Save();
            Set(Stage.Closing, "Listing verified; closing mannequin settings…");
        }
        else if (stage == Stage.Closing && NativeMannequin.CloseCompletedListing(p))
        { Finish("created", journal.Detail); if (journal.EnableAutoRetainerAfter && !journal.Paused) plugin.CompletionHandoff.Request("mannequin listing"); }
    }
    private static Task<Action> Work(Func<Task<Action>> action) => action();
    private void Set(Stage value, string text) { TraceListing($"stage {stage} -> {value}; {text}"); stage = value; stageStarted = Environment.TickCount64; Status = text; }
    private void Save()
    {
        if (!healthy || !file.TrySave(JsonSerializer.Serialize(journal), out var error))
        { healthy = false; throw new IOException("Could not save the mannequin journal. Listing automation has stopped."); }
    }
    private void StopNavigation()
    {
        if (!navigationOwned) return;
        Plugin.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction(); navigationOwned = false;
    }
    private void Finish(string result, string detail)
    {
        TraceListing($"stopping stage={stage}; result={result}; detail={detail}");
        try { journal.LastStopDiagnostics = $"Result: {result}; {detail}\n" + BuildDiagnosticSnapshot(); } catch { }
        login.Stop(); route.Stop(); StopNavigation(); stage = Stage.Idle; Status = detail;
        if (journal.Task != null) { if (journal.Result != "created") { journal.Result = result; journal.Detail = detail.Length > 490 ? detail[..490] : detail; } Save(); }
        nextPoll = 0;
        // Keep menus open for inspection on errors. Never resume AR into an unresolved listing UI.
    }
    private void PersistenceFailure()
    {
        healthy = false; stage = Stage.Idle;
        try { login.Stop(); route.Stop(); StopNavigation(); } catch { }
        Status = "Mannequin listing stopped because its journal could not be saved. Inspect the mannequin before reloading.";
    }
    public void Dispose() { lifetime.Cancel(); login.Shutdown(); route.Shutdown(); api.Dispose(); lifetime.Dispose(); }
}
