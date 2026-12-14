using AsheTrader.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AsheTrader.Workflow.Native;

public sealed partial class GameWorkflowExecutor
{
    private readonly RetainerListExitGate retainerListExit = new();
    private bool startupRetainerListExitEntered;
    private bool startupRequiresAttention;

    private bool PrepareExistingRetainerList()
    {
        // Ordinary operations pay no wait or extra IPC cost when the list is absent.
        if (!retainerListExit.Started && !StartupWindowVisible("RetainerList")) return true;
        // Dependency reads can fail before the gate sees its first snapshot.
        // Keep that failure inside the same bounded startup/attention handling.
        startupRetainerListExitEntered = true;
        var arState = ar.GetStatus();
        var state = new RetainerListExitState
        {
            ExpectedCharacterId = operation!.Kind == GameOperationKind.Login ? Plugin.PlayerState.ContentId : operation.CharacterId,
            CharacterId = Plugin.PlayerState.ContentId,
            TerritoryId = Plugin.ClientState.TerritoryType,
            PlayerReady = PlayerReady,
            ListVisible = StartupWindowVisible("RetainerList"),
            ListReady = NativeRetainers.HasRetainerList,
            BellOccupied = Plugin.Condition[ConditionFlag.OccupiedSummoningBell],
            RetainerMenu = StartupWindowVisible("SelectString"),
            RetainerInventory = NativeRetainers.HasRetainerInventory || StartupWindowVisible("InventoryRetainer") || StartupWindowVisible("InventoryRetainerLarge"),
            TransferProgress = HasVisibleStorageProgress(),
            Talk = StartupWindowVisible("Talk"),
            Numeric = StartupWindowVisible("InputNumeric"),
            Trade = StartupWindowVisible("Trade"),
            Confirmation = StartupWindowVisible("SelectYesno"),
            Cutscene = NativeRetainers.HasActiveCutscene,
            AutoRetainerReady = arState.Ready,
            AutoRetainerBusy = arState.Busy != false,
            AutoRetainerMultiMode = arState.MultiModeEnabled != false,
            LifestreamBusy = LifestreamBusy(),
        };
        var decision = retainerListExit.Observe(Environment.TickCount64, state);
        switch (decision)
        {
            case RetainerListExitDecision.Inactive:
                startupRetainerListExitEntered = false;
                return true;
            case RetainerListExitDecision.Complete:
                Trace($"startup retainer-list exit complete; attempts={retainerListExit.Attempts}; character={state.CharacterId}; territory={state.TerritoryId}");
                retainerListExit.Reset();
                startupRetainerListExitEntered = false;
                return true;
            case RetainerListExitDecision.CloseList:
                AcquireAutoRetainerSuppression();
                Trace($"startup retainer-list exit requested; attempt={retainerListExit.Attempts}; character={state.CharacterId}; territory={state.TerritoryId}");
                NativeRetainers.CloseList(Trace);
                Status = "Closing the idle retainer list before continuing…";
                break;
            case RetainerListExitDecision.Wait:
                Status = $"Preparing to continue: {retainerListExit.Reason}";
                break;
            case RetainerListExitDecision.Blocked:
            case RetainerListExitDecision.TimedOut:
                startupRequiresAttention = true;
                throw new InvalidOperationException($"Could not safely leave the existing retainer list: {retainerListExit.Reason} Close the remaining window, then continue the delivery. No item movement was issued.");
        }
        actionAfter = Environment.TickCount64 + 100;
        return false;
    }

    private void AcquireAutoRetainerSuppression()
    {
        if (restoreArSuppression || Plugin.PluginInterface.GetIpcSubscriber<bool>("AutoRetainer.GetSuppressed").InvokeFunc()) return;
        Plugin.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(true);
        restoreArSuppression = true;
    }

    private static unsafe bool StartupWindowVisible(string name)
    {
        var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible;
    }
}
