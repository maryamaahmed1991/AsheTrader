using AsheTrader.Core.Networking;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

public sealed partial class WorkflowPanel
{
    private string deviceCode = "";
    private void DrawTrustedDevices()
    {
        if (TraderStyle.BeginCard("TrustedDevices"))
        {
            TraderStyle.Guide("Trusted clients", "Pair once to reconnect automatically and share private inventory. Transfer jobs run when both clients are ready.");
            if (Service.HasTrustedPeer || Service.HasHostedDeviceLink)
            {
                var automatic = Settings.AutoConnect;
                if (TraderStyle.Toggle("Connect automatically when the plugin loads", ref automatic))
                { Settings.AutoConnect = automatic; plugin.Save(); if (automatic) plugin.QueueAction(Service.ReconnectTrustedPc); else plugin.QueueAction(Service.Disconnect); }
                var resume = Settings.ResumeAfterReconnect;
                if (TraderStyle.Toggle("Recover a running transfer after a brief disconnect", ref resume))
                { Settings.ResumeAfterReconnect = resume; plugin.Save(); }
                TraderStyle.HelpText("Recovery behavior", "Brief disconnects can recover automatically. Reloading the plugin leaves saved jobs paused until you resume them.");
                if (!Service.Connected && TraderStyle.SecondaryButton("Reconnect now")) plugin.QueueAction(Service.ReconnectTrustedPc);
                if (Service.Connected && TraderStyle.SecondaryButton("Disconnect for this session")) plugin.QueueAction(Service.Disconnect);
                ImGui.TextWrapped(Service.InventorySyncStatus);
                if (Service.RemoteInventorySyncedAt is { } synced) UiTone.Wrapped(TraderStyle.Muted, $"Other client’s cache retrieved {synced.ToLocalTime():g}");
                ImGui.BeginDisabled(!Service.Connected);
                if (TraderStyle.SecondaryButton("Refresh private inventory")) plugin.QueueAction(Service.RefreshPrivateInventory);
                ImGui.EndDisabled();
                ImGui.BeginDisabled(LocalActionRunning || HasUnfinishedJob || Service.HasQueuedTransfer || Service.DeviceSetupBusy);
                if (TraderStyle.ConfirmButton("ForgetTrustedPc", "Forget this device link…", "Forget this PC?", "Remove pairing and saved private inventory. Hosted links are revoked for both PCs. Friend store access is separate.", "Forget PC")) plugin.QueueAction(Service.ForgetTrustedPc);
                ImGui.EndDisabled();
            }
            else
            {
                ImGui.BeginDisabled(LocalActionRunning || HasUnfinishedJob || Service.DeviceSetupBusy);
                var name = Settings.PeerName;
                TraderStyle.FieldLabel("This client’s name");
                if (ImGui.InputText("##ClientName", ref name, 80)) { Settings.PeerName = name; plugin.Save(); }
                ImGui.BeginDisabled(plugin.Store.Owner == null);
                if (TraderStyle.PrimaryButton("Add another PC")) plugin.QueueAction(Service.CreateDeviceInvitation);
                ImGui.EndDisabled();
                if (plugin.Store.Owner == null) UiTone.Wrapped(TraderStyle.Muted, "Create the invitation on your store owner client, or use manual pairing below.");
                TraderStyle.FieldLabel("Trusted-client invitation");
                ImGui.InputText("##TrustedInvitation", ref deviceCode, 4096, ImGuiInputTextFlags.Password);
                DeviceInvitation? invite = null;
                if (deviceCode.Length > 0)
                {
                    try { invite = DeviceInvitation.Parse(deviceCode); ImGui.TextWrapped($"Coordinator: {invite.HostName} · service: {new Uri(invite.Url).Host}"); }
                    catch (Exception ex) { UiTone.Wrapped(UiTone.Warning, ex.Message); }
                }
                ImGui.BeginDisabled(invite == null);
                if (TraderStyle.PrimaryButton("Trust and connect")) { var code = deviceCode; deviceCode = ""; plugin.QueueAction(() => Service.JoinDevice(code)); }
                ImGui.EndDisabled(); ImGui.EndDisabled();
            }
            if (Service.DeviceInvitationCode.Length > 0)
            {
                if (TraderStyle.PrimaryButton("Copy one-time PC invitation")) ImGui.SetClipboardText(Service.DeviceInvitationCode);
                TraderStyle.NextAction("Hide code"); if (TraderStyle.ActionButton("Hide code")) plugin.QueueAction(Service.DismissDeviceInvitation);
            }
            if (Service.DeviceSetupStatus.Length > 0) UiTone.Status(Service.DeviceSetupStatus);
            TraderStyle.HelpText("Privacy & connectivity", "Private inventories sync directly between trusted PCs. Friends only see your published store selection. Live trades require a reachable local-network connection.");
        }
        TraderStyle.EndCard();
    }
}
