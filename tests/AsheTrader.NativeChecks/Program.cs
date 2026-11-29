using System.Runtime.InteropServices;
using AsheTrader.Store;
using FFXIVClientStructs.FFXIV.Component.GUI;

// Exercise the production dispatch through a controlled native vtable. No game process,
// signature resolution, hooks, UI interaction or inventory changes are involved.
internal static unsafe class Program
{
    private static int calls;
    private static bool validPayload;
    private static AtkEvent* original;

    [UnmanagedCallersOnly]
    private static void Receive(AtkEventListener* listener, AtkEventType type, int parameter, AtkEvent* evt, AtkEventData* data)
    {
        calls++;
        validPayload = listener != null && type == AtkEventType.ButtonClick && parameter == 11
            && evt != null && evt != original && data != null && data->MouseData.ButtonId == 0;
        if (evt != null) evt->Param = 999; // Mutation must not touch the registered event.
    }

    private static void Main()
    {
        var vtable = stackalloc nint[3];
        vtable[2] = (nint)(delegate* unmanaged<AtkEventListener*, AtkEventType, int, AtkEvent*, AtkEventData*, void>)&Receive;
        var listener = new AtkEventListener();
        *(nint*)&listener = (nint)vtable;
        var evt = new AtkEvent { Listener = &listener, Param = 11 };
        evt.State.EventType = AtkEventType.ButtonClick;
        original = &evt;
        Check(NativeMannequinEvents.DispatchButton(&listener, &evt) && calls == 1 && validPayload && evt.Param == 11, "non-null event data and copied event reach native handler");
        Check(!NativeMannequinEvents.DispatchButton(null, &evt), "null expected listener rejected");
        Check(!NativeMannequinEvents.DispatchButton(&listener, null), "null event rejected");
        var other = new AtkEventListener();
        Check(!NativeMannequinEvents.DispatchButton(&other, &evt), "different listener rejected");
        evt.State.EventType = AtkEventType.MouseDown;
        Check(!NativeMannequinEvents.DispatchButton(&listener, &evt), "unrelated event rejected");
        evt.State.EventType = AtkEventType.ButtonClick; evt.Param = uint.MaxValue;
        Check(!NativeMannequinEvents.DispatchButton(&listener, &evt) && calls == 1, "invalid parameter rejected without native dispatch");
        Console.WriteLine("6 native dispatch checks passed.");
    }
    private static void Check(bool condition, string description)
    { if (!condition) throw new Exception(description); Console.WriteLine("PASS: " + description); }
}
