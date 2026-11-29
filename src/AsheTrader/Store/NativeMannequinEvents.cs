using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AsheTrader.Store;

internal static unsafe class NativeMannequinEvents
{
    internal static bool DispatchButton(AtkEventListener* expected, AtkEvent* registered, Action<string>? trace = null)
    {
        if (expected == null || registered == null || registered->Listener != expected
            || registered->State.EventType != AtkEventType.ButtonClick || registered->Param > int.MaxValue) return false;
        // MerchantSetting reads MouseData.ButtonId at eventData+6. Null eventData caused
        // the reported 0.8.1.7 access violation. Dispatch a copy; the handler may rebuild UI nodes.
        var copy = *registered;
        var data = new AtkEventData();
        var parameter = (int)copy.Param;
        trace?.Invoke($"button dispatch begin; parameter={parameter}; eventData=present; listener=verified");
        expected->ReceiveEvent(AtkEventType.ButtonClick, parameter, &copy, &data);
        trace?.Invoke($"button dispatch returned; parameter={parameter}");
        return true;
    }
}
