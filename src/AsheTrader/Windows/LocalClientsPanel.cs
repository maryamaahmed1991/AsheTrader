using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

public sealed partial class WorkflowPanel
{
    private void DrawClientLocation()
    {
        ImGui.BeginDisabled(Service.PairingEnabled || EditingLocked || Service.HasQueuedTransfer || Service.DeviceSetupBusy);
        var same = Settings.SameComputer;
        if (ImGui.RadioButton("Separate PCs", !same)) same = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Same PC · multiple game instances", same)) same = true;
        if (same != Settings.SameComputer)
        {
            Settings.SameComputer = same;
            Settings.BindAddress = ""; Settings.ConnectAddress = ""; Settings.Port = 45874;
            plugin.Save();
        }
        ImGui.EndDisabled();
        if (Settings.SameComputer)
            ImGui.TextWrapped("Use a separate Dalamud configuration folder and AutoRetainer roster for each game instance. Each pair has one coordinator and one worker.");
    }

    private void DrawLocalPairing()
    {
        TraderStyle.Section("Game instances on this PC", "Connect locally without an IP address. Pair once; reconnect automatically.");
        ImGui.TextDisabled($"This game process: {Environment.ProcessId}");
        ImGui.BeginDisabled(Service.PairingEnabled || EditingLocked || Service.HasQueuedTransfer || Service.DeviceSetupBusy);
        var name = Settings.PeerName;
        if (ImGui.InputText("Instance name", ref name, 80)) { Settings.PeerName = name; plugin.Save(); }
        if (!Service.HasHostedDeviceLink)
        {
            if (ImGui.RadioButton("Coordinator · create jobs here", CoordinatorRole)) coordinatorRole = true;
            if (ImGui.RadioButton("Worker · follow the coordinator", !CoordinatorRole)) coordinatorRole = false;
            var key = Settings.PairingKey;
            if (ImGui.InputText("Pairing key", ref key, 128, ImGuiInputTextFlags.Password))
            { Settings.PairingKey = key.Trim(); plugin.Save(); }
        }
        ImGui.EndDisabled();
        if (!Service.HasHostedDeviceLink && CoordinatorRole)
        {
            ImGui.BeginDisabled(Service.PairingEnabled || LocalActionRunning);
            if (TraderStyle.PrimaryButton("Start local coordinator")) plugin.QueueAction(Service.Host);
            ImGui.EndDisabled();
            ImGui.BeginDisabled(Settings.PairingKey.Length == 0);
            if (TraderStyle.SecondaryButton("Copy pairing key")) ImGui.SetClipboardText(Settings.PairingKey);
            ImGui.EndDisabled();
            ImGui.TextWrapped("Paste this key into the worker once. Local connections stay on this computer and use an automatically assigned port.");
        }
        else if (!CoordinatorRole)
        {
            ImGui.TextWrapped(Service.LocalClientStatus);
            foreach (var candidate in Service.LocalCoordinators)
            {
                ImGui.PushID(candidate.PeerId.ToString());
                ImGui.TextWrapped($"{candidate.Name} · process {candidate.ProcessId}{(candidate.Connected ? " · already connected" : "")}");
                var wrongPeer = Settings.ExpectedRemotePeerId.HasValue && Settings.ExpectedRemotePeerId != candidate.PeerId;
                ImGui.BeginDisabled(Service.PairingEnabled || EditingLocked || candidate.Connected || wrongPeer
                    || !Service.HasHostedDeviceLink && Settings.PairingKey.Length == 0);
                if (TraderStyle.PrimaryButton("Connect to this instance")) plugin.QueueAction(() => Service.ConnectLocal(candidate));
                ImGui.EndDisabled();
                if (wrongPeer) ImGui.TextDisabled("Different from your remembered client.");
                ImGui.PopID();
            }
        }
        if (!Service.HasHostedDeviceLink && !Service.HasTrustedPeer && ImGui.CollapsingHeader("Use a store-backed trusted invitation instead"))
            DrawTrustedDevices();
    }
}
