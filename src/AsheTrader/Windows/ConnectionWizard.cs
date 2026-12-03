using System.Numerics;
using AsheTrader.Core.Ui;
using AsheTrader.Core.Networking;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

public sealed partial class WorkflowPanel
{
    private ConnectionSetupProgress Setup => plugin.Config.Ui.ConnectionSetup;
    internal bool ConnectionWizardVisible => Setup.State == ConnectionSetupState.InProgress;
    private bool WizardConfigured => Service.HasTrustedPeer || Service.HasHostedDeviceLink || Service.PairingEnabled
        || Settings.PairingKey.Length > 0 || Settings.RememberedHost.HasValue;
    private bool WizardLocked => EditingLocked || plugin.Listings.Busy || Service.HasQueuedTransfer || Service.DeviceSetupBusy;
    private bool WizardIdentityLocked => WizardLocked || Service.PairingEnabled || Service.HasTrustedPeer || Service.HasHostedDeviceLink;
    private bool wizardChecksPending;
    private WizardCheck[]? wizardChecks;
    private string wizardCheckTime = "";
    private string wizardCheckError = "";
    private static readonly string[] SetupStages = ["Location", "Role", "Connect", "Checks", "Ready"];
    private sealed record WizardCheck(string Name, bool Available, string Detail);

    internal bool DrawConnectionSetupEntry()
    {
        if (Setup.Visit(WizardConfigured)) plugin.Save();
        if (ConnectionWizardVisible)
        {
            TraderStyle.Badge("Connection setup", TraderStyle.Accent); TraderStyle.NextAction("Exit wizard");
            if (TraderStyle.SecondaryButton("Exit wizard")) { Setup.Dismiss(); plugin.Save(); }
            TraderStyle.Tooltip("Keep your setup and return to Connections. Open the wizard again at any time.");
        }
        else
        {
            if (TraderStyle.SecondaryButton("Setup wizard"))
            {
                Setup.Open(ReadyConnection, WizardConfigured);
                wizardChecks = null; wizardCheckError = ""; plugin.Save();
            }
            TraderStyle.Tooltip("Guided pairing and readiness checks. Existing connections and saved jobs are preserved.");
        }
        ImGui.Spacing();
        return ConnectionWizardVisible;
    }

    private void DrawConnectionWizard()
    {
        Setup.Normalize();
        var labels = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(500);
        if (ImGui.BeginTable("SetupProgress", 5, ImGuiTableFlags.SizingStretchSame))
        {
            for (var i = 0; i < SetupStages.Length; i++)
            {
                ImGui.TableNextColumn();
                var p = ImGui.GetCursorScreenPos(); var tone = i == Setup.Step ? TraderStyle.Accent : TraderStyle.Muted;
                var size = new Vector2(TraderStyle.Px(24)); var d = ImGui.GetWindowDrawList();
                d.AddCircleFilled(p + size * .5f, size.X * .5f, ImGui.GetColorU32(i == Setup.Step ? TraderStyle.Elevated : TraderStyle.Surface));
                var number = (i + 1).ToString(); d.AddText(p + (size - ImGui.CalcTextSize(number)) * .5f, ImGui.GetColorU32(tone), number);
                ImGui.Dummy(size);
                if (labels) { ImGui.SameLine(); ImGui.TextColored(tone, SetupStages[i]); }
                TraderStyle.Tooltip(SetupStages[i]);
            }
            ImGui.EndTable();
        }
        UiTone.Progress((Setup.Step + 1) / 5f, new(-1, TraderStyle.Px(4)));
        ImGui.Spacing();
        var drawnStep = Setup.Step;
        // Keep navigation visible while long readiness details scroll at small sizes/high scale.
        var bodyHeight = Math.Max(TraderStyle.Px(80), ImGui.GetContentRegionAvail().Y - TraderStyle.Px(drawnStep == 4 ? 132 : 100));
        if (ImGui.BeginChild("ConnectionSetupBody", new(0, bodyHeight)))
        {
            if (WizardLocked) UiTone.Wrapped(UiTone.Warning, "A task or connection operation is active. Setup changes wait until it finishes; you can still review the checks.");
            switch (Setup.Step)
            {
                case 0:
                    TraderStyle.Section("Where is your other game client?");
                    ImGui.BeginDisabled(WizardIdentityLocked);
                    DrawClientLocation();
                    ImGui.EndDisabled();
                    ImGui.TextWrapped(Settings.SameComputer
                        ? "Each game instance needs a separate Dalamud configuration folder and AutoRetainer roster. Keep both instances running."
                        : "Keep both PCs on the same reachable local network with the game and Ashe's Trader running.");
                    TraderStyle.HelpText("Connecting a friend?", "This wizard pairs your own game clients and shares private inventory. Invite friends through Stores → People & PCs instead.");
                    if (WizardIdentityLocked) ImGui.TextDisabled("Your current connection fixes this choice. Use normal Connections settings to change the pairing.");
                    break;
                case 1:
                    TraderStyle.Section("What should this client do?");
                    ImGui.BeginDisabled(WizardIdentityLocked);
                    if (TraderStyle.Choice("WizardHost", "Manage jobs here", UiIcon.Settings, CoordinatorRole)) SetWizardRole(true);
                    TraderStyle.Tooltip("Coordinator: choose items, recipients and schedules here.");
                    if (TraderStyle.Choice("WizardWorker", "Follow my other client", UiIcon.Clients, !CoordinatorRole)) SetWizardRole(false);
                    TraderStyle.Tooltip("Worker: receive jobs from your coordinator after you enable control.");
                    ImGui.EndDisabled();
                    TraderStyle.StatusLine("Coordinator → Worker", TraderStyle.Information, UiIcon.Transfer);
                    ImGui.BeginDisabled(WizardLocked || Service.PairingEnabled || Service.HasHostedDeviceLink);
                    var name = Settings.PeerName; ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputTextWithHint("##WizardName", "Name this client, e.g. Main Account", ref name, 80)) { Settings.PeerName = name; plugin.Save(); }
                    ImGui.EndDisabled();
                    if (WizardIdentityLocked) ImGui.TextDisabled("Using the role of your existing connection.");
                    break;
                case 2:
                    TraderStyle.Section(ReadyConnection ? "Your clients are connected" : CoordinatorRole ? "Connect your other client" : "Join your coordinator");
                    DrawWizardConnect();
                    break;
                case 3:
                    DrawWizardChecks();
                    break;
                case 4:
                    DrawWizardFinish(); break;
            }
            }
        ImGui.EndChild();
        if (drawnStep == 4) DrawWizardFinishActions();
        else WizardFooter(drawnStep switch
        {
            0 => true,
            1 => !string.IsNullOrWhiteSpace(Settings.PeerName),
            2 => ReadyConnection,
            _ => ReadyConnection && !wizardChecksPending && wizardChecks != null,
        }, drawnStep == 2 ? "Check setup" : drawnStep == 3 ? "Review connection" : "Continue");
    }

    private void SetWizardRole(bool host)
    {
        coordinatorRole = host; Settings.RememberedHost = host; plugin.Save();
    }

    private void WizardFooter(bool nextEnabled, string next = "Continue")
    {
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        if (Setup.Step > 0)
        {
            if (TraderStyle.SecondaryButton("Back")) { Setup.Step--; plugin.Save(); }
            ImGui.SameLine();
        }
        ImGui.BeginDisabled(!nextEnabled);
        if (TraderStyle.PrimaryButton(next)) { Setup.Step = Math.Min(4, Setup.Step + 1); plugin.Save(); }
        ImGui.EndDisabled();
        if (Setup.Step == 2 && !ReadyConnection) UiTone.Wrapped(TraderStyle.Muted, "Connect the other client to continue.");
    }

    private void DrawWizardConnect()
    {
        if (ReadyConnection)
        {
            TraderStyle.Participant(Settings.PeerName, "This client", CoordinatorRole ? "Coordinator" : "Worker", UiIcon.Check, true);
            TraderStyle.Participant(Service.RemoteRoster!.Name, "Other client", "Connected", UiIcon.Check, true);
            return;
        }
        if (Service.HasTrustedPeer || Service.HasHostedDeviceLink)
        {
            TraderStyle.StatusLine("Existing pairing saved", TraderStyle.Information, UiIcon.Clients);
            ImGui.BeginDisabled(WizardLocked || Service.PairingEnabled);
            if (TraderStyle.PrimaryButton("Reconnect now")) plugin.QueueAction(Service.ReconnectTrustedPc);
            ImGui.EndDisabled();
            if (Service.DeviceInvitationCode.Length > 0)
            {
                if (TraderStyle.SecondaryButton("Copy one-time PC invitation")) ImGui.SetClipboardText(Service.DeviceInvitationCode);
                ImGui.TextWrapped("On the other client, choose Follow my other client, then Invitation and paste this code.");
            }
            else ImGui.TextWrapped("Open Connections on your other client and reconnect there too. If an invitation expired before it was accepted, exit the wizard and use Forget this device link to start a new pairing.");
            UiTone.Status(Service.ConnectionStatus);
            if (Service.DeviceSetupStatus.Length > 0) UiTone.Status(Service.DeviceSetupStatus);
            return;
        }
        ImGui.BeginDisabled(WizardLocked || Service.PairingEnabled);
        if (TraderStyle.Choice("WizardDirect", Settings.SameComputer ? "Local pairing" : "LAN pairing", UiIcon.Clients, !Setup.UseInvitation)) { Setup.UseInvitation = false; plugin.Save(); }
        TraderStyle.NextAction("Invitation");
        if (TraderStyle.Choice("WizardInvitation", "Invitation", UiIcon.Send, Setup.UseInvitation)) { Setup.UseInvitation = true; plugin.Save(); }
        ImGui.EndDisabled();
        if (Setup.UseInvitation) DrawWizardInvitation(); else DrawWizardDirect();
        UiTone.Status(Service.ConnectionStatus);
    }

    private void DrawWizardInvitation()
    {
        ImGui.TextWrapped("A trusted-client invitation pairs your own accounts. Store friend and publisher codes do not work here.");
        ImGui.BeginDisabled(WizardLocked || Service.PairingEnabled);
        if (CoordinatorRole)
        {
            ImGui.BeginDisabled(plugin.Store.Owner == null);
            if (TraderStyle.PrimaryButton("Create client invitation")) plugin.QueueAction(Service.CreateDeviceInvitation);
            ImGui.EndDisabled();
            if (plugin.Store.Owner == null) UiTone.Wrapped(UiTone.Warning, "This client needs store owner access to create invitations. Choose LAN/local pairing to connect without a store.");
        }
        else
        {
            ImGui.SetNextItemWidth(-1); ImGui.InputTextWithHint("##WizardInvitationCode", "Paste the trusted-client invitation…", ref deviceCode, 4096, ImGuiInputTextFlags.Password);
            DeviceInvitation? invite = null;
            if (deviceCode.Length > 0)
            {
                try { invite = DeviceInvitation.Parse(deviceCode); ImGui.TextWrapped($"Coordinator: {invite.HostName} · {new Uri(invite.Url).Host}"); }
                catch (Exception ex) { UiTone.Wrapped(UiTone.Warning, ex.Message); }
            }
            ImGui.BeginDisabled(invite == null);
            if (TraderStyle.PrimaryButton("Trust and connect")) { var code = deviceCode; deviceCode = ""; plugin.QueueAction(() => Service.JoinDevice(code)); }
            ImGui.EndDisabled();
        }
        ImGui.EndDisabled();
        if (Service.DeviceSetupStatus.Length > 0) UiTone.Status(Service.DeviceSetupStatus);
    }

    private void DrawWizardDirect()
    {
        if (CoordinatorRole)
        {
            ImGui.BeginDisabled(WizardLocked || Service.PairingEnabled);
            if (TraderStyle.PrimaryButton(Settings.SameComputer ? "Start local coordinator" : "Start LAN coordinator")) plugin.QueueAction(Service.Host);
            ImGui.EndDisabled();
            ImGui.BeginDisabled(Settings.PairingKey.Length == 0);
            if (TraderStyle.SecondaryButton("Copy pairing key")) ImGui.SetClipboardText(Settings.PairingKey);
            ImGui.EndDisabled();
            ImGui.TextWrapped("On the other client, choose Follow my other client, paste this key, then select this coordinator. Keep this client hosting.");
            return;
        }
        ImGui.BeginDisabled(WizardLocked || Service.PairingEnabled);
        var key = Settings.PairingKey; ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##WizardKey", "Pairing key from your coordinator", ref key, 128, ImGuiInputTextFlags.Password)) { Settings.PairingKey = key.Trim(); plugin.Save(); }
        if (Settings.SameComputer)
        {
            UiTone.Status(Service.LocalClientStatus);
            foreach (var candidate in Service.LocalCoordinators)
            {
                ImGui.PushID(candidate.PeerId.ToString());
                TraderStyle.Metric(UiIcon.Clients, candidate.Name, $"Game process {candidate.ProcessId}");
                ImGui.BeginDisabled(candidate.Connected || Settings.PairingKey.Length == 0 || Settings.ExpectedRemotePeerId.HasValue && Settings.ExpectedRemotePeerId != candidate.PeerId);
                if (TraderStyle.PrimaryButton("Connect to this instance")) plugin.QueueAction(() => Service.ConnectLocal(candidate));
                ImGui.EndDisabled(); ImGui.PopID();
            }
        }
        else
        {
            ImGui.BeginDisabled(Service.Discovering);
            if (TraderStyle.PrimaryButton("Find my coordinator")) plugin.QueueAction(Service.StartDiscovery);
            ImGui.EndDisabled();
            if (Service.Discovering && TraderStyle.SecondaryButton("Stop search")) plugin.QueueAction(Service.StopDiscovery);
            UiTone.Status(Service.DiscoveryStatus);
            foreach (var candidate in Service.NearbyPeers)
            {
                ImGui.PushID($"{candidate.PeerId}/{candidate.Address}:{candidate.Port}");
                ImGui.TextUnformatted(candidate.Name);
                ImGui.BeginDisabled(Settings.PairingKey.Length == 0 || Settings.ExpectedRemotePeerId.HasValue && Settings.ExpectedRemotePeerId != candidate.PeerId);
                if (TraderStyle.SecondaryButton("Connect to this PC")) plugin.QueueAction(() => Service.ConnectDiscovered(candidate));
                ImGui.EndDisabled(); ImGui.PopID();
            }
        }
        ImGui.EndDisabled();
        if (!Settings.SameComputer && ImGui.CollapsingHeader("Advanced · connect by address")) DrawConnectionAdvanced(false);
    }

    private void DrawWizardChecks()
    {
        TraderStyle.Section("Check this client", "These checks read plugin and roster data. They never move characters or items.");
        if (wizardChecks == null && !wizardChecksPending && wizardCheckError.Length == 0) QueueWizardChecks();
        ImGui.BeginDisabled(wizardChecksPending || WizardLocked);
        if (TraderStyle.SecondaryButton("Refresh checks & characters")) QueueWizardChecks();
        ImGui.EndDisabled();
        if (wizardChecksPending) TraderStyle.Loading("Checking this client…");
        if (wizardCheckError.Length > 0) UiTone.Wrapped(UiTone.Warning, wizardCheckError);
        DrawWizardReadiness();
        if (!CoordinatorRole)
        {
            var allow = Settings.AllowRemoteControl;
            ImGui.BeginDisabled(WizardLocked);
            if (TraderStyle.Toggle("Allow coordinator to run jobs on this client", ref allow))
            {
                Settings.AllowRemoteControl = allow; plugin.Save();
                plugin.QueueAction(Service.RefreshRosters);
            }
            ImGui.EndDisabled();
            ImGui.TextWrapped("Enabling control permits character changes, travel and trades from your paired coordinator.");
        }
        else if (Service.RemoteRoster is { ControlEnabled: false })
            UiTone.Wrapped(UiTone.Warning, "On your worker, enable coordinator control in the wizard or Connections.");
        TraderStyle.HelpText("Fix a missing plugin", "Use Dalamud's Plugin Installer to enable AutoRetainer, Lifestream, vnavmesh and Allagan Tools. Configure characters in AutoRetainer, then refresh checks here. Run this check on the other client too; local plugin results are not remote verification.");
    }

    private void QueueWizardChecks()
    {
        if (wizardChecksPending || WizardLocked) return;
        wizardChecksPending = true; wizardCheckError = "";
        plugin.QueueAction(() =>
        {
            try
            {
                var ar = plugin.AutoRetainer.GetStatus(); var ls = plugin.Lifestream.GetStatus();
                var cache = new AsheTrader.Integrations.AllaganToolsClient().IsAvailable;
                bool nav; string navDetail;
                try { var ready = Plugin.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc(); nav = true; navDetail = ready ? "Navigation ready" : "Available · waiting for this territory's mesh"; }
                catch { nav = false; navDetail = "Enable vnavmesh and wait for its IPC to load"; }
                wizardChecks = [new("AutoRetainer", ar.Ready, !ar.Ready ? "Enable AutoRetainer" : ar.MultiModeEnabled == true || ar.Busy == true ? "Available · currently busy or in Multi mode" : "Available"),
                    new("Lifestream", ls.Ready, !ls.Ready ? "Enable Lifestream" : ls.Busy == true ? "Available · currently travelling" : "Available"),
                    new("vnavmesh", nav, navDetail), new("Allagan Tools", cache, cache ? "Inventory cache service available" : "Enable Allagan Tools for inventory planning")];
                wizardCheckTime = DateTime.Now.ToString("T");
                Service.RefreshRosters();
            }
            catch (Exception ex) { wizardCheckError = $"Checks could not finish: {ex.Message}"; }
            finally { wizardChecksPending = false; }
        });
    }

    private void DrawWizardReadiness()
    {
        TraderStyle.StatusLine(ReadyConnection ? "Clients connected" : "Other client not connected", ReadyConnection ? UiTone.Good : UiTone.Warning, ReadyConnection ? UiIcon.Check : UiIcon.Warning);
        if (wizardChecks is { } checks)
        {
            foreach (var check in checks)
                TraderStyle.StatusLine($"{check.Name} · {check.Detail}", check.Available ? UiTone.Good : UiTone.Warning, check.Available ? UiIcon.Check : UiIcon.Warning);
            ImGui.TextDisabled($"Plugin checks: this client only · {wizardCheckTime}");
        }
        TraderStyle.StatusLine($"This client · {plugin.Config.Characters.Count} characters", plugin.Config.Characters.Count > 0 ? UiTone.Good : UiTone.Warning, UiIcon.Person);
        TraderStyle.StatusLine($"Other client · {Service.RemoteRoster?.Characters.Count ?? 0} characters", Service.RemoteRoster?.Characters.Count > 0 ? UiTone.Good : UiTone.Warning, UiIcon.Person);
        UiTone.Status(Service.RosterStatus);
    }

    private void DrawWizardFinish()
    {
        var control = CoordinatorRole ? Service.RemoteRoster?.ControlEnabled == true : Settings.AllowRemoteControl;
        TraderStyle.Section(WizardReady ? "Your connection is set up" : "Connection saved · review remaining setup");
        DrawWizardReadiness();
        if (!control) UiTone.Wrapped(UiTone.Warning, "Worker control is off. Inventory browsing is available, but transfers need the worker's permission.");
        ImGui.TextWrapped("Pairing is remembered. Finishing this wizard does not start a transfer or change AutoRetainer Multi mode. Check integrations on the other client before your first job.");
    }

    private bool WizardReady => ReadyConnection && (CoordinatorRole ? Service.RemoteRoster?.ControlEnabled == true : Settings.AllowRemoteControl)
        && wizardChecks is { } checks && checks.All(c => c.Available)
        && plugin.Config.Characters.Count > 0 && Service.RemoteRoster?.Characters.Count > 0 && wizardCheckError.Length == 0;

    private void DrawWizardFinishActions()
    {
        ImGui.Separator(); ImGui.Spacing();
        if (TraderStyle.SecondaryButton("Back to checks")) { Setup.Step = 3; plugin.Save(); }
        ImGui.Spacing();
        if (TraderStyle.PrimaryButton("Finish setup")) { Setup.Complete(); plugin.Save(); }
        TraderStyle.NextAction("Browse inventory");
        ImGui.BeginDisabled(!ReadyConnection);
        if (TraderStyle.SecondaryButton("Browse inventory")) { Setup.Complete(); plugin.Save(); page = 6; }
        ImGui.EndDisabled();
        if (CoordinatorRole)
        {
            ImGui.BeginDisabled(!WizardReady);
            if (TraderStyle.SecondaryButton("Create a transfer job")) { Setup.Complete(); plugin.Save(); page = 1; }
            ImGui.EndDisabled();
        }
    }
}
