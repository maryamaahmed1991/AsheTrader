using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Conditions;

namespace AsheTrader.Integrations;

/// <summary>A detached, read-only copy of the AutoRetainer fields used by Ashe's Trader.</summary>
internal sealed record AutoRetainerCharacterSnapshot(
    ulong ContentId,
    string Name,
    string World,
    int ServiceAccount,
    uint Gil,
    uint InventorySpace,
    int Ceruleum)
{
    public ulong? FreeCompanyId { get; init; }
    public string FreeCompanyName { get; init; } = "";
    public uint? FreeCompanyCredits { get; init; }
    public DateTimeOffset? FreeCompanyCreditsObservedAt { get; init; }
}

/// <summary>Unknown state values stay null so callers cannot mistake missing IPC for an idle plugin.</summary>
internal sealed record AutoRetainerStatus(bool Ready, bool? Busy, bool? MultiModeEnabled, string? Error);

/// <summary>
/// Optional AutoRetainer integration. Call from a framework update or through IFramework.RunOnFrameworkThread.
/// Uses explicit IPC for the optional completion handoff; never edits AR configuration or retains mutable objects.
/// </summary>
internal sealed class AutoRetainerClient(
    IDalamudPluginInterface pluginInterface,
    IFramework framework,
    IPluginLog log)
{
    public AutoRetainerStatus GetStatus()
    {
        if (!CanCall(out var error))
            return new(false, null, null, error);

        try
        {
            pluginInterface.GetIpcSubscriber<object>("AutoRetainer.Init").InvokeAction();
        }
        catch (Exception)
        {
            return new(false, null, null, "AutoRetainer is unavailable or its IPC is not ready.");
        }

        bool? busy = null;
        bool? multiMode = null;
        var unavailable = new List<string>();
        try
        {
            busy = pluginInterface.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy").InvokeFunc();
        }
        catch (Exception)
        {
            unavailable.Add("busy state");
        }

        try
        {
            multiMode = pluginInterface.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled").InvokeFunc();
        }
        catch (Exception)
        {
            unavailable.Add("multi-mode state");
        }

        return new(true, busy, multiMode, unavailable.Count == 0
            ? null
            : $"AutoRetainer is available, but its {string.Join(" and ", unavailable)} IPC is unavailable.");
    }

    public string[] GetOwnedRetainerNames(ulong characterId)
    {
        if (!CanCall(out var error)) throw new InvalidOperationException(error);
        var data = pluginInterface.GetIpcSubscriber<ulong, RetainerRosterWireData?>("AutoRetainer.GetOfflineCharacterData").InvokeFunc(characterId);
        if (data?.CID != characterId || data.RetainerData is not { Count: > 0 and <= 10 } retainers
            || retainers.Any(r => r.RetainerID == 0 || string.IsNullOrWhiteSpace(r.Name)))
            throw new InvalidOperationException("AutoRetainer has no complete retainer roster for this character. Visit a summoning bell once, then try registration again.");
        return retainers.Select(r => r.Name!).Distinct(StringComparer.Ordinal).ToArray();
    }
    private sealed class RetainerRosterWireData
    {
        public ulong CID { get; set; }
        public List<RetainerNameWireData>? RetainerData { get; set; }
    }
    private sealed class RetainerNameWireData
    {
        public ulong RetainerID { get; set; }
        public string? Name { get; set; }
    }

    public bool TryGetCharacters(out IReadOnlyList<AutoRetainerCharacterSnapshot> characters, out string error)
    {
        characters = Array.Empty<AutoRetainerCharacterSnapshot>();
        if (!CanCall(out error))
            return false;

        try
        {
            pluginInterface.GetIpcSubscriber<object>("AutoRetainer.Init").InvokeAction();
            var contentIds = pluginInterface.GetIpcSubscriber<List<ulong>>("AutoRetainer.GetRegisteredCIDs").InvokeFunc();
            if (contentIds is null)
            {
                error = "AutoRetainer returned no character collection. Its IPC may be incompatible.";
                return false;
            }

            Dictionary<ulong, CompanyWireData>? companies = null;
            try { companies = pluginInterface.GetIpcSubscriber<Dictionary<ulong, CompanyWireData>>("AutoRetainer.GetConfig.FCData").InvokeFunc(); }
            catch (Exception ex) { log.Debug(ex, "Optional AutoRetainer FC cache is unavailable"); }
            var imported = new List<AutoRetainerCharacterSnapshot>(contentIds.Count);
            foreach (var contentId in contentIds.Distinct())
            {
                if (contentId == 0)
                    continue;

                // Dalamud CallGateChannel.InvokeFunc converts a different return type through JSON.
                // A small DTO therefore produces a detached copy without depending on AutoRetainerAPI
                // or ECommons. Requesting object instead would produce a JObject, not an AR instance.
                // Upstream: goatcorp/Dalamud, Dalamud/Plugin/Ipc/Internal/CallGateChannel.cs.
                var data = pluginInterface.GetIpcSubscriber<ulong, CharacterWireData?>(
                    "AutoRetainer.GetOfflineCharacterData").InvokeFunc(contentId);

                // A record can disappear between roster discovery and reading its data.
                if (data is null)
                    continue;

                if (data.CID != contentId || string.IsNullOrWhiteSpace(data.Name)
                    || string.IsNullOrWhiteSpace(data.World) || data.ServiceAccount is null
                    || data.Gil is null || data.InventorySpace is null || data.Ceruleum is null)
                {
                    error = "AutoRetainer returned an incomplete or incompatible character record. No characters were imported.";
                    return false;
                }

                var company = data.FCID.HasValue ? companies?.GetValueOrDefault(data.FCID.Value) : null;
                DateTimeOffset? companyObserved = null;
                if (company?.FCPointsLastUpdate is > 0 and <= 253402300799999)
                    companyObserved = DateTimeOffset.FromUnixTimeMilliseconds(company.FCPointsLastUpdate);
                imported.Add(new(
                    contentId, data.Name, data.World, data.ServiceAccount.Value,
                    data.Gil.Value, data.InventorySpace.Value, data.Ceruleum.Value)
                {
                    FreeCompanyId = data.FCID, FreeCompanyName = company?.Name ?? "",
                    FreeCompanyCredits = company?.FCPoints is >= 0 and <= uint.MaxValue ? (uint)company.FCPoints : null,
                    FreeCompanyCreditsObservedAt = companyObserved,
                });
            }

            characters = imported.AsReadOnly();
            error = string.Empty;
            return true;
        }
        catch (Exception exception)
        {
            log.Debug(exception, "AutoRetainer character import failed.");
            error = "Could not read AutoRetainer characters. Check that AutoRetainer is loaded and compatible; details are in the plugin log.";
            return false;
        }
    }

    /// <summary>Requests a relog only when AutoRetainer reports idle and its own multi-mode is disabled.</summary>
    public bool TryRelog(string nameAtWorld, out string error)
    {
        if (!CanCall(out error))
            return false;

        if (string.IsNullOrWhiteSpace(nameAtWorld))
        {
            error = "Select a character before requesting a relog.";
            return false;
        }

        var status = GetStatus();
        if (!status.Ready || status.Busy is null || status.MultiModeEnabled is null)
        {
            error = status.Error ?? "AutoRetainer's state could not be verified.";
            return false;
        }

        if (status.Busy.Value || status.MultiModeEnabled.Value)
        {
            error = "Wait for AutoRetainer to finish and disable its multi-mode before starting an Ashe's Trader relog.";
            return false;
        }

        if (!TryGetCharacters(out var characters, out error))
            return false;

        var requested = nameAtWorld.Trim();
        var character = characters.FirstOrDefault(candidate =>
            string.Equals($"{candidate.Name}@{candidate.World}", requested, StringComparison.OrdinalIgnoreCase));
        if (character is null)
        {
            error = "The selected character is not in AutoRetainer's registered character list.";
            return false;
        }

        try
        {
            // CanAutoLogin and the Relog IPC are title-screen-only. The documented command
            // supports in-game character switching as well; its handler matches the exact roster spelling.
            // Dispatch means requested, not completed: the workflow waits for the actual target CID.
            var loggedIn = Plugin.ClientState.IsLoggedIn;
            var playerReady = Plugin.ObjectTable.LocalPlayer != null
                && !Plugin.Condition[ConditionFlag.BetweenAreas] && !Plugin.Condition[ConditionFlag.BetweenAreas51];
            return AutoRetainerRelogRequest.TryQueue($"{character.Name}@{character.World}", loggedIn, playerReady,
                () => pluginInterface.GetIpcSubscriber<bool>("AutoRetainer.PluginState.CanAutoLogin").InvokeFunc(),
                command => Plugin.CommandManager.ProcessCommand(command), out error);
        }
        catch (Exception exception)
        {
            log.Debug(exception, "AutoRetainer relog request failed.");
            error = "Could not request the AutoRetainer character switch. Check AutoRetainer and the plugin log.";
            return false;
        }
    }

    public bool TryDisableMultiMode(out string error)
    {
        if (!CanCall(out error)) return false;
        var status = GetStatus();
        if (!status.Ready || status.MultiModeEnabled == null) { error = "AutoRetainer's Multi Mode state is unavailable."; return false; }
        try
        {
            if (status.MultiModeEnabled == true)
                pluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetMultiModeEnabled").InvokeAction(false);
            if (pluginInterface.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled").InvokeFunc())
            { error = "AutoRetainer has not disabled Multi Mode."; return false; }
            error = ""; return true;
        }
        catch (Exception e) { log.Warning(e, "Could not pause AutoRetainer Multi Mode"); error = "AutoRetainer IPC could not pause Multi Mode."; return false; }
    }

    public bool TryEnableMultiMode(out string error)
    {
        if (!CanCall(out error)) return false;
        var status = GetStatus();
        if (!status.Ready || status.Busy != false || status.MultiModeEnabled == null)
        { error = status.Error ?? "AutoRetainer is not ready and idle."; return false; }
        try
        {
            if (pluginInterface.GetIpcSubscriber<bool>("AutoRetainer.GetSuppressed").InvokeFunc())
            { error = "AutoRetainer is still suppressed by another operation."; return false; }
            if (status.MultiModeEnabled != true)
                pluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetMultiModeEnabled").InvokeAction(true);
            if (!pluginInterface.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled").InvokeFunc())
            { error = "AutoRetainer did not enable Multi Mode."; return false; }
            error = ""; return true;
        }
        catch (Exception ex) { log.Warning(ex, "AutoRetainer completion handoff failed"); error = "AutoRetainer IPC could not enable Multi Mode."; return false; }
    }

    private bool CanCall(out string error)
    {
        if (framework.IsFrameworkUnloading)
        {
            error = "The game framework is unloading.";
            return false;
        }

        if (!framework.IsInFrameworkUpdateThread)
        {
            error = "AutoRetainer operations must run on the game framework thread.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    // Names and nullable types are deliberate: unknown fields from AR are ignored, and missing
    // required fields stay null instead of silently becoming believable zero-value snapshots.
    private sealed class CharacterWireData
    {
        public ulong? FCID { get; set; }
        public ulong? CID { get; set; }
        public string? Name { get; set; }
        public string? World { get; set; }
        public int? ServiceAccount { get; set; }
        public uint? Gil { get; set; }
        public uint? InventorySpace { get; set; }
        public int? Ceruleum { get; set; }
    }

    private sealed class CompanyWireData
    {
        public string? Name { get; set; }
        public long? FCPoints { get; set; }
        public long FCPointsLastUpdate { get; set; }
    }
}
