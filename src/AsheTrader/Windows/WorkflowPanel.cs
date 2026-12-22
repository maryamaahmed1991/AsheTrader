using System.Globalization;
using System.Numerics;
using AsheTrader.Core;
using AsheTrader.Core.Jobs;
using AsheTrader.Core.Ui;
using AsheTrader.Workflow;
using AsheTrader.Workflow.Native;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

/// <summary>Setup and controls for the paired transfer workflow. Game actions are queued.</summary>
public sealed partial class WorkflowPanel(Plugin plugin)
{
    private Guid selectedJob;
    private int selectedItemIndex;
    private int page;
    private bool? coordinatorRole;
    private string itemSearch = string.Empty;
    private string providerSearch = string.Empty;
    private int providerFilter;
    private int providerPage;
    private long providerRosterAfter;
    private (Guid PeerId, CharacterProfile Character)[] providerRoster = [];
    private string activitySearch = "";
    private int connectionSection = plugin.Config.Ui.ConnectionSection;
    private ulong storageCharacter;
    private string storageSearch = "";
    private int assignmentPage;
    private static readonly string[] ConnectionSections = ["Pairing", "Plugins & roster", "Storage", "Advanced"];
    private bool confirmDeleteJob;
    private bool revealKey;
    private string dependencies = "Dependency state has not been checked on this PC.";
    private string dependencySummary = "Required plugins have not been checked on this PC yet.";
    private string notice = string.Empty;
    private string? diagnosticsToCopy;
    private int diagnosticCopyPending;
    private readonly TransferProgressCache progress = new();
    private readonly TradeItemPicker jobPicker = new();
    private readonly Dictionary<ulong, (Guid PeerId, CharacterProfile Character)> charactersById = [];
    private (Guid PeerId, CharacterProfile Character)[]? frameRoster;
    // AllCharacters builds a redacted local snapshot. Reuse that same scope for
    // every label and control in this draw, including friend deliveries.
    private (Guid PeerId, CharacterProfile Character)[] FrameRoster
    {
        get
        {
            if (frameRoster != null) return frameRoster;
            frameRoster = Service.AllCharacters().ToArray();
            charactersById.Clear();
            foreach (var entry in frameRoster) charactersById.TryAdd(entry.Character.ContentId, entry);
            return frameRoster;
        }
    }
    private readonly Dictionary<string, string> amountInputs = [];
    private WorkflowService Service => plugin.Workflow;
    private WorkflowSettings Settings => plugin.Config.Workflow;
    private bool HasUnfinishedJob => Service.Run is { Step: not CoordinatorStep.Finished };
    private bool LocalActionRunning => Service.Busy || plugin.Trader.IsRunning || (plugin.Fuel.Active || (plugin.FuelQueue.HasUnfinishedRun || plugin.Utilities.HasUnfinishedRun));
    private bool EditingLocked => LocalActionRunning || HasUnfinishedJob;
    private bool ReadyConnection => Service.Connected && Service.RemoteRoster != null;
    private bool CoordinatorRole => HasUnfinishedJob || (Service.PairingEnabled ? Service.IsHost
        : Service.HasHostedDeviceLink ? Settings.RememberedHost == true : coordinatorRole ?? Settings.RememberedHost ?? !Settings.AllowRemoteControl);
    private IEnumerable<PendingCommand> PendingStorage => Service.Run is { Paused: true, Step: not CoordinatorStep.Finished, TradeOperationId: null } run
        ? run.Pending.Where(pending => StorageReconciliation.IsStorage(pending.Command)) : [];
    private bool NeedsStorageRecovery => PendingStorage.Any(pending => pending.Response is { Ambiguous: true });
    private bool NeedsTradeRecovery => Service.Run is { Paused: true, Step: not CoordinatorStep.Finished, TradeOperationId: not null };
    private SavedTransferJob? SelectedJob => Settings.Jobs.FirstOrDefault(x => x.Definition.Id == selectedJob) ?? Settings.Jobs.FirstOrDefault();

    public int Draw(int pageIndex)
    {
        frameRoster = null;
        page = Math.Clamp(pageIndex, 0, 3);
        if (Interlocked.Exchange(ref diagnosticsToCopy, null) is { } report)
        {
            ImGui.SetClipboardText(report);
            notice = "Diagnostics copied for this PC. Include the report when reporting the issue; also copy the other PC's report if it was running the stuck operation.";
        }
        ImGui.PushID("AsheWorkflowPanel");
        if (LocalActionRunning || HasUnfinishedJob || Service.HasQueuedTransfer || Service.WaitingForPeer)
        {
            if (TraderStyle.BeginCard("RunControls"))
            {
                TraderStyle.Badge(Service.Run is { Paused: true } ? "PAUSED" : "IN PROGRESS",
                    Service.Run is { Paused: true } ? UiTone.Warning : TraderStyle.Accent);
                UiTone.Status(Service.Status);
                DrawRunControls();
            }
            TraderStyle.EndCard();
        }
        if (ImGui.BeginChild(page switch { 0 => "ConnectionPage", 1 => "JobPage", 2 => "ReviewPage", _ => "ActivityPage" }, new Vector2(0, 0)))
        {
            if (notice.Length > 0)
            {
                if (TraderStyle.BeginCard("Notice"))
                {
                    UiTone.Status(notice);
                    if (TraderStyle.SmallAction("Dismiss")) notice = string.Empty;
                }
                TraderStyle.EndCard();
            }
            if (!CoordinatorRole && page is 1 or 2)
            {
                TraderStyle.Section("Your other PC manages the jobs", "This PC follows the coordinator. Open Jobs on that PC to edit recipient assignments or start a transfer.");
                if (TraderStyle.PrimaryButton("View this PC's activity")) page = 3;
            }
            else
                switch (page)
                {
                    case 0: DrawPairing(); break;
                    case 1: DrawJobs(); break;
                    case 2: DrawReview(); break;
                    default:
                        TraderStyle.Guide("Transfer activity", "Live progress, completed deliveries and recovery details.");
                        DrawDiagnosticsControls();
                        DrawTradeRecovery(); DrawStorageRecovery();
                        if (TraderStyle.BeginCard("RunProgress")) DrawProgress();
                        TraderStyle.EndCard();
                        if (TraderStyle.BeginCard("RecentActivity")) DrawActivityLog();
                        TraderStyle.EndCard();
                        break;
                }
        }
        ImGui.EndChild();
        ImGui.PopID();
        return page;
    }

    private void DrawRunControls()
    {
        if (Service.HasQueuedTransfer || Service.WaitingForPeer)
        {
            ImGui.TextWrapped(Service.WaitingForPeer ? "This run will start or reconcile when both trusted PCs are ready." : "Saved queued transfer. Press Start waiting to arm it for this session.");
            if (!Service.WaitingForPeer && TraderStyle.PrimaryButton("Start waiting")) plugin.QueueAction(Service.ResumeWhenReady);
            if (!Service.WaitingForPeer) TraderStyle.NextAction("Cancel waiting");
            if (TraderStyle.SecondaryButton("Cancel waiting")) plugin.QueueAction(Service.CancelWaitingTransfer);
        }
        if (Service.Busy)
        {
            if (TraderStyle.SecondaryButton("Pause workflow"))
                plugin.QueueAction(() => Service.Pause("Paused by user.", attention: false));
        }
        if (Service.Run is { Paused: true, Step: not CoordinatorStep.Finished })
        {
            ImGui.BeginDisabled(!Service.IsHost || (!Service.Connected && !Service.CanQueueTransfer) || LocalActionRunning);
            if (TraderStyle.PrimaryButton(Service.Connected ? "Resume / tally inventories" : "Resume when PC is ready"))
                plugin.QueueAction(Service.ResumeWhenReady);
            ImGui.EndDisabled();
            TraderStyle.Tooltip("Resume reconciles current inventory and continues the remaining work.");
        }
        if (Service.Run is { Step: not CoordinatorStep.Finished })
        {
            TraderStyle.NextAction("End job");
            if (TraderStyle.ConfirmButton("EndTransfer", "End job", "End this transfer?", "Cancel all remaining work on both clients. Confirmed deliveries and uncertain outcomes stay in history. No reconciliation or remaining delivery is required to end it.", "End job")) plugin.QueueAction(Service.EndPausedJob);
        }
    }

    private void DrawPairing()
    {
        if (ConnectionWizardVisible) { DrawConnectionWizard(); return; }
        TraderStyle.Guide("Your game clients, connected", "Pair once. Build jobs on the coordinator and let both accounts work together.");
        if (TraderStyle.Tabs("ConnectionSections", ConnectionSections, ref connectionSection))
        { plugin.Config.Ui.ConnectionSection = connectionSection; plugin.Save(); }
        if (connectionSection == 1) { DrawConnectionReadiness(); return; }
        if (connectionSection == 2) { DrawStorage(); return; }
        if (connectionSection == 3) { DrawConnectionAdvanced(CoordinatorRole); return; }
        DrawClientLocation();
        var coordinator = CoordinatorRole;
        if (!Settings.SameComputer || Service.HasTrustedPeer || Service.HasHostedDeviceLink) DrawTrustedDevices();
        if (Settings.SameComputer) DrawLocalPairing();
        coordinator = CoordinatorRole;
        if (TraderStyle.BeginCard("ConnectionOverview"))
        {
            TraderStyle.Badge(ReadyConnection ? "CONNECTED" : Service.PairingEnabled ? "WAITING FOR PEER" : "NOT CONNECTED", ReadyConnection ? UiTone.Good : UiTone.Warning);
            UiTone.Status(Service.ConnectionStatus);
            if (ImGui.BeginTable("PeerOverview", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                ImGui.TextColored(TraderStyle.Text, Settings.SameComputer ? "THIS INSTANCE" : "THIS PC");
                TraderStyle.Metric(UiIcon.Clients,Settings.PeerName,$"{plugin.Config.Characters.Count} characters · {(coordinator ? "Coordinator" : "Worker")}");
                ImGui.TableNextColumn();
                ImGui.TextColored(TraderStyle.Text, Settings.SameComputer ? "PAIRED INSTANCE" : "PAIRED PC");
                TraderStyle.Metric(UiIcon.Clients,Service.RemoteRoster?.Name ?? "Not connected",Service.RemoteRoster is { } remote ? $"{remote.Characters.Count} characters · Control {(remote.ControlEnabled ? "enabled" : "disabled")}" : "Connect with the same pairing key");
                if (!Service.Connected && Service.RemoteRoster != null) ImGui.TextDisabled("Saved roster · PC offline");
                ImGui.EndTable();
            }
            if (ReadyConnection)
            {
                if (coordinator && TraderStyle.PrimaryButton("Set up recipients & items")) page = 1;
                if (!coordinator && TraderStyle.PrimaryButton("View activity")) page = 3;
                ImGui.SameLine();
                ImGui.BeginDisabled(LocalActionRunning);
                if (TraderStyle.SecondaryButton("Refresh characters")) plugin.QueueAction(Service.RefreshRosters);
                ImGui.EndDisabled();
            }
            if (!coordinator)
            {
                var allow = Settings.AllowRemoteControl;
                if (ImGui.Checkbox("Allow the coordinator to run jobs on this client", ref allow))
                {
                    Settings.AllowRemoteControl = allow; plugin.Save();
                    var enabled = allow;
                    plugin.QueueAction(() =>
                    {
                        if (!enabled) Service.Pause("Paired workflow control was disabled on this PC.");
                        Service.RefreshRosters();
                    });
                }
                UiTone.Wrapped(Settings.AllowRemoteControl ? UiTone.Good : UiTone.Warning, Settings.AllowRemoteControl
                    ? "Ready to receive character changes, travel and trades from the coordinator."
                    : "Enable control here before starting a job on your other PC.");
            }
        }
        TraderStyle.EndCard();
        if (!Settings.SameComputer && !Service.HasHostedDeviceLink && ImGui.CollapsingHeader("Manual LAN pairing (advanced)"))
        {
            if (TraderStyle.BeginCard("PairingSettings"))
            {
                if (ImGui.CollapsingHeader(ReadyConnection ? "Pairing & connection settings" : "Connect this PC", ReadyConnection ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.DefaultOpen))
                {
                    ImGui.BeginDisabled(Service.PairingEnabled || EditingLocked);
                    if (ImGui.RadioButton("Coordinator · I create jobs here", coordinator)) coordinatorRole = true;
                    if (ImGui.RadioButton("Worker · follow my other PC", !coordinator)) coordinatorRole = false;
                    ImGui.EndDisabled();
                    coordinator = CoordinatorRole;
                    if (HasUnfinishedJob) UiTone.Wrapped(UiTone.Warning, "A saved coordinator job is unfinished. Reconnect as coordinator to resume it.");
                    ImGui.Separator();
                    var changed = false;
                    ImGui.BeginDisabled(Service.PairingEnabled || LocalActionRunning);
                    var name = Settings.PeerName;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputTextWithHint("##PeerName", "Name this PC", ref name, 80)) { Settings.PeerName = name; changed = true; }
                    ImGui.BeginDisabled(HasUnfinishedJob);
                    var key = Settings.PairingKey;
                    ImGui.TextUnformatted(coordinator ? "Shared pairing key" : "Pairing key from the coordinator");
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputText("##PairingKey", ref key, 128, revealKey ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password))
                    { Settings.PairingKey = key.Trim(); changed = true; }
                    if (coordinator && TraderStyle.SecondaryButton(Settings.PairingKey.Length == 0 ? "Create pairing key" : "Replace pairing key"))
                    { Settings.PairingKey = WorkflowService.NewPairingKey(); changed = true; }
                    ImGui.EndDisabled(); ImGui.EndDisabled();
                    if (coordinator)
                    {
                        ImGui.BeginDisabled(Settings.PairingKey.Length == 0);
                        if (TraderStyle.SecondaryButton("Copy key for the other PC"))
                        { ImGui.SetClipboardText(Settings.PairingKey); notice = "Pairing key copied. Enter it once on your other PC; both PCs remember it."; }
                        ImGui.EndDisabled();
                    }
                    ImGui.Checkbox("Show pairing key", ref revealKey);
                    if (changed) plugin.Save();
                    if (!Service.PairingEnabled && coordinator)
                    {
                        ImGui.BeginDisabled(LocalActionRunning);
                        if (TraderStyle.PrimaryButton("Host for my other PC", new Vector2(-1, 0))) plugin.QueueAction(Service.Host);
                        ImGui.EndDisabled();
                        ImGui.TextWrapped("Hosting creates a key if needed. Copy it to your other PC, then use Find my coordinator there.");
                    }
                    if (!Service.PairingEnabled && !coordinator)
                    {
                        ImGui.BeginDisabled(LocalActionRunning || HasUnfinishedJob || Service.Discovering);
                        if (TraderStyle.PrimaryButton("Find my coordinator", new Vector2(-1, 0))) plugin.QueueAction(Service.StartDiscovery);
                        ImGui.EndDisabled();
                        if (Service.Discovering && TraderStyle.SecondaryButton("Stop search")) plugin.QueueAction(Service.StopDiscovery);
                        UiTone.Status(Service.DiscoveryStatus);
                        foreach (var candidate in Service.NearbyPeers)
                        {
                            ImGui.PushID($"{candidate.PeerId}/{candidate.Address}:{candidate.Port}");
                            var remembered = Settings.ExpectedRemotePeerId == candidate.PeerId;
                            var otherIdentity = Settings.ExpectedRemotePeerId.HasValue && !remembered;
                            ImGui.TextWrapped(candidate.Name + (remembered ? " · remembered PC" : otherIdentity ? " · different PC" : " · pairing key required"));
                            ImGui.BeginDisabled(LocalActionRunning || HasUnfinishedJob || Settings.PairingKey.Length == 0 || otherIdentity);
                            if (TraderStyle.SecondaryButton("Connect to this PC"))
                            {
                                var selected = candidate;
                                plugin.QueueAction(() => Service.ConnectDiscovered(selected));
                            }
                            ImGui.EndDisabled(); ImGui.PopID();
                        }
                    }
                    if (Service.PairingEnabled && TraderStyle.SecondaryButton("Disconnect PCs")) plugin.QueueAction(Service.Disconnect);
                    ImGui.TextWrapped("Automatic discovery works on the same local network. Keep the coordinator hosting while the other PC connects.");
                }
            }
            TraderStyle.EndCard();
        }
    }

    private void DrawConnectionReadiness()
    {
        if (TraderStyle.BeginCard("Readiness"))
        {
            TraderStyle.Guide("Characters & integrations", "Characters come from AutoRetainer on each PC. Refresh after adding an alt.");
            UiTone.Status(Service.RosterStatus);
            ImGui.BeginDisabled(LocalActionRunning);
            if (TraderStyle.SecondaryButton("Refresh both rosters")) plugin.QueueAction(Service.RefreshRosters);
            ImGui.EndDisabled();
            if (ImGui.CollapsingHeader("Known characters"))
                foreach (var entry in FrameRoster) ImGui.TextWrapped($"{CharacterName(entry.Character)} · {PeerName(entry.PeerId)}");
            if (TraderStyle.SecondaryButton("Check required plugins")) plugin.QueueAction(CheckDependencies);
            UiTone.Status(dependencySummary);
            ImGui.TextWrapped("Check each PC. Keep AutoRetainer enabled, pause its multi mode, and let pending tasks finish.");
        }
        TraderStyle.EndCard();
    }
    private void DrawConnectionAdvanced(bool coordinator)
    {
        var manualChanged = false;
        ImGui.BeginDisabled(Service.PairingEnabled || LocalActionRunning);
        if (coordinator)
        {
            var addresses = Service.LocalAddresses;
            var selected = addresses.FirstOrDefault(x => x.Address.ToString() == Settings.BindAddress);
            if (ImGui.BeginCombo("Network adapter", selected?.Label ?? "Automatic"))
            {
                if (ImGui.Selectable("Automatic", string.IsNullOrWhiteSpace(Settings.BindAddress))) { Settings.BindAddress = ""; manualChanged = true; }
                foreach (var address in addresses)
                    if (ImGui.Selectable($"{address.Label} — {address.Address}##{address.Address}", address.Address.ToString() == Settings.BindAddress))
                    { Settings.BindAddress = address.Address.ToString(); manualChanged = true; }
                ImGui.EndCombo();
            }
            var bind = Settings.BindAddress;
            if (ImGui.InputText("Coordinator LAN address", ref bind, 64)) { Settings.BindAddress = bind.Trim(); manualChanged = true; }
        }
        else
        {
            var connect = Settings.ConnectAddress;
            if (ImGui.InputText("Coordinator LAN address", ref connect, 64)) { Settings.ConnectAddress = connect.Trim(); manualChanged = true; }
        }
        var port = Settings.Port;
        if (ImGui.InputInt("Port", ref port)) { Settings.Port = Math.Clamp(port, 1, ushort.MaxValue); manualChanged = true; }
        ImGui.EndDisabled();
        if (manualChanged) plugin.Save();
        if (!coordinator)
        {
            ImGui.BeginDisabled(Service.PairingEnabled || LocalActionRunning || HasUnfinishedJob || Settings.PairingKey.Length == 0 || string.IsNullOrWhiteSpace(Settings.ConnectAddress));
            if (TraderStyle.ActionButton("Connect using manual address")) plugin.QueueAction(Service.Connect);
            ImGui.EndDisabled();
        }
        if (Settings.ExpectedRemotePeerId.HasValue)
        {
            ImGui.TextWrapped("Your paired PC's identity is remembered. Disconnect both PCs before replacing it.");
            ImGui.BeginDisabled(Service.PairingEnabled || EditingLocked);
            if (TraderStyle.ActionButton("Forget paired PC"))
            {
                plugin.QueueAction(Service.ForgetTrustedPc);
            }
            ImGui.EndDisabled();
        }
        ImGui.Separator();
        ImGui.TextWrapped("Both PCs need AutoRetainer for character changes, Lifestream for travel and inn access, and vnavmesh for walking. Pause AutoRetainer's multi mode before running a job.");
        if (TraderStyle.ActionButton("Check plugins on this PC")) plugin.QueueAction(CheckDependencies);
        UiTone.Status(dependencies);
        ImGui.TextWrapped("This check covers this PC only. Check plugins on the other PC as well.");
    }
    private int jobSetupStep;
    private static readonly string[] JobSetupSteps = ["1. Recipients & items", "2. Providers", "3. Meeting & options"];

    private void DrawJobs()
    {
        TraderStyle.Guide("Build your delivery plan", "Choose a recipient, then assign only the items that character should receive.");
        var job = SelectedJob;
        if (job != null) selectedJob = job.Definition.Id;
        var jobPickerWide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(450);
        ImGui.SetNextItemWidth(jobPickerWide ? ImGui.GetContentRegionAvail().X - TraderStyle.Px(155) : -1);
        if (ImGui.BeginCombo("##SavedJob", job?.Definition.Name ?? "Choose a saved job"))
        {
            foreach (var candidate in Settings.Jobs)
                if (ImGui.Selectable($"{candidate.Definition.Name}##{candidate.Definition.Id}", candidate.Definition.Id == selectedJob))
                {
                    selectedJob = candidate.Definition.Id; selectedItemIndex = 0; itemSearch = "";
                    confirmDeleteJob = false; job = candidate;
                }
            ImGui.EndCombo();
        }
        if (jobPickerWide) ImGui.SameLine();
        ImGui.BeginDisabled(EditingLocked);
        if (TraderStyle.SecondaryButton("+ New job", new Vector2(130, 0)))
        {
            job = new SavedTransferJob { Definition = new TransferJobDefinition { Name = $"Transfer job {Settings.Jobs.Count + 1}", QuantityMode = JobQuantityMode.DeliverAmount } };
            Settings.Jobs.Add(job); selectedJob = job.Definition.Id; selectedItemIndex = 0; jobSetupStep = 0;
            itemSearch = ""; confirmDeleteJob = false; plugin.Save();
        }
        ImGui.EndDisabled();
        ImGui.Spacing();
        if (EditingLocked) UiTone.Wrapped(UiTone.Warning, "This setup is read-only while a job is unfinished. Resume it from Activity, or end it before editing.");
        if (job == null)
        {
            ImGui.TextWrapped("No saved jobs. Choose + New job above to get started.");
            return;
        }
        var name = job.Definition.Name;
        TraderStyle.FieldLabel("Job name");
        ImGui.BeginDisabled(EditingLocked);
        if (ImGui.InputText("##JobTitle", ref name, 100)) { job.Definition.Name = name; plugin.Save(); }
        ImGui.EndDisabled();
        TraderStyle.Steps("JobSetupSteps", JobSetupSteps, ref jobSetupStep);
        ImGui.BeginDisabled(EditingLocked);
        if (jobSetupStep == 0) DrawRecipientSetup(job);
        var changed = false;
        if (jobSetupStep == 1)
        {
            if (TraderStyle.BeginCard("SourcesAndOrder"))
            {
                TraderStyle.Guide("Providers & item priority", "Characters collect their assigned items together. Each item can use a different set of providers.");
                var lines = job.ItemDefinitions.ToArray();
                selectedItemIndex = Math.Clamp(selectedItemIndex, 0, lines.Length - 1);
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##ProviderItem", $"{selectedItemIndex + 1}. {ItemLabel(lines[selectedItemIndex])}"))
                {
                    for (var index = 0; index < lines.Length; index++)
                        if (ImGui.Selectable($"{index + 1}. {ItemLabel(lines[index])}##{lines[index].Id}", index == selectedItemIndex))
                            selectedItemIndex = index;
                    ImGui.EndCombo();
                }
                var definition = lines[selectedItemIndex];
                ImGui.PushID(definition.Id.ToString());
                ImGui.TextWrapped($"{definition.Sources.Count} providers selected for {ItemLabel(definition)}");
                DrawProviderSelection(definition, ref changed);
                if (ImGui.CollapsingHeader("Item priority when space is limited"))
                {
                    for (var index = 0; index < lines.Length; index++)
                    {
                        ImGui.PushID($"order{lines[index].Id}");
                        ImGui.BeginDisabled(index == 0);
                        var moveUp = TraderStyle.SmallAction("Earlier");
                        ImGui.EndDisabled();
                        TraderStyle.NextAction("Later");
                        ImGui.BeginDisabled(index == lines.Length - 1);
                        var moveDown = TraderStyle.SmallAction("Later");
                        ImGui.EndDisabled();
                        TraderStyle.NextAction(180);
                        ImGui.TextWrapped($"{index + 1}. {ItemLabel(lines[index])}");
                        ImGui.PopID();
                        if (!moveUp && !moveDown) continue;
                        RecipientAssignments.MoveItem(job, lines[index].Id, moveUp ? -1 : 1);
                        selectedJob = job.Definition.Id;
                        selectedItemIndex = Array.IndexOf(job.ItemDefinitions.ToArray(), definition);
                        changed = true;
                        break;
                    }
                }
                ImGui.PopID();
            }
            TraderStyle.EndCard();
        }
        if (jobSetupStep == 2)
        {
            if (TraderStyle.BeginCard("MeetingPoint"))
            {
                TraderStyle.Guide("Meeting point", "One outdoor location. The best world is chosen automatically for each delivery.");
                if (job.Meeting.TerritoryId != 0) DrawLocation(job.Meeting, worldIndependent: true);
                else UiTone.Wrapped(UiTone.Warning, "Record a meeting point before starting your first transfer.");
                if (TraderStyle.SecondaryButton(job.Meeting.TerritoryId == 0 ? "Record my current location" : "Replace with my current location"))
                {
                    var jobId = job.Definition.Id;
                    plugin.QueueAction(() => CaptureMeeting(jobId));
                }
                if (job.Meeting.TerritoryId != 0 && ImGui.CollapsingHeader("Arrival aetheryte"))
                {
                    var choices = Plugin.DataManager.GetExcelSheet<Aetheryte>().Where(x => x.IsAetheryte && x.Territory.RowId == job.Meeting.TerritoryId).ToArray();
                    if (ImGui.BeginCombo("##ArrivalAetheryte", AetheryteName(job.Meeting.AetheryteId)))
                    {
                        foreach (var aetheryte in choices)
                            if (ImGui.Selectable(AetheryteName(aetheryte.RowId), job.Meeting.AetheryteId == aetheryte.RowId))
                            { job.Meeting.AetheryteId = aetheryte.RowId; changed = true; }
                        ImGui.EndCombo();
                    }
                    if (choices.Length == 0) UiTone.Wrapped(UiTone.Warning, "Choose an outdoor territory with a main aetheryte.");
                }
            }
            TraderStyle.EndCard();
            if (ImGui.CollapsingHeader("Job settings"))
            {
                if (!confirmDeleteJob)
                {
                    if (TraderStyle.DangerButton("Delete this saved setup")) confirmDeleteJob = true;
                }
                else
                {
                    UiTone.Wrapped(UiTone.Warning, "Delete this setup? Completed transfer history is kept separately.");
                    if (TraderStyle.DangerButton("Delete setup"))
                    {
                        Settings.Jobs.Remove(job); selectedJob = Guid.Empty; selectedItemIndex = 0;
                        confirmDeleteJob = false; plugin.Save();
                    }
                    TraderStyle.NextAction("Keep setup");
                    if (TraderStyle.SecondaryButton("Keep setup")) confirmDeleteJob = false;
                }
            }
        }
        ImGui.EndDisabled();
        if (changed) plugin.Save();
        if (jobSetupStep == 2 && ImGui.CollapsingHeader("Retainer destinations on this PC")) DrawStorage();
        if (jobSetupStep == 1 && ImGui.CollapsingHeader("How automatic relays work")) DrawAutomaticRelayInfo();
        ImGui.Spacing();
        if (jobSetupStep > 0 && TraderStyle.SecondaryButton("Back")) jobSetupStep--;
        if (jobSetupStep > 0) TraderStyle.NextAction(250);
        if (jobSetupStep < 2 && TraderStyle.PrimaryButton(jobSetupStep == 0 ? "Next: providers" : "Next: meeting & options")) jobSetupStep++;
        if (jobSetupStep == 2 && TraderStyle.PrimaryButton("Review & run")) page = 2;
    }

    private void DrawProviderSelection(TransferJobDefinition definition, ref bool changed)
    {
        if (Environment.TickCount64 >= providerRosterAfter)
        {
            providerRoster = FrameRoster.OrderBy(x => x.Character.World).ThenBy(x => x.Character.Name).ToArray();
            providerRosterAfter = Environment.TickCount64 + 1000;
        }
        var roster = providerRoster;
        var selectedIds = definition.Sources.ToHashSet();
        if (TraderStyle.SearchField("##ProviderSearch", "Find a character, world or client…", ref providerSearch)) providerPage = 0;
        ImGui.SetNextItemWidth(TraderStyle.Px(190));
        if (ImGui.Combo("##ProviderScope", ref providerFilter, "All characters\0Selected only\0Not selected\0")) providerPage = 0;
        var matches = roster.Where(x => (CharacterName(x.Character) + " " + PeerName(x.PeerId)).Contains(providerSearch, StringComparison.OrdinalIgnoreCase)
            && (providerFilter == 0 || selectedIds.Contains(x.Character.ContentId) == (providerFilter == 1))).ToArray();
        if (TraderStyle.SmallAction("Select matching"))
        { definition.Sources = definition.Sources.Concat(matches.Select(x => x.Character.ContentId)).Distinct().ToList(); changed = true; }
        TraderStyle.NextAction("Clear matching");
        if (TraderStyle.SmallAction("Clear matching"))
        { var ids = matches.Select(x => x.Character.ContentId).ToHashSet(); definition.Sources.RemoveAll(ids.Contains); changed = true; }
        TraderStyle.Tooltip("Affects only the filtered characters. Hidden selections are kept.");
        TraderStyle.NextAction(160); ImGui.TextDisabled($"{definition.Sources.Count} selected · {matches.Length} shown");
        TraderStyle.Pagination("Providers", matches.Length, 50, ref providerPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(620);
        if (matches.Length == 0) TraderStyle.EmptyState("No matching providers", roster.Length == 0 ? "Import characters in Connections and connect the other client." : "Clear the search or change the selection filter.");
        else if (ImGui.BeginTable("ProviderChoices", wide ? 3 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.ListHeight(140, 200, 420))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 2);
            if (wide) ImGui.TableSetupColumn("World");
            ImGui.TableSetupColumn("Client"); ImGui.TableHeadersRow();
            foreach (var entry in matches.Skip(providerPage * 50).Take(50))
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                var selected = definition.Sources.Contains(entry.Character.ContentId);
                if (ImGui.Checkbox($"{entry.Character.Name}##source{entry.PeerId}{entry.Character.ContentId}", ref selected))
                { if (selected) definition.Sources.Add(entry.Character.ContentId); else definition.Sources.Remove(entry.Character.ContentId); changed = true; }
                TraderStyle.Tooltip(CharacterName(entry.Character));
                if (wide) ImGui.TableNextColumn();
                ImGui.TextUnformatted(entry.Character.World);
                ImGui.TableNextColumn(); ImGui.TextWrapped(PeerName(entry.PeerId));
            }
            ImGui.EndTable();
        }
        foreach (var missing in definition.Sources.Where(id => roster.All(x => x.Character.ContentId != id)).ToArray())
        {
            UiTone.Wrapped(UiTone.Warning, $"{CharacterName(missing)} · not in the current roster");
            if (TraderStyle.SmallAction($"Remove##missing{missing}")) { definition.Sources.Remove(missing); changed = true; }
        }
        TraderStyle.HelpText("Stock sources", "Carried stock is used first, then retainers. Planning reads Allagan Tools without logging into every character.");
    }
    private void DrawAutomaticRelayInfo()
    {
        UiTone.Wrapped(UiTone.Info, "Automatic relays: no selection needed.");
        ImGui.TextWrapped("Same-account transfers use an alt on the other PC. Ashe's Trader estimates how many relay loads are needed from AutoRetainer's free slots, favors a useful home world, then checks the selected relay's capacity. Providers fill the relay before it delivers to the recipient.");
        if (ImGui.CollapsingHeader("View AutoRetainer relay candidates"))
        {
            foreach (var group in FrameRoster.GroupBy(x => x.PeerId))
            {
                ImGui.TextDisabled(PeerName(group.Key));
                foreach (var entry in group.OrderByDescending(x => x.Character.InventoryFreeSlots.HasValue)
                             .ThenByDescending(x => x.Character.InventoryFreeSlots).ThenBy(x => x.Character.ContentId))
                {
                    var free = entry.Character.InventoryFreeSlots;
                    UiTone.Wrapped(free is > 0 ? UiTone.Info : UiTone.Warning,
                        $"{CharacterName(entry.Character)}: {(free.HasValue ? $"{free:N0} cached free slots" : "AutoRetainer slot count unknown")}");
                }
            }
            ImGui.TextWrapped("Cached slot counts can be stale. Characters with unknown counts are not selected automatically; refresh characters on the Connection page after AutoRetainer updates an alt. Actual capacity is checked before cargo moves.");
        }
    }

    private static string ItemLabel(TransferJobDefinition definition) => definition.ItemId == 0
        ? "Choose an item" : ItemName(definition.ItemId) + (definition.HighQuality ? " HQ" : "");

    private void DrawReview()
    {
        var job = SelectedJob;
        if (job == null)
        {
            UiTone.Wrapped(TraderStyle.Muted, "Your delivery plan will appear here after you create a job.");
            if (TraderStyle.PrimaryButton("Create a transfer job")) page = 1;
            return;
        }
        var definitions = job.ItemDefinitions.ToArray();
        TraderStyle.Guide(job.Definition.Name, "Review the delivery assignments and readiness below before starting. The route preview uses cached stock and does not log in or travel.");
        TraderStyle.Metrics("ReviewTotals", UiIcon.Person, $"{definitions.SelectMany(x => x.Recipients).Select(x => x.CharacterId).Distinct().Count()}", "Recipients",
            UiIcon.Items, $"{definitions.Length}", "Items", UiIcon.Clients, $"{definitions.SelectMany(x => x.Sources).Distinct().Count()}", "Providers");

        var scanBlockers = GetScanBlockers(job);
        var transferBlockers = GetTransferBlockers(job);
        var ready = scanBlockers.Count == 0 && transferBlockers.Count == 0;
        if (TraderStyle.BeginSurface("LaunchChecklist"))
        {
            TraderStyle.Badge(ready ? "Ready to start" : "Setup incomplete", ready ? UiTone.Good : UiTone.Warning);
            if (!ready)
                foreach (var reason in scanBlockers.Concat(transferBlockers).Distinct()) UiTone.Wrapped(UiTone.Warning, reason);
            else
                ImGui.TextWrapped(Service.Connected ? "Both PCs are connected. You can pause at any time." : "Waits for your trusted PC to connect and allow coordinator control.");
            var enableAr = job.EnableAutoRetainerAfterCompletion;
            if (CompletionOption.Draw(ref enableAr, EditingLocked, true)) { job.EnableAutoRetainerAfterCompletion = enableAr; plugin.Save(); }
            CompletionOption.Status(plugin);
            ImGui.BeginDisabled(!ready);
            if (TraderStyle.PrimaryButton(Service.Connected ? "Start transfer" : "Start when other PC is ready", new Vector2(-1, 44)))
            {
                plugin.QueueAction(() => Service.StartWhenReady(job));
                page = 3;
            }
            ImGui.EndDisabled();
            if (TraderStyle.SecondaryButton("Edit recipients & items")) { page = 1; jobSetupStep = 0; }
            TraderStyle.HelpText("Inventory checks", "Inventory checks use Allagan Tools and never change characters. Missing data is reported as skipped; the available work continues.");
            if (ImGui.CollapsingHeader("Plugin readiness"))
            {
                if (TraderStyle.SecondaryButton("Check plugins on this PC")) plugin.QueueAction(CheckDependencies);
                UiTone.Status(dependencySummary);
                ImGui.TextWrapped("On both PCs, keep required plugins enabled, pause AutoRetainer multi mode and let its tasks finish. Close existing trade and retainer menus.");
            }
        }
        TraderStyle.EndSurface();
        TraderStyle.Section("Delivery assignments");
        DrawAssignmentSummary(definitions);
        ImGui.Spacing();
        DrawRunPreview(job, scanBlockers.Count == 0);
        ImGui.Spacing();
        if (TraderStyle.BeginCard("TravelSummary"))
        {
            TraderStyle.Guide("Travel & storage", "Providers stay on their home worlds. Recipients and relays collect from them.");
            DrawLocation(job.Meeting, worldIndependent: true);
            TraderStyle.HelpText("Relay deliveries", "Relay deliveries take place on the final recipient's home world, keeping repeated deposits local. Full relays deliver their load before collecting more.");
            if (ImGui.CollapsingHeader("Item & recipient priorities"))
            {
                ImGui.TextWrapped("Items share character visits and trade windows. This item order breaks ties when space is limited. Within each item, recipients fill in priority order; the remainder recipient takes stock left after earlier caps.");
                for (var itemIndex = 0; itemIndex < definitions.Length; itemIndex++)
                {
                    var definition = definitions[itemIndex];
                    ImGui.PushID(definition.Id.ToString());
                    ImGui.TextColored(TraderStyle.Text, $"{itemIndex + 1}. {ItemLabel(definition)} · {ModeName(definition.QuantityMode)}");
                    foreach (var recipient in definition.Recipients.Select((value, index) => (value, index)))
                        ImGui.TextWrapped($"{recipient.index + 1}. {CharacterName(recipient.value.CharacterId)} · {AssignmentAmount(definition, recipient.value)}");
                    if (ImGui.CollapsingHeader($"{definition.Sources.Count} providers"))
                        foreach (var id in definition.Sources) ImGui.TextWrapped(CharacterName(id));
                    ImGui.PopID();
                }
            }
            if (ImGui.CollapsingHeader("How the route is chosen"))
            {
                DrawAutomaticRelayInfo();
                ImGui.TextWrapped("Compatible item assignments share a character visit. Routes favor the current pair, then group destinations by DC and world. Recipient priority and full inventories may still require another visit. Enable DC travel in Lifestream on both PCs when needed.");
            }
        }
        TraderStyle.EndCard();
        if (ImGui.CollapsingHeader("Cached inventory preview"))
        {
            selectedItemIndex = Math.Clamp(selectedItemIndex, 0, definitions.Length - 1);
            if (ImGui.BeginCombo("Preview item", ItemLabel(definitions[selectedItemIndex])))
            {
                for (var index = 0; index < definitions.Length; index++)
                    if (ImGui.Selectable($"{index + 1}. {ItemLabel(definitions[index])}", selectedItemIndex == index)) selectedItemIndex = index;
                ImGui.EndCombo();
            }
            var definition = definitions[selectedItemIndex];
            ImGui.BeginDisabled(LocalActionRunning);
            if (TraderStyle.SecondaryButton("Read Allagan Tools hints"))
            {
                var item = definition.ItemId;
                var highQuality = definition.HighQuality;
                plugin.QueueAction(() => Service.RefreshInventoryHints(item, highQuality));
            }
            ImGui.EndDisabled();
            DrawHints();
        }
    }

    private void DrawAssignmentSummary(IReadOnlyList<TransferJobDefinition> definitions)
    {
        var recipients = definitions.SelectMany(x => x.Recipients).Select(x => x.CharacterId).Distinct().ToArray();
        if (recipients.Length == 0)
        {
            UiTone.Wrapped(UiTone.Warning, "No recipient assignments yet. Add a character and their items on the Jobs page.");
            return;
        }
        TraderStyle.Pagination("AssignmentPages", recipients.Length, 20, ref assignmentPage);
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(670);
        if (!ImGui.BeginTable("DeliveryAssignments", wide ? 4 : 2, TraderStyle.DataTable | ImGuiTableFlags.ScrollY, new(0, TraderStyle.Px(240)))) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Recipient", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Receives", ImGuiTableColumnFlags.WidthStretch, 1.0f);
        if (wide)
        {
            ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn("Priority", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(80));
        }
        ImGui.TableHeadersRow();
        foreach (var characterId in recipients.Skip(assignmentPage * 20).Take(20))
        {
            var first = true;
            foreach (var definition in definitions)
            {
                var rule = definition.Recipients.FirstOrDefault(x => x.CharacterId == characterId);
                if (rule == null) continue;
                ImGui.TableNextRow(); ImGui.TableNextColumn();
                if (first) UiTone.Wrapped(TraderStyle.Text, CharacterName(characterId));
                first = false;
                ImGui.TableNextColumn(); UiTone.Wrapped(TraderStyle.Accent, ItemLabel(definition));
                if (wide) ImGui.TableNextColumn();
                ImGui.TextWrapped(AssignmentAmount(definition, rule));
                if (wide) ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{(wide ? "" : "Priority ")}{definition.Recipients.IndexOf(rule) + 1} / {definition.Recipients.Count}");
            }
        }
        ImGui.EndTable();
        TraderStyle.HelpText("Recipient priority", "Priority is per item. Only the assignments shown above receive that item.");
    }

    private static string AssignmentAmount(TransferJobDefinition definition, RecipientRule rule) => definition.QuantityMode switch
    {
        JobQuantityMode.RestockToTotal => $"Stock to {rule.Quantity:N0}",
        JobQuantityMode.DeliverAmount => $"Send {rule.Quantity:N0}",
        _ => rule.Quantity.HasValue ? $"Up to {rule.Quantity:N0}" : "All remaining"
    };
    private List<string> GetScanBlockers(SavedTransferJob job)
    {
        var reasons = new List<string>();
        if (LocalActionRunning) reasons.Add("Pause the current action before starting another job.");
        if (HasUnfinishedJob) reasons.Add("Resume the saved job, or resolve and end it before starting a new one.");
        if (Service.HasQueuedTransfer) reasons.Add("Cancel or start the queued transfer before adding another.");
        if ((!Service.IsHost || !Service.Connected || Service.RemoteRoster == null) && !Service.CanQueueTransfer) reasons.Add("Pair this coordinator with your other PC on the Connection page.");
        if (Service.Connected && Service.RemoteRoster is not { ControlEnabled: true }) reasons.Add("Allow coordinator control on the other PC on the Connection page.");
        var definitions = job.ItemDefinitions.ToArray();
        if (definitions.Any(x => x.Id == Guid.Empty) || definitions.Select(x => x.Id).Distinct().Count() != definitions.Length)
            reasons.Add("This saved setup has missing or repeated item identities. Recreate its item lines in a new job before running.");
        for (var index = 0; index < definitions.Length; index++)
        {
            var definition = definitions[index];
            var label = $"Item {index + 1} ({ItemLabel(definition)})";
            if (definition.Sources.Count == 0) reasons.Add($"{label}: select at least one provider on the Jobs page.");
            if (definition.Recipients.Count == 0) reasons.Add($"{label}: add at least one recipient on the Jobs page.");
            if (HasInvalidAmounts(definition)) reasons.Add($"{label}: fix the highlighted quantity fields; use positive whole numbers.");
            var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(definition.ItemId);
            if (item == null || definition.ItemId == 0 || item.Value.IsUntradable) reasons.Add($"{label}: choose a tradable item on the Jobs page.");
            else if (definition.HighQuality && !item.Value.CanBeHq) reasons.Add($"{label}: this item has no HQ version. Turn off high quality.");
            if (definition.Sources.Count > 0 && definition.Recipients.Count > 0 && !HasInvalidAmounts(definition))
            {
                try
                {
                    // New runs select their relays automatically. Legacy template nominations are not requirements.
                    JobPlanner.ValidateDefinition(new TransferJobDefinition
                    {
                        Id = definition.Id,
                        ItemId = definition.ItemId,
                        HighQuality = definition.HighQuality,
                        QuantityMode = definition.QuantityMode,
                        Sources = definition.Sources,
                        Recipients = definition.Recipients
                    });
                }
                catch (ArgumentException exception) { reasons.Add($"{label}: {exception.Message.Split('\n')[0]}"); }
            }
        }
        if (definitions.GroupBy(x => new ItemKey(x.ItemId, x.HighQuality)).Any(group => group.Key.ItemId != 0 && group.Count() > 1))
            reasons.Add("The same item and quality appear more than once. Keep each combination on one item line.");
        return reasons;
    }

    private static List<string> GetTransferBlockers(SavedTransferJob job)
    {
        var reasons = new List<string>();
        if (job.Meeting.TerritoryId == 0 || job.Meeting.AetheryteId == 0)
            reasons.Add("A full transfer needs a recorded meeting point and arrival aetheryte on the Jobs page. You can still scan inventories.");
        return reasons;
    }

    private static void ReadinessLine(bool ready, string yes, string no) =>
        UiTone.Wrapped(ready ? UiTone.Good : UiTone.Warning, ready ? $"Ready: {yes}" : $"To do: {no}");
    private void DrawItemPicker(TransferJobDefinition definition, ref bool changed)
    {
        UiTone.Wrapped(definition.ItemId == 0 ? UiTone.Warning : UiTone.Info, $"Editing item {selectedItemIndex + 1}: {ItemLabel(definition)}");
        ImGui.InputText("Find item", ref itemSearch, 100);
        if (itemSearch.Length >= 2)
        {
            if (ImGui.BeginCombo("Matching items", "Choose an item"))
            {
                foreach (var candidate in jobPicker.Search(itemSearch, 100))
                    if (ImGui.Selectable($"{candidate.Name}##{candidate.Id}", candidate.Id == definition.ItemId))
                    { definition.ItemId = candidate.Id; changed = true; }
                ImGui.EndCombo();
            }
        }
        var supportsHq = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(definition.ItemId)?.CanBeHq == true;
        if (supportsHq || definition.HighQuality)
        {
            var hq = definition.HighQuality;
            if (ImGui.Checkbox("High quality only", ref hq)) { definition.HighQuality = hq; changed = true; }
            if (!supportsHq) UiTone.Wrapped(UiTone.Error, "This item has no high-quality version. Turn off the saved HQ selection to continue.");
        }
    }

    private void DrawStorage()
    {
        ImGui.Spacing();
        TraderStyle.Guide("Storage preferences", "Per-character settings on this client. Default: use the home-world inn and all retainers.");
        if (plugin.Config.Characters.Count == 0) { TraderStyle.EmptyState("No characters yet", "Import your AutoRetainer roster in Connections → Characters."); return; }
        if (!plugin.Config.Characters.Any(c => c.ContentId == storageCharacter)) storageCharacter = plugin.Config.Characters[0].ContentId;
        TraderStyle.FieldLabel("Character");
        if (ImGui.BeginCombo("##StorageCharacter", CharacterName(storageCharacter)))
        {
            TraderStyle.SearchField("##StorageSearch", "Find a character or world…", ref storageSearch);
            foreach (var candidate in plugin.Config.Characters.OrderBy(c => c.World).ThenBy(c => c.Name))
                if (CharacterName(candidate).Contains(storageSearch, StringComparison.OrdinalIgnoreCase)
                    && ImGui.Selectable(CharacterName(candidate), candidate.ContentId == storageCharacter)) storageCharacter = candidate.ContentId;
            ImGui.EndCombo();
        }
        var character = plugin.Config.Characters.First(c => c.ContentId == storageCharacter);
        ImGui.BeginDisabled(EditingLocked);
        ImGui.PushID($"storage{character.ContentId}");

        var saddlebags = character.UseSaddlebags;
        if (ImGui.Checkbox("Use spare saddlebag space for trade cargo", ref saddlebags))
        { character.UseSaddlebags = saddlebags; plugin.Save(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Uses unlocked normal and premium bags between trades. Existing unrelated items stay in place. Update both PCs for saddlebag cargo support.");
        var route = Settings.StorageRoutes.GetValueOrDefault(character.ContentId);
        if (route == null) ImGui.TextUnformatted("Bell destination: home-world inn via Lifestream");
        else DrawLocation(route);
        ImGui.BeginDisabled(Plugin.PlayerState.ContentId != character.ContentId);
        if (TraderStyle.ActionButton("Record bell location here"))
        {
            var id = character.ContentId;
            plugin.QueueAction(() => CaptureStorage(id));
        }
        ImGui.EndDisabled();
        if (route != null)
        {
            TraderStyle.NextAction("Use inn instead");
            if (TraderStyle.ActionButton("Use inn instead")) { Settings.StorageRoutes.Remove(character.ContentId); plugin.Save(); }
        }
        TraderStyle.HelpText("Bell destinations", "A saved destination must be beside an accessible outdoor summoning bell on this character's home world. Log into the selected character to record it. Without one, storage trips use Lifestream's home-world inn.");
        var retainers = Service.GetKnownRetainers(character.ContentId);
        var allowed = Settings.AllowedRetainers.GetValueOrDefault(character.ContentId) ?? [];
        var useAll = allowed.Length == 0;
        ImGui.BeginDisabled(retainers.Count == 0 && useAll);
        if (ImGui.Checkbox("Allow deposits into all retainers", ref useAll))
        {
            Settings.AllowedRetainers[character.ContentId] = useAll ? [] : retainers.Select(x => x.RetainerId).ToArray();
            plugin.Save();
            allowed = Settings.AllowedRetainers[character.ContentId];
        }
        ImGui.EndDisabled();
        if (retainers.Count == 0) ImGui.TextWrapped("Retainer choices appear after an inventory lookup or live scan. All retainers are permitted by default.");
        if (!useAll)
        {
            foreach (var retainer in retainers)
            {
                var enabled = allowed.Contains(retainer.RetainerId);
                if (ImGui.Checkbox($"{retainer.Name}##{retainer.RetainerId}", ref enabled))
                {
                    var next = allowed.ToHashSet();
                    if (enabled) next.Add(retainer.RetainerId); else next.Remove(retainer.RetainerId);
                    if (next.Count == 0) notice = "Keep at least one permitted retainer, or enable all retainers.";
                    else { allowed = next.ToArray(); Settings.AllowedRetainers[character.ContentId] = allowed; plugin.Save(); }
                }
            }
            foreach (var unknown in allowed.Where(id => retainers.All(x => x.RetainerId != id)))
                ImGui.TextWrapped($"Saved retainer {unknown} has not been rediscovered yet.");
        }
        ImGui.PopID();
        ImGui.EndDisabled();
    }

    private void DrawTradeRecovery()
    {
        if (Service.Run is not { Paused: true, Step: not CoordinatorStep.Finished, TradeOperationId: not null } run) return;
        var pending = run.Pending.Where(x => x.Command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch).ToArray();
        UiTone.Wrapped(UiTone.Info, "Interrupted trade — inventory tally");
        ImGui.TextWrapped("Resume reads both original characters' current item counts and reconciles this batch automatically. A matching transfer is credited once; unchanged counts allow another attempt. Conflicting counts stay paused with an explanation.");
        foreach (var kind in new[] { WorkerCommandKind.SendBatch, WorkerCommandKind.ReceiveBatch })
        {
            var side = kind == WorkerCommandKind.SendBatch ? "Sender" : "Receiver";
            var command = pending.FirstOrDefault(x => x.Command.Kind == kind);
            if (command == null)
            {
                UiTone.Wrapped(UiTone.Info, $"{side}: retrieving the saved checkpoint on resume.");
                continue;
            }
            var operation = command.Command.Operation;
            var response = command.Response;
            ImGui.Spacing();
            UiTone.Wrapped(UiTone.Info, $"{side}: {CharacterName(operation.CharacterId)} on {PeerName(command.PeerId)}");
            ImGui.TextWrapped($"{ItemName(operation.ItemId)}{(operation.HighQuality ? " HQ" : "")} · expected {(kind == WorkerCommandKind.SendBatch ? "sent" : "received")}: {operation.Quantity:N0}");
            ImGui.TextWrapped($"Bag count before: {response?.BeforeQuantity?.ToString("N0") ?? "unavailable"} · last observed: {response?.CurrentQuantity?.ToString("N0") ?? "unavailable"}");
            var state = response == null ? "Waiting for this PC's inventory tally."
                : response.Success ? "Transfer recorded."
                : response.NeverStarted ? "Command did not start."
                : response.BeforeQuantity.HasValue && response.CurrentQuantity.HasValue
                    ? response.BeforeQuantity == response.CurrentQuantity ? "Observed count is unchanged." : "Observed count has changed."
                    : "Current inventory evidence is needed.";
            UiTone.Wrapped(response?.Success == true ? UiTone.Good : UiTone.Info, state);
        }
        if (!Service.IsHost || !Service.Connected)
            UiTone.Wrapped(UiTone.Warning, "Reconnect both PCs with this PC as coordinator before resuming.");
        ImGui.Separator();
    }

    private void DrawStorageRecovery()
    {
        foreach (var pending in PendingStorage)
        {
            UiTone.Wrapped(UiTone.Info, "Interrupted retainer movement — inventory tally");
            ImGui.TextWrapped($"{CharacterName(pending.Command.Operation.CharacterId)} on {PeerName(pending.PeerId)} · {ItemName(pending.Command.Operation.ItemId)}{(pending.Command.Operation.HighQuality ? " HQ" : "")}");
            if (pending.Response?.Observation is { } stopped)
            {
                ImGui.TextWrapped($"Confirmed moved: {stopped.MovedQuantity:N0} of {pending.Command.Operation.Quantity:N0} · bag count at stop: {stopped.BagQuantity:N0}");
                ImGui.TextWrapped("Resume compares the current count with the saved movement checkpoint, credits what moved and continues the remaining work automatically.");
            }
            else
                ImGui.TextWrapped("Resume retrieves this PC's saved movement checkpoint before continuing.");
            ImGui.Separator();
        }
    }

    private void DrawProgress()
    {
        ImGui.Spacing();
        var run = CoordinatorRole ? Service.Run : null;
        if (run == null)
        {
            ImGui.TextWrapped(CoordinatorRole ? "No transfer run yet. Set up a job, then review and start it on the Review & run page." : ReadyConnection && Settings.AllowRemoteControl ? "Connected — ready for coordinator. Start the job on your other PC; this PC reports its actions here." : "Connect and allow coordinator control on the Connection page to receive jobs.");
            UiTone.Status(Service.Status);
            return;
        }
        if (run.VisitMode && run.VisitPlanningComplete)
        {
            DrawVisitProgress(run);
            return;
        }
        TraderStyle.Section(run.Job.Definition.Name);
        if (run.ActiveItemIndex < 0 || run.ActiveItemIndex >= run.TotalItemCount)
        {
            UiTone.Wrapped(UiTone.Error, "The saved job has an invalid active item. Preserve the journal and report this error before continuing.");
            return;
        }
        if (run.TotalItemCount > 1 || run.CompletedItems.Count > 0)
        {
            UiTone.Wrapped(UiTone.Info, $"Items completed: {run.CompletedItems.Count} / {run.TotalItemCount}");
            UiTone.Progress((float)run.CompletedItems.Count / run.TotalItemCount, new Vector2(-1, 18), run.HasShortages || run.HasSkippedCharacters);
        }
        UiTone.Status(run.Status);
        if (run.Preparation is { } preparation)
        {
            var columns = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(530) ? 2 : 1;
            if (ImGui.BeginTable("ParticipantProgress", columns, ImGuiTableFlags.SizingStretchSame))
            {
                foreach (var participant in new[] { preparation.Sender, preparation.Receiver })
                {
                    ImGui.TableNextColumn();
                    ImGui.TextColored(TraderStyle.Text, PeerName(participant.PeerId));
                    ImGui.TextWrapped(CharacterName(participant.CharacterId));
                    UiTone.Wrapped(participant.Stage == ParticipantPreparationStage.Ready ? UiTone.Good : UiTone.Info,
                        WorkflowService.PreparationStageLabel(participant.Stage));
                }
                ImGui.EndTable();
            }
            ImGui.TextWrapped(preparation.Recovering
                ? "Both PCs' interrupted operations are being recovered before new preparation starts."
                : "Both PCs prepare independently. Trading begins once both characters are ready at the meeting point.");
        }
        UiTone.Wrapped(run.Paused || run.HasShortages || run.HasSkippedCharacters ? UiTone.Warning : run.Step == CoordinatorStep.Finished ? UiTone.Good : UiTone.Info, run.Step == CoordinatorStep.Finished
            ? run.HasShortages
                ? "Run ended with unmet targets. Review the shortages below; create a new job for any remaining items."
                : run.HasSkippedCharacters ? "Run ended with skipped characters or items. Their requests were not fulfilled; see the notices below."
                : "Run ended — inspect the results below before starting another job."
            : run.Paused ? "Paused — use Resume / tally inventories above when ready." : StageName(run.Step));
        foreach (var completed in run.CompletedItems.Where(x => x.ItemIndex != run.ActiveItemIndex).OrderBy(x => x.ItemIndex))
        {
            var shortfall = completed.Journal?.Plan.HasShortage == true;
            var skipped = completed.SkippedCharacters.Count != 0 || completed.ItemSkipReason.Length != 0;
            ImGui.PushID($"completedItem{completed.ItemIndex}");
            UiTone.Wrapped(shortfall || skipped ? UiTone.Warning : UiTone.Good,
                $"Item {completed.ItemIndex + 1}: {ItemLabel(completed.Definition)} · {(completed.ItemSkipReason.Length != 0 ? "item skipped" : completed.DiscoveryOnly ? skipped ? "cache lookup complete with skips" : "scan complete" : shortfall ? "available stock delivered; target remains short" : skipped ? "available deliveries complete with skips" : "delivery complete")}");
            if (ImGui.CollapsingHeader("View item results", shortfall || skipped ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            {
                DrawSkipNotices(completed.SkippedCharacters, completed.ItemSkipReason);
                DrawItemResults(completed.Journal, completed.Snapshots, completed.Withdrawn, completed.Deposited);
            }
            ImGui.PopID();
        }
        ImGui.Separator();
        UiTone.Wrapped(UiTone.Info, $"Item {run.ActiveItemIndex + 1} of {run.TotalItemCount}: {ItemLabel(run.ActiveDefinition)} · {ModeName(run.ActiveDefinition.QuantityMode)}");
        DrawSkipNotices(run.SkippedCharacters, run.ItemSkipReason);
        foreach (var relay in run.AutomaticRelays)
            UiTone.Wrapped(UiTone.Info, $"Automatic relay on {PeerName(relay.Key)}: {CharacterName(relay.Value)} · live capacity checked");
        if (run.EffectiveMeeting != null)
            UiTone.Wrapped(UiTone.Info, $"Meeting: {run.MeetingWorldName} · {run.MeetingDataCenterName}. {run.MeetingReason}.");
        if (run.Journal != null && run.CollectionRoute is { Count: > 0 } route && ImGui.CollapsingHeader("Collection itinerary"))
        {
            ImGui.TextWrapped("Grouped within each recipient and collector. Relay delivery interrupts collection when needed; the remaining provider order is kept.");
            var itinerary = progress.Get(run.Journal, Service.DeliveryJournalRevision);
            foreach (var stop in route)
            {
                var (source, recipient, remaining) = itinerary.ForPickup(stop.AllocationId);
                var active = run.AllocationId == stop.AllocationId && run.LegIndex == 0;
                var tone = active ? UiTone.Info : remaining == 0 ? UiTone.Good : UiTone.Warning;
                UiTone.Wrapped(tone, $"{(active ? "Now: " : "")}{stop.DataCenterName} / {stop.WorldName} · {CharacterName(source)} → {CharacterName(recipient)} · {remaining:N0} left to collect");
            }
        }
        if (run.Journal == null)
        {
            var scanned = run.DiscoveryOrder.Count(id => run.Snapshots.TryGetValue(id, out var snapshot) && snapshot.IsPlanningReady);
            var cached = run.Snapshots.Values.Count(snapshot => snapshot.IsPlanningReady && !snapshot.IsFullyVerified);
            ImGui.TextUnformatted($"Inventory lookup: {run.DiscoveryIndex}/{run.DiscoveryOrder.Count} processed · {scanned} ready · {run.SkippedCharacters.Count} skipped · {cached} from cache");
            UiTone.Progress(run.DiscoveryOrder.Count == 0 ? 0 : (float)run.DiscoveryIndex / run.DiscoveryOrder.Count, new Vector2(-1, 18), run.SkippedCharacters.Count != 0);
        }
        else
        {
            if (run.Journal.Plan.PlannedFromCache)
                UiTone.Wrapped(UiTone.Info, "Planned from cached inventory estimates. Delivery counts below are confirmed trades; cache retrieval does not prove when inventory was last updated.");
            try
            {
                var ledger = progress.Get(run.Journal, Service.DeliveryJournalRevision);
                ImGui.TextUnformatted($"Verified trade batches: {ledger.CommittedBatches}");
                foreach (var recipient in run.Journal.Plan.Definition.Recipients)
                {
                    var (assigned, delivered) = ledger.ForRecipient(recipient.CharacterId);
                    UiTone.Wrapped(delivered >= assigned ? UiTone.Good : UiTone.Info, $"{CharacterName(recipient.CharacterId)}: {delivered:N0} / {assigned:N0} planned items delivered");
                    UiTone.Progress(assigned == 0 ? 1 : (float)((double)delivered / assigned), new Vector2(-1, 18));
                }
                foreach (var shortage in run.Journal.Plan.UnmetTargets)
                    UiTone.Wrapped(UiTone.Warning, $"Unmet target: {CharacterName(shortage.CharacterId)} needs {shortage.Missing:N0} more than the discovered available stock.");
                foreach (var relay in run.Journal.Plan.Definition.RelayCharacters.Values)
                {
                    var cargo = ledger.RelayCargo(relay);
                    var phase = run.RelayFlushCharacterId == relay ? "Delivering the collected load" : "Collecting from providers";
                    if (cargo > 0) UiTone.Wrapped(UiTone.Info, $"{phase}: {CharacterName(relay)} holds {cargo:N0} job items.");
                    if (run.RelayCapacity.TryGetValue(relay, out var remainingCapacity))
                        ImGui.TextWrapped($"Relay capacity remaining for this item: approximately {remainingCapacity:N0}. Deliver when full or when all providers for this recipient have contributed.");
                }
            }
            catch (Exception exception) { UiTone.Wrapped(UiTone.Error, $"Journal requires attention: {exception.Message}"); }
        }
        foreach (var pickup in run.Withdrawn.Where(x => x.Value > 0))
            UiTone.Wrapped(UiTone.Info, $"Collected from provider retainers: {CharacterName(pickup.Key)} · {pickup.Value:N0} items");
        foreach (var deposit in run.Deposited.Where(x => x.Value > 0))
            UiTone.Wrapped(UiTone.Info, $"Stored in recipient retainers: {CharacterName(deposit.Key)} · {deposit.Value:N0} items");
        foreach (var item in run.VisitItems.Values)
            foreach (var cargo in item.PackedCargo.Where(x => x.Value > 0))
                UiTone.Wrapped(UiTone.Info, $"In saddlebags: {CharacterName(cargo.Key)} · {ItemName(item.Definition.ItemId)} · {cargo.Value:N0}");
        if (ImGui.CollapsingHeader("Operation details"))
        {
            if (run.Pending.Count == 0) ImGui.TextUnformatted("No pending worker command.");
            foreach (var pending in run.Pending)
            {
                var command = pending.Command;
                ImGui.TextWrapped($"{PeerName(pending.PeerId)} · {CharacterName(command.Operation.CharacterId)} · {ItemName(command.Operation.ItemId)}{(command.Operation.HighQuality ? " HQ" : "")} · {OperationName(command)}");
                var response = pending.Response;
                var cacheQuery = command.Operation.Kind == GameOperationKind.ReadCachedInventory;
                UiTone.Wrapped(response == null || cacheQuery ? UiTone.Info : response.Success ? UiTone.Good : UiTone.Error, response == null ? (pending.Ready ? "Receiver armed; awaiting the agreed trade." : "Waiting for the worker's observation.")
                    : response.Success ? cacheQuery ? response.Observation?.CachedInventoryAvailable == true ? "Cached inventory received; used for planning." : "Cache unavailable; this character will be skipped and discovery will continue." : $"Verified response: {response.Quantity:N0} items." : response.Error);
                if (response?.BeforeQuantity is not null || response?.CurrentQuantity is not null)
                    ImGui.TextUnformatted($"Recorded bag count: {response?.BeforeQuantity?.ToString("N0") ?? "unknown"}; current: {response?.CurrentQuantity?.ToString("N0") ?? "unknown"}");
                if (command.Kind is WorkerCommandKind.SendBatch or WorkerCommandKind.ReceiveBatch)
                    ImGui.TextUnformatted($"Expected trade: {command.Operation.Quantity:N0} items {(command.Kind == WorkerCommandKind.SendBatch ? "sent" : "received")}");
            }
        }
        if (ImGui.CollapsingHeader("Inventory counts and sources"))
        {
            ImGui.TextWrapped("Cached estimates and live observations are labeled separately. Delivery progress is tracked independently and remains valid after retainer deposits.");
            foreach (var note in run.DiscoveryNotes)
                UiTone.Wrapped(run.SkippedCharacters.ContainsKey(note.Key) ? UiTone.Warning : UiTone.Info, $"{CharacterName(note.Key)}: {note.Value}");
            foreach (var snapshot in run.Snapshots.Values)
            {
                UiTone.Wrapped(snapshot.IsFullyVerified ? UiTone.Good : UiTone.Info,
                    $"{snapshot.Name}@{snapshot.World}: bags {snapshot.BagQuantity:N0}; " +
                    (snapshot.RetainerRosterVerified || snapshot.HasCompleteCachedInventory ? $"retainers {snapshot.Retainers.Aggregate(0UL, (sum, x) => sum + x.Quantity):N0} · {snapshot.Verification}"
                        : $"relay capacity {snapshot.BagCapacity:N0}; retainers not scanned (not needed for relay use)"));
                if (snapshot.Verification == InventoryVerification.Cached && snapshot.RetrievedAt is { } retrieved)
                    ImGui.TextDisabled($"  Cache read at {retrieved.ToLocalTime():g}; last inventory observation time is unknown.");
                foreach (var retainer in snapshot.Retainers)
                    ImGui.TextDisabled($"  {retainer.Name}: {retainer.Quantity:N0} · {retainer.Verification}");
            }
        }
    }

    private static void DrawSkipNotices(IReadOnlyDictionary<ulong, string> skipped, string itemSkipReason)
    {
        if (itemSkipReason.Length != 0) UiTone.Wrapped(UiTone.Warning, itemSkipReason);
        if (skipped.Count == 0) return;
        UiTone.Wrapped(UiTone.Warning, $"Skipped characters for this item: {skipped.Count}. Their inventory is unknown and their requests were not fulfilled.");
        if (ImGui.CollapsingHeader("Why characters were skipped", ImGuiTreeNodeFlags.DefaultOpen))
            foreach (var notice in skipped.Values) UiTone.Wrapped(UiTone.Warning, notice);
    }

    private void DrawItemResults(TransferJobJournal? journal, IReadOnlyDictionary<ulong, JobCharacterSnapshot> snapshots,
        IReadOnlyDictionary<ulong, ulong> withdrawn, IReadOnlyDictionary<ulong, ulong> deposited)
    {
        if (journal != null)
        {
            try
            {
                var ledger = progress.Get(journal, Service.DeliveryJournalRevision);
                foreach (var recipient in journal.Plan.Definition.Recipients)
                {
                    var (assigned, delivered) = ledger.ForRecipient(recipient.CharacterId);
                    UiTone.Wrapped(UiTone.Good, $"{CharacterName(recipient.CharacterId)}: {delivered:N0} / {assigned:N0} planned items delivered");
                }
                foreach (var shortage in journal.Plan.UnmetTargets)
                    UiTone.Wrapped(UiTone.Warning, $"Unmet target: {CharacterName(shortage.CharacterId)} needs {shortage.Missing:N0} more items.");
                foreach (var relay in journal.Plan.Definition.RelayCharacters)
                    UiTone.Wrapped(UiTone.Info, $"Automatic relay on {PeerName(relay.Key)}: {CharacterName(relay.Value)}");
            }
            catch (Exception exception) { UiTone.Wrapped(UiTone.Error, $"Journal requires attention: {exception.Message}"); }
        }
        foreach (var pickup in withdrawn.Where(x => x.Value > 0))
            ImGui.TextWrapped($"Collected from provider retainers: {CharacterName(pickup.Key)} · {pickup.Value:N0} items");
        foreach (var deposit in deposited.Where(x => x.Value > 0))
            ImGui.TextWrapped($"Stored in recipient retainers: {CharacterName(deposit.Key)} · {deposit.Value:N0} items");
        foreach (var snapshot in snapshots.Values)
            ImGui.TextWrapped($"{snapshot.Verification} · {snapshot.Name}@{snapshot.World}: bags {snapshot.BagQuantity:N0}; " +
                (snapshot.RetainerRosterVerified || snapshot.HasCompleteCachedInventory ? $"retainers {snapshot.Retainers.Aggregate(0UL, (sum, x) => sum + x.Quantity):N0}"
                    : "relay capacity checked; retainers not scanned"));
    }

    private void DrawDiagnosticsControls()
    {
        ImGui.Spacing();
        ImGui.BeginDisabled(Volatile.Read(ref diagnosticCopyPending) != 0);
        if (TraderStyle.SecondaryButton("Copy diagnostics"))
        {
            Interlocked.Exchange(ref diagnosticCopyPending, 1);
            plugin.QueueAction(() =>
            {
                try { Volatile.Write(ref diagnosticsToCopy, Service.CaptureDiagnosticReport()); }
                finally { Interlocked.Exchange(ref diagnosticCopyPending, 0); }
            });
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copy on the affected PC before closing a stuck game menu. Includes recent steps, menu labels and plugin versions; excludes pairing keys and chat.");
        ImGui.Spacing();
    }

    private void DrawActivityLog()
    {
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Recent activity", ImGuiTreeNodeFlags.DefaultOpen)) return;
        if (TraderStyle.ActionButton("Copy activity for troubleshooting"))
            ImGui.SetClipboardText($"Ashe's Trader v{typeof(Plugin).Assembly.GetName().Version}\n{Service.ConnectionStatus}\n{Service.Status}\n{dependencySummary}\n{string.Join("\n", plugin.Activity)}");
        if (plugin.Activity.Count == 0) ImGui.TextWrapped("Actions and outcomes will appear here when a job runs.");
        TraderStyle.SearchField("##ActivitySearch", "Filter recent messages…", ref activitySearch);
        if (ImGui.BeginChild("ActivityMessages", new(0, TraderStyle.ListHeight(48, 160, 380))))
        {
            foreach (var entry in plugin.Activity.Reverse().Where(e => e.Contains(activitySearch, StringComparison.OrdinalIgnoreCase)).Take(100)) UiTone.Status(entry);
        }
        ImGui.EndChild();
        DrawHints();
    }

    private static string StageName(CoordinatorStep step) => step switch
    {
        CoordinatorStep.DiscoverCache => "Reading cached inventories from the owning PC",
        CoordinatorStep.DiscoverLogin or CoordinatorStep.DiscoverScan => "Resuming legacy discovery through cached inventories",
        CoordinatorStep.Plan or CoordinatorStep.SelectLeg => "Planning the next delivery",
        CoordinatorStep.RelayLogin or CoordinatorStep.RelayInspect => "Choosing an automatic relay and checking its live inventory space",
        CoordinatorStep.LoginSender or CoordinatorStep.LoginReceiver => "Logging in the characters for this delivery",
        CoordinatorStep.PrepareParticipants => "Preparing both PCs in parallel",
        CoordinatorStep.InspectSender or CoordinatorStep.InspectReceiver => "Checking carried items and available inventory space",
        CoordinatorStep.Withdraw => "Provider refill: collecting the next load from retainers",
        CoordinatorStep.Deposit => "Recipient storage: making room in bags before continuing",
        CoordinatorStep.DepositPreviousItem => "Storing an earlier job item to make room before continuing",
        CoordinatorStep.TravelSender or CoordinatorStep.TravelReceiver => "Returning to the meeting point",
        _ => "Trading and verifying the delivery on both PCs"
    };

    private static string OperationName(WorkerCommand command) => command.Kind switch
    {
        WorkerCommandKind.PreviewBatch => "Checking the next trade's contents",
        WorkerCommandKind.ReceiveBatch => "Receiving and verifying a trade",
        WorkerCommandKind.SendBatch => "Sending and verifying a trade",
        _ => command.Operation.Kind switch
        {
            GameOperationKind.Login => "Changing character",
            GameOperationKind.Inspect => "Checking inventory",
            GameOperationKind.TravelMeeting => "Travelling to the meeting point",
            GameOperationKind.ReadCachedInventory => "Reading Allagan Tools cached inventory",
            GameOperationKind.ScanRetainers => "Scanning bags and retainers",
            GameOperationKind.Withdraw => "Collecting items from provider retainers",
            GameOperationKind.Deposit => "Depositing items into recipient retainers",
            GameOperationKind.ArrangeSaddlebags => "Arranging saddlebag cargo",
            _ => "Working"
        }
    };

    private void CaptureMeeting(Guid jobId)
    {
        if (EditingLocked) throw new InvalidOperationException("Finish the active job before changing its meeting point.");
        if (!GameWorkflowExecutor.TryCaptureCurrentLocation(out var location, out var error) || location == null)
            throw new InvalidOperationException(error);
        if (location.AetheryteId == 0) throw new InvalidOperationException("Record an outdoor meeting territory with a main aetheryte.");
        var job = Settings.Jobs.FirstOrDefault(x => x.Definition.Id == jobId) ?? throw new InvalidOperationException("Saved job no longer exists.");
        job.Meeting = location; plugin.Save(); notice = "Meeting point recorded.";
    }

    private void CaptureStorage(ulong characterId)
    {
        if (EditingLocked) throw new InvalidOperationException("Finish the active job before changing storage settings.");
        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null || Plugin.PlayerState.ContentId != characterId || player.CurrentWorld.RowId != player.HomeWorld.RowId)
            throw new InvalidOperationException("Log in this character on its home world before recording its bell.");
        if (!GameWorkflowExecutor.TryCaptureCurrentLocation(out var location, out var error) || location == null)
            throw new InvalidOperationException(error);
        if (location.AetheryteId == 0) throw new InvalidOperationException("Record an outdoor bell with an arrival aetheryte, or use the inn option for interior storage.");
        Settings.StorageRoutes[characterId] = location; plugin.Save(); notice = "Home-world bell location recorded.";
    }

    private void DrawLocation(TravelLocation location, bool worldIndependent = false)
    {
        if (location.TerritoryId == 0 || !worldIndependent && location.WorldId == 0) { UiTone.Wrapped(UiTone.Warning, "No location recorded."); return; }
        var world = Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault(location.WorldId)?.Name.ToString() ?? location.WorldId.ToString();
        var territory = Plugin.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(location.TerritoryId)?.PlaceName.Value.Name.ToString() ?? location.TerritoryId.ToString();
        ImGui.TextWrapped($"{(worldIndependent ? "Automatic world" : world)} · {territory} · ({location.X:F1}, {location.Y:F1}, {location.Z:F1})");
    }

    private string PeerName(Guid peerId) => peerId == Settings.PeerId ? Settings.PeerName : Service.RemoteRoster?.PeerId == peerId ? Service.RemoteRoster.Name : "Other PC";
    private string CharacterName(ulong id)
    {
        _ = FrameRoster;
        return charactersById.TryGetValue(id, out var entry) ? CharacterName(entry.Character)
            : Service.Run?.Snapshots.GetValueOrDefault(id) is { } snapshot ? $"{snapshot.Name}@{snapshot.World}" : $"Unavailable character {id}";
    }
    private static string CharacterName(CharacterProfile character) => $"{character.Name}@{character.World}";
    private static string ItemName(uint id) => Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ToString() ?? $"Item {id}";
    private static string AetheryteName(uint id) => id == 0 ? "Select an aetheryte" : Plugin.DataManager.GetExcelSheet<Aetheryte>().GetRowOrDefault(id)?.PlaceName.Value.Name.ToString() ?? $"Aetheryte {id}";
    private static string ModeName(JobQuantityMode mode) => mode switch { JobQuantityMode.MoveAll => "Move all", JobQuantityMode.DeliverAmount => "Deliver an amount", _ => "Restock to a total" };
    private bool HasInvalidAmounts(TransferJobDefinition definition) => definition.Recipients
        .Where(x => x.Quantity != null).Any(x => amountInputs.TryGetValue($"{definition.Id}/{x.CharacterId}", out var text)
            && (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount == 0));
    private void DrawHints()
    {
        if (Service.LocalInventoryHints == null && Service.RemoteInventoryHints == null) return;
        if (!ImGui.CollapsingHeader("Allagan Tools cached inventory hints", ImGuiTreeNodeFlags.DefaultOpen)) return;
        foreach (var entry in new[] { (Label: Settings.PeerName, Hints: Service.LocalInventoryHints), (Label: Service.RemoteRoster?.Name ?? "Other PC", Hints: Service.RemoteInventoryHints) })
        {
            if (entry.Hints is not { } hints) { ImGui.TextWrapped($"{entry.Label}: no hints received."); continue; }
            ImGui.TextWrapped($"{entry.Label}: {hints.Status}");
            ImGui.TextUnformatted($"{ItemName(hints.ItemId)}{(hints.HighQuality ? " HQ" : "")}: {hints.Items.Sum(x => (decimal)x.Quantity):N0} cached items across {hints.Items.Count} owners.");
        }
        ImGui.TextWrapped("Cached hints can be stale or incomplete. A missing owner or quantity is not verified empty stock.");
    }

    private void CheckDependencies()
    {
        var ar = plugin.AutoRetainer.GetStatus();
        var ls = plugin.Lifestream.GetStatus();
        var cache = new AsheTrader.Integrations.AllaganToolsClient().IsAvailable;
        var issues = new List<string>();
        if (!cache) issues.Add("enable Allagan Tools for cached inventory planning");
        if (!ar.Ready) issues.Add("enable AutoRetainer");
        else if (ar.Busy != false || ar.MultiModeEnabled != false) issues.Add("pause AutoRetainer multi mode and wait for its tasks");
        if (!ls.Ready) issues.Add("enable Lifestream");
        else if (ls.Busy != false) issues.Add("wait for Lifestream to become idle");
        string mesh;
        try
        {
            var ready = Plugin.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc();
            mesh = ready ? "navigation mesh ready" : "navigation mesh not ready in this territory";
            if (!ready) issues.Add("wait for vnavmesh to be ready in the current territory");
        }
        catch (Exception) { mesh = "vnavmesh unavailable or its IPC is not ready"; issues.Add("enable vnavmesh and wait for navigation to load"); }
        dependencySummary = issues.Count == 0 ? $"Local plugins checked at {DateTime.Now:T}: available and idle. Check the other PC separately." : $"This PC needs attention: {string.Join("; ", issues)}. Checked {DateTime.Now:T}.";
        dependencySummary += cache ? " Allagan Tools cache is available." : " Inventory planning waits for Allagan Tools; it does not start live scans.";
        dependencies = $"AutoRetainer: {(ar.Ready ? $"available; busy={ar.Busy?.ToString() ?? "unknown"}, multi mode={ar.MultiModeEnabled?.ToString() ?? "unknown"}" : ar.Error)}. Lifestream: {(ls.Ready ? $"available; busy={ls.Busy?.ToString() ?? "unknown"}" : ls.Error)}. {mesh}. Checked {DateTime.Now:T}.";
    }
}
