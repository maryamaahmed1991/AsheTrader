using System.Numerics;
using System.Text;
using AsheTrader.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Excel;
using Lumina.Text.ReadOnly;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AsheTrader.Workflow.Native;

internal sealed record RetainerIdentity(ulong Id, string Name, bool Available);
internal sealed record NativeBagSlot(InventoryType Container, int Slot, uint ItemId, bool HighQuality, uint Quantity, uint StackSize, bool Movable);
internal sealed record ItemInventory(uint Quantity, uint Capacity, uint StackSize, Dictionary<ItemKey, ulong> AllItems, IReadOnlyList<NativeBagSlot> Slots)
{
    public uint FreeSlots { get; init; }
}

/// <summary>Version-sensitive native actions. Each caller must run on the framework thread.</summary>
internal static unsafe class NativeRetainers
{
    private static readonly InventoryType[] Bags = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private static readonly InventoryType[] RetainerBags = [InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4, InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7];

    public static AtkUnitBase* Ready(string name)
    {
        var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
        return addon != null && addon->IsReady && addon->IsVisible ? addon : null;
    }

    public static bool HasUnrelatedModal => Ready("SelectYesno") != null || Ready("Trade") != null;
    public static bool HasNumeric => Ready("InputNumeric") != null;
    public static bool HasPendingInventoryOperations
    {
        get
        {
            var manager = InventoryManager.Instance();
            if (manager == null) return true;
            foreach (ref var entry in manager->PendingOperations) if (!entry.IsEmpty) return true;
            return false;
        }
    }
    public static bool HasRetainerList => Ready("RetainerList") != null;
    public static bool HasRetainerMenu => Ready("SelectString") != null;
    public static bool HasRetainerInventory => AgentRetainer.Instance() != null && AgentRetainer.Instance()->IsAgentActive();
    public static bool HasVisibleRetainerInventory => HasRetainerInventory && (Ready("InventoryRetainer") != null || Ready("InventoryRetainerLarge") != null);
    public static bool HasActiveCutscene => Plugin.Condition[ConditionFlag.WatchingCutscene]
        || Plugin.Condition[ConditionFlag.WatchingCutscene78] || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent];
    public static bool BellInteractionBlocked => HasNumeric || HasUnrelatedModal || HasRetainerList || HasRetainerMenu
        || HasRetainerInventory || Ready("Talk") != null
        || Plugin.Condition[ConditionFlag.Occupied] || Plugin.Condition[ConditionFlag.OccupiedInEvent]
        || Plugin.Condition[ConditionFlag.OccupiedInQuestEvent] || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]
        || Plugin.Condition[ConditionFlag.Casting] || Plugin.Condition[ConditionFlag.Jumping]
        || Plugin.Condition[ConditionFlag.LoggingOut] || HasActiveCutscene
        || ActionManager.Instance() == null || ActionManager.Instance()->AnimationLock > 0;

    public static bool HasExpectedRetainerTalk(RetainerIdentity expected) => ExpectedRetainerTalkKind(expected) != RetainerTalkKind.None;

    private static RetainerTalkKind ExpectedRetainerTalkKind(RetainerIdentity expected)
    {
        if (HasActiveCutscene || HasNumeric || HasUnrelatedModal) return RetainerTalkKind.None;
        var talk = (AddonTalk*)Ready("Talk");
        if (talk == null || !Plugin.Condition[ConditionFlag.OccupiedSummoningBell]) return RetainerTalkKind.None;
        var manager = RetainerManager.Instance();
        var active = manager == null ? null : manager->GetActiveRetainer();
        if (expected.Id == 0 || active == null || active->RetainerId != expected.Id) return RetainerTalkKind.None;
        var speaker = TalkNodeText(talk->AtkTextNode220);
        var reminder = string.IsNullOrWhiteSpace(speaker)
            ? Plugin.DataManager.GetExcelSheet<RetainerDialogueRow>(name: RetainerTalkPolicy.DialogueSheet)
                .GetRowOrDefault(RetainerTalkPolicy.JobReminderRow)?.Text.ExtractText()
            : null;
        return RetainerTalkPolicy.Classify(expected.Name, speaker, TalkNodeText(talk->AtkTextNode228), reminder);
    }

    private static string? TalkNodeText(AtkTextNode* node) => node == null || node->NodeText.StringPtr.Value == null
        ? null : SeString.Parse(node->NodeText.StringPtr.Value).TextValue;

    public static bool AdvanceRetainerTalk(RetainerIdentity expected, Action<string>? trace = null)
    {
        var kind = ExpectedRetainerTalkKind(expected);
        if (kind == RetainerTalkKind.None) return false;
        VerifyRetainer(expected.Id);
        var addon = Ready("Talk");
        var stage = AtkStage.Instance();
        if (addon == null || stage == null) return false;
        // The Talk event sequence used by ECommons' AddonMaster.Talk. Only the
        // verified retainer's greeting/farewell or recognized job reminder is eligible.
        var evt = new AtkEvent
        {
            Listener = (AtkEventListener*)addon,
            Target = &stage->AtkEventTarget,
            State = new() { StateFlags = (AtkEventStateFlags)132 },
        };
        var data = new AtkEventData();
        Trace(trace, $"action Talk advance begin; retainer={expected.Id}; kind={kind}; reminderRow={(kind == RetainerTalkKind.JobReminder ? RetainerTalkPolicy.JobReminderRow : 0)}");
        addon->ReceiveEvent(AtkEventType.MouseDown, 0, &evt, &data);
        addon->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        addon->ReceiveEvent(AtkEventType.MouseUp, 0, &evt, &data);
        Trace(trace, "action Talk advance dispatched; awaiting observed UI change");
        return true;
    }

    public static string DescribeStorageUi()
    {
        string[] names = ["RetainerList", "Talk", "SelectString", "InventoryRetainer", "InventoryRetainerLarge", "RetainerItemTransferProgress", "InputNumeric", "SelectYesno", "Trade"];
        var visible = names.Where(name => Ready(name) != null).ToArray();
        return $"Ready windows: {(visible.Length == 0 ? "none" : string.Join(", ", visible))}; summoning-bell occupied: {Plugin.Condition[ConditionFlag.OccupiedSummoningBell]}";
    }

    /// <summary>Bounded read-only state for a user-requested troubleshooting report. No dialogue body or chat.</summary>
    public static IReadOnlyList<string> CaptureDiagnosticState(RetainerIdentity? expected, uint? menuRow, bool includeInventoryPages)
    {
        var lines = new List<string>();
        try
        {
            string[] names = ["RetainerList", "Talk", "SelectString", "InventoryRetainer", "InventoryRetainerLarge", "Inventory", "InventoryLarge", "InventoryExpansion", "RetainerItemTransferProgress", "InputNumeric", "SelectYesno", "Trade"];
            var addonStates = new List<string>();
            foreach (var name in names)
            {
                var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
                addonStates.Add(addon == null ? $"{name}=absent" : $"{name}=visible:{addon->IsVisible},ready:{addon->IsReady},values:{addon->AtkValuesCount}");
            }
            lines.Add("windows " + string.Join("; ", addonStates));
            var numeric = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("InputNumeric").Address;
            if (numeric != null && numeric->IsVisible)
                lines.Add(QuantityOwnershipDiagnostic(numeric, QuantityInventoryRoots(deposit: true)));
            var manager = RetainerManager.Instance();
            var active = manager == null ? null : manager->GetActiveRetainer();
            lines.Add($"retainer expected={expected?.Id.ToString() ?? "none"} name={DiagnosticText(expected?.Name)}; active={(active == null ? "none" : active->RetainerId.ToString())}; lastSelected={(manager == null ? "none" : manager->LastSelectedRetainerId.ToString())}; rosterReady={manager != null && manager->IsReady}; bellOccupied={Plugin.Condition[ConditionFlag.OccupiedSummoningBell]}; inventoryAgentActive={HasRetainerInventory}");
            var talk = (AddonTalk*)Ready("Talk");
            if (talk != null && Plugin.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                var speaker = talk->AtkTextNode220;
                var name = speaker == null || speaker->NodeText.StringPtr.Value == null ? null : SeString.Parse(speaker->NodeText.StringPtr.Value).TextValue;
                lines.Add($"talk speaker={DiagnosticText(name)}; expectedSpeakerMatch={expected != null && string.Equals(name?.Trim(), expected.Name.Trim(), StringComparison.Ordinal)}; recognizedKind={(expected == null ? RetainerTalkKind.None : ExpectedRetainerTalkKind(expected))}");
            }
            if (menuRow.HasValue)
            {
                var expectedText = MenuMatchText(menuRow.Value);
                var allowSuffix = menuRow.Value == 2378;
                lines.Add($"menu expectedRow={menuRow.Value}; text={DiagnosticText(expectedText)}; length={expectedText.Length}; rule={(allowSuffix ? "unique localized prefix" : "exact")}");
                var menu = (AddonSelectString*)Ready("SelectString");
                if (menu == null) lines.Add("menu entries unavailable: SelectString is absent, hidden or not ready");
                else if (!Plugin.Condition[ConditionFlag.OccupiedSummoningBell]) lines.Add("menu entries omitted: no owned summoning-bell interaction");
                else
                {
                    var count = menu->PopupMenu.PopupMenu.EntryCount;
                    lines.Add($"menu entryCount={count}");
                    if (count is >= 0 and <= 40)
                    {
                        for (var index = 0; index < count; index++)
                        {
                            var pointer = menu->PopupMenu.PopupMenu.EntryNames[index].Value;
                            var value = pointer == null ? null : SeString.Parse(pointer).TextValue.Trim();
                            var matches = value != null && (allowSuffix ? value.StartsWith(expectedText, StringComparison.Ordinal) : value.Equals(expectedText, StringComparison.Ordinal));
                            lines.Add($"menu[{index}] text={DiagnosticText(value)}; length={value?.Length ?? 0}; matches={matches}");
                        }
                    }
                    else lines.Add("menu entries omitted: layout count outside supported range 0..40");
                }
            }
            if (includeInventoryPages)
            {
                var inventory = InventoryManager.Instance();
                if (inventory == null) lines.Add("inventory manager unavailable");
                else foreach (var type in Bags.Concat(RetainerBags))
                {
                    var page = inventory->GetInventoryContainer(type);
                    lines.Add(page == null ? $"inventory {type}=absent" : $"inventory {type}: loaded={page->IsLoaded}; size={page->Size}");
                }
            }
        }
        catch (Exception exception) { lines.Add($"diagnostic state unavailable: {exception.GetType().Name}: {DiagnosticText(exception.Message)}"); }
        return lines;
    }

    internal static string DiagnosticText(string? value)
    {
        if (value == null) return "<null>";
        var text = new StringBuilder("\"");
        foreach (var character in value.Take(160))
        {
            if (char.IsControl(character)) text.Append($"\\u{(int)character:X4}");
            else if (character is '\\' or '"') text.Append('\\').Append(character);
            else text.Append(character);
        }
        if (value.Length > 160) text.Append("…");
        return text.Append('"').ToString();
    }

    private static void Trace(Action<string>? trace, string message)
    {
        try { trace?.Invoke(message); } catch { /* Diagnostics must not change gameplay outcomes. */ }
    }

    // A slot list is only needed when choosing a source for an actual move.
    // Pollers may lend their own scratch tally. All slots are read every time,
    // and RetainerTransferConfirmation copies its baseline before dispatch.
    public static ItemInventory ReadBags(uint itemId, bool hq, bool includeSlots = false, Dictionary<ItemKey, ulong>? scratch = null)
        => Read(Bags, itemId, hq, includeSlots, scratch);
    public static ItemInventory ReadRetainer(ulong expectedRetainer, uint itemId, bool hq, bool includeSlots = false, Dictionary<ItemKey, ulong>? scratch = null)
    {
        VerifyRetainer(expectedRetainer);
        if (!HasRetainerInventory) throw new InvalidOperationException("Retainer inventory is not open.");
        return Read(RetainerBags, itemId, hq, includeSlots, scratch);
    }

    internal static ItemInventory ReadContainers(InventoryType[] containers, uint itemId, bool hq, bool includeSlots = true, Dictionary<ItemKey, ulong>? scratch = null)
        => Read(containers, itemId, hq, includeSlots, scratch);

    private static ItemInventory Read(InventoryType[] containers, uint itemId, bool hq, bool includeSlots, Dictionary<ItemKey, ulong>? scratch)
    {
        var manager = InventoryManager.Instance();
        if (manager == null) throw new InvalidOperationException("Inventory manager is unavailable.");
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        var wanted = items.GetRowOrDefault(itemId);
        if (!wanted.HasValue || wanted.Value.StackSize == 0) throw new InvalidOperationException("The selected item is invalid.");
        var stackSize = wanted.Value.StackSize;
        var counts = scratch ?? new Dictionary<ItemKey, ulong>();
        counts.Clear();
        var slots = includeSlots ? new List<NativeBagSlot>() : null;
        ulong capacity = 0, quantity = 0;
        uint freeSlots = 0;
        foreach (var type in containers)
        {
            var container = manager->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded || container->Size is < 1 or > 1000)
                throw new InvalidOperationException("Inventory pages are not fully loaded.");
            for (var index = 0; index < container->Size; index++)
            {
                var slot = container->GetInventorySlot(index);
                if (slot == null) throw new InvalidOperationException("Inventory slot is unavailable.");
                if (slot->ItemId == 0) { capacity += stackSize; freeSlots++; continue; }
                if (slot->Quantity < 0) throw new InvalidDataException("Inventory quantity is invalid.");
                var key = new ItemKey(slot->ItemId, slot->IsHighQuality());
                counts[key] = checked(counts.GetValueOrDefault(key) + (uint)slot->Quantity);
                var match = key.ItemId == itemId && key.HighQuality == hq;
                if (slots == null && !match) continue;
                var row = match ? wanted : items.GetRowOrDefault(slot->ItemId);
                var movable = row.HasValue && !row.Value.IsUntradable && slot->SpiritbondOrCollectability == 0 && slot->GlamourId == 0 && (slot->Flags & ~InventoryItem.ItemFlags.HighQuality) == 0;
                slots?.Add(new(type, index, slot->ItemId, key.HighQuality, (uint)slot->Quantity, row?.StackSize ?? 1, movable));
                if (!match) continue;
                quantity += (uint)slot->Quantity;
                if (movable && slot->Quantity <= stackSize) capacity += stackSize - (uint)slot->Quantity;
            }
        }
        return new(checked((uint)quantity), (uint)Math.Min(uint.MaxValue, capacity), stackSize, counts,
            slots ?? (IReadOnlyList<NativeBagSlot>)Array.Empty<NativeBagSlot>()) { FreeSlots = freeSlots };
    }

    public static bool TryReadRoster(out IReadOnlyList<RetainerIdentity> roster, bool allowEmpty)
    {
        roster = [];
        var addon = Ready("RetainerList");
        if (addon == null) return false;
        var manager = RetainerManager.Instance();
        if (manager == null || !manager->IsReady) return false;
        var count = manager->GetRetainerCount();
        if (count == 0 && !allowEmpty) return false;
        if (count > 10) throw new InvalidDataException("Unsupported retainer roster size.");
        // Only use the early path once the visible list is populated too.
        // Selection still resolves the exact name and checks its enabled flag.
        if (!allowEmpty)
        {
            if (!Plugin.Condition[ConditionFlag.OccupiedSummoningBell] || addon->AtkValues == null || addon->AtkValuesCount < 103)
                return false;
            for (var i = 0; i < count; i++)
            {
                var name = addon->AtkValues[3 + 10 * i];
                if (name.Type is not (AtkValueType.String or AtkValueType.ManagedString)
                    || name.String.Value == null || *name.String.Value == 0) return false;
            }
        }
        var result = new List<RetainerIdentity>();
        for (uint index = 0; index < count; index++)
        {
            var retainer = manager->GetRetainerBySortedIndex(index);
            if (retainer == null || retainer->RetainerId == 0 || string.IsNullOrWhiteSpace(retainer->NameString))
                return false;
            result.Add(new(retainer->RetainerId, retainer->NameString, retainer->Available));
        }
        if (result.Select(x => x.Id).Distinct().Count() != result.Count) throw new InvalidDataException("Duplicate retainer identity.");
        roster = result;
        return true;
    }

    public static bool SelectRetainer(RetainerIdentity identity, Action<string>? trace = null)
    {
        var addon = Ready("RetainerList");
        if (addon == null) return false;
        // ReaderRetainerList upstream exposes ten entries at offset 3, stride 10.
        if (addon->AtkValues == null || addon->AtkValuesCount < 103) throw new InvalidOperationException("Retainer list layout is incompatible.");
        for (var index = 0; index < 10; index++)
        {
            var offset = 3 + index * 10;
            var nameValue = addon->AtkValues[offset];
            if (nameValue.Type != AtkValueType.String && nameValue.Type != AtkValueType.ManagedString) continue;
            if (nameValue.String.Value == null || !string.Equals(SeString.Parse(nameValue.String.Value).TextValue, identity.Name, StringComparison.Ordinal)) continue;
            var active = addon->AtkValues[offset + 8];
            if (active.Type != AtkValueType.Bool || !active.Bool) throw new InvalidOperationException($"Retainer {identity.Name} is inaccessible.");
            var values = stackalloc AtkValue[4];
            values[0] = new() { Type = AtkValueType.Int, Int = 2 };
            values[1] = new() { Type = AtkValueType.UInt, UInt = (uint)index };
            values[2] = default; values[3] = default;
            Trace(trace, $"action RetainerList select begin; retainer={identity.Id}; name={DiagnosticText(identity.Name)}; index={index}; callback=[2,{index},0,0]");
            var callbackResult = addon->FireCallback(4, values, true);
            Trace(trace, $"action RetainerList select dispatched; callbackReturn={callbackResult}; awaiting active retainer and menu");
            return true;
        }
        throw new InvalidOperationException("Expected retainer is absent from the current list.");
    }

    public static void VerifyRetainer(ulong expected)
    {
        var manager = RetainerManager.Instance();
        var active = manager == null ? null : manager->GetActiveRetainer();
        if (active == null || active->RetainerId != expected || manager->LastSelectedRetainerId != expected)
            throw new InvalidOperationException("The active retainer changed unexpectedly.");
    }

    public static bool SelectMenu(uint localizedAddonRow, ulong expected, Action<string>? trace = null)
    {
        VerifyRetainer(expected);
        if (!Plugin.Condition[ConditionFlag.OccupiedSummoningBell] || HasNumeric || HasUnrelatedModal)
            throw new InvalidOperationException("The summoning-bell interaction ended or another window prevents retainer menu selection.");
        var addon = (AddonSelectString*)Ready("SelectString");
        if (addon == null) return false;
        var text = MenuMatchText(localizedAddonRow);
        var count = addon->PopupMenu.PopupMenu.EntryCount;
        if (count is < 0 or > 40 || text.Length == 0) throw new InvalidOperationException("Retainer menu layout is incompatible.");
        var entries = new string?[count];
        for (var index = 0; index < count; index++)
        {
            var pointer = addon->PopupMenu.PopupMenu.EntryNames[index].Value;
            entries[index] = pointer == null ? null : SeString.Parse(pointer).TextValue;
        }
        var selected = RetainerMenuMatcher.FindUnique(entries, text, localizedAddonRow == 2378);
        if (selected < 0) return false;
        var value = new AtkValue { Type = AtkValueType.Int, Int = selected };
        Trace(trace, $"action SelectString begin; row={localizedAddonRow}; index={selected}; text={DiagnosticText(text)}; retainer={expected}; callback=[{selected}]");
        var callbackResult = addon->FireCallback(1, &value, true);
        Trace(trace, $"action SelectString dispatched; callbackReturn={callbackResult}; awaiting observed UI change");
        return true;
    }

    private static string MenuMatchText(uint rowId)
    {
        var localized = Plugin.DataManager.GetExcelSheet<Addon>().GetRow(rowId).Text;
        if (rowId != 2378) return localized.ExtractText().Trim();
        // Row 2378 contains an evaluated slot-count payload. ExtractText omits the number
        // but keeps its surrounding text, so it can never equal the rendered menu entry.
        // AutoRetainer uses the first localized text payload as the stable prefix.
        var prefix = SeString.Parse(localized.Data.Span).Payloads.OfType<TextPayload>().FirstOrDefault()?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(prefix)) throw new InvalidOperationException("The localized retainer storage label is unavailable.");
        return prefix;
    }

    public static bool BeginMove(ulong retainerId, NativeBagSlot slot, uint quantity, bool deposit, Action<string>? trace = null)
    {
        VerifyRetainer(retainerId);
        if (!HasVisibleRetainerInventory || HasNumeric || HasUnrelatedModal) throw new InvalidOperationException("The retainer inventory is not ready or another window prevents item movement.");
        VerifyMoveSource(slot, quantity, deposit);
        var partial = quantity < slot.Quantity;
        // The same native retrieve/retrieve-quantity commands used by reverse entrust,
        // exposed through FFXIVClientStructs rather than a separate signature hook.
        var callback = deposit ? (partial ? 4UL : 1UL) : (partial ? 3UL : 0UL);
        Trace(trace, $"action retainer move begin; deposit={deposit}; retainer={retainerId}; item={slot.ItemId}; hq={slot.HighQuality}; source={slot.Container}/{slot.Slot}; sourceQuantity={slot.Quantity}; requested={quantity}; callback={callback}");
        AgentRetainer.Instance()->HandleCallback((uint)slot.Slot, slot.Container, default, callback);
        Trace(trace, $"action retainer move dispatched; quantityDialogExpected={partial}; completion requires inventory deltas");
        return partial;
    }

    public static bool SubmitQuantity(ulong expected, NativeBagSlot pendingSource, uint quantity, bool deposit, Action<string>? trace = null)
    {
        VerifyRetainer(expected);
        var numeric = (AddonInputNumeric*)Ready("InputNumeric");
        if (numeric == null) return false;
        if (!Plugin.Condition[ConditionFlag.OccupiedSummoningBell] || !HasVisibleRetainerInventory || HasUnrelatedModal || HasActiveCutscene)
            throw new InvalidOperationException("The owned retainer interaction is no longer ready for its quantity dialog.");
        // A deposit's numeric window can block the player's inventory, while a withdrawal
        // is attached to retainer storage. AgentRetainer.GetAddonId alone is not ownership.
        var roots = QuantityInventoryRoots(deposit);
        Trace(trace, QuantityOwnershipDiagnostic((AtkUnitBase*)numeric, roots));
        if (!RetainerQuantityDialogPolicy.IsOwned(numeric->ParentId, numeric->BlockedParentId, roots,
                QuantityOwnerAncestors(numeric->ParentId, numeric->BlockedParentId)))
            throw new InvalidOperationException($"The quantity dialog's parents do not belong to the active inventory windows (parent={numeric->ParentId}, blockedParent={numeric->BlockedParentId}).");
        VerifyMoveSource(pendingSource, quantity, deposit);
        if (numeric->AtkValues == null || numeric->AtkValuesCount < 7
            || numeric->AtkValues[2].Type != AtkValueType.UInt || numeric->AtkValues[3].Type != AtkValueType.UInt
            || !RetainerQuantityDialogPolicy.LimitsMatch(quantity, pendingSource.Quantity, numeric->AtkValues[2].UInt, numeric->AtkValues[3].UInt))
            throw new InvalidOperationException("The retainer quantity dialog limits do not match the pending source stack.");
        var destination = deposit ? ReadRetainer(expected, pendingSource.ItemId, pendingSource.HighQuality)
            : ReadBags(pendingSource.ItemId, pendingSource.HighQuality);
        if (quantity > destination.Capacity)
            throw new InvalidOperationException("Receiving inventory space changed before the pending quantity could be submitted.");
        var value = new AtkValue { Type = AtkValueType.Int, Int = checked((int)quantity) };
        Trace(trace, $"action quantity begin; retainer={expected}; deposit={deposit}; amount={quantity}; source={pendingSource.Container}/{pendingSource.Slot}; sourceQuantity={pendingSource.Quantity}; destinationCapacity={destination.Capacity}; minimum={numeric->AtkValues[2].UInt}; maximum={numeric->AtkValues[3].UInt}");
        var callbackResult = numeric->FireCallback(1, &value, true);
        Trace(trace, $"action quantity dispatched; callbackReturn={callbackResult}; awaiting inventory deltas");
        return true;
    }

    private static void VerifyMoveSource(NativeBagSlot slot, uint quantity, bool deposit)
    {
        if (!(deposit ? Bags : RetainerBags).Contains(slot.Container))
            throw new InvalidOperationException("The pending source inventory does not match the retainer movement direction.");
        var manager = InventoryManager.Instance();
        var page = manager == null ? null : manager->GetInventoryContainer(slot.Container);
        if (page == null || !page->IsLoaded || slot.Slot < 0 || slot.Slot >= page->Size)
            throw new InvalidOperationException("The pending source inventory slot is not loaded.");
        var source = page->GetInventorySlot(slot.Slot);
        if (source == null || source->ItemId != slot.ItemId || source->IsHighQuality() != slot.HighQuality || source->Quantity != slot.Quantity
            || source->SpiritbondOrCollectability != 0 || source->GlamourId != 0 || (source->Flags & ~InventoryItem.ItemFlags.HighQuality) != 0
            || !slot.Movable || quantity == 0 || quantity > slot.Quantity || quantity > int.MaxValue)
            throw new InvalidOperationException("The source slot changed before the retainer movement.");
    }

    private static HashSet<uint> QuantityInventoryRoots(bool deposit)
    {
        var roots = new HashSet<uint>();
        string[] names = deposit
            ? ["InventoryRetainer", "InventoryRetainerLarge", "Inventory", "InventoryLarge", "InventoryExpansion"]
            : ["InventoryRetainer", "InventoryRetainerLarge"];
        foreach (var name in names)
        {
            var addon = Ready(name);
            if (addon != null && addon->Id != 0) roots.Add(addon->Id);
        }
        return roots;
    }

    private static Dictionary<uint, QuantityDialogAddon> QuantityOwnerAncestors(uint parentId, uint blockedParentId)
    {
        var result = new Dictionary<uint, QuantityDialogAddon>();
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return result;
        var pending = new Queue<uint>();
        pending.Enqueue(parentId); pending.Enqueue(blockedParentId);
        while (pending.TryDequeue(out var id) && result.Count < 32)
        {
            if (id == 0 || id > ushort.MaxValue || result.ContainsKey(id)) continue;
            var addon = manager->GetAddonById((ushort)id);
            if (addon == null || addon->Id != id) continue;
            result.Add(id, new(id, addon->ParentId, addon->HostId, addon->IsReady && addon->IsVisible));
            pending.Enqueue(addon->ParentId); pending.Enqueue(addon->HostId);
        }
        return result;
    }

    private static string QuantityOwnershipDiagnostic(AtkUnitBase* numeric, IReadOnlySet<uint> roots)
    {
        var retainer = AgentRetainer.Instance();
        var player = AgentInventory.Instance();
        return $"quantity ownership id={numeric->Id}; parent={numeric->ParentId}; blockedParent={numeric->BlockedParentId}; host={numeric->HostId}; retainerOwner={(retainer == null ? 0 : retainer->GetAddonId())}; playerOwner={(player == null ? 0 : player->GetAddonId())}; approvedInventoryRoots={string.Join(",", roots.Order())}";
    }

    public static void HideInventory(ulong expected, Action<string>? trace = null)
    {
        VerifyRetainer(expected);
        var agent = AgentRetainer.Instance();
        if (agent != null && agent->IsAgentActive())
        {
            Trace(trace, $"action retainer inventory hide begin; retainer={expected}");
            agent->Hide();
            Trace(trace, "action retainer inventory hide dispatched");
        }
    }

    public static bool TryCloseTransferProgress(ulong expected, Action<string>? trace = null)
    {
        VerifyRetainer(expected);
        var addon = Ready("RetainerItemTransferProgress");
        if (addon == null) return true;
        var button = addon->GetComponentButtonById(9);
        var expectedText = Plugin.DataManager.GetExcelSheet<Addon>().GetRow(13530).Text.ExtractText().Trim();
        if (button == null || button->ButtonTextNode == null || button->OwnerNode == null || !button->IsEnabled
            || !button->OwnerNode->AtkResNode.IsVisible() || !string.Equals(SeString.Parse(button->ButtonTextNode->NodeText.StringPtr.Value).TextValue.Trim(), expectedText, StringComparison.Ordinal))
            return false;
        var registered = button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var index = 0; registered != null && index < 64; registered = registered->NextEvent, index++)
        {
            if (registered->State.EventType != AtkEventType.ButtonClick || registered->Listener != (AtkEventListener*)addon) continue;
            var copy = *registered; var data = new AtkEventData();
            Trace(trace, $"action RetainerItemTransferProgress close begin; retainer={expected}; event={registered->Param}");
            registered->Listener->ReceiveEvent(AtkEventType.ButtonClick, checked((int)registered->Param), &copy, &data);
            Trace(trace, "action RetainerItemTransferProgress close dispatched");
            break;
        }
        return false;
    }

    public static void CloseList(Action<string>? trace = null)
    {
        var addon = Ready("RetainerList");
        if (addon == null) return;
        var value = new AtkValue { Type = AtkValueType.Int, Int = -1 };
        Trace(trace, "action RetainerList close begin; callback=[-1]");
        var callbackResult = addon->FireCallback(1, &value, true);
        Trace(trace, $"action RetainerList close dispatched; callbackReturn={callbackResult}");
    }

    public static IGameObject? FindBell()
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (player == null) return null;
        var name = Plugin.DataManager.GetExcelSheet<EObjName>().GetRow(2000401).Singular.ExtractText();
        var position = player.Position;
        IGameObject? nearest = null;
        var best = float.PositiveInfinity;
        foreach (var candidate in Plugin.ObjectTable)
        {
            if (candidate.ObjectKind is not (ObjectKind.EventObj or ObjectKind.HousingEventObject) || !candidate.IsTargetable) continue;
            var distance = Vector3.DistanceSquared(position, candidate.Position);
            if (distance >= best) continue;
            var candidateName = candidate.Name.TextValue;
            if (!candidateName.Equals(name, StringComparison.OrdinalIgnoreCase) && candidateName != "リテイナーベル") continue;
            nearest = candidate;
            best = distance;
        }
        return nearest;
    }

    public static void InteractBell(IGameObject bell, Action<string>? trace = null)
    {
        if (BellInteractionBlocked || Plugin.Condition[ConditionFlag.OccupiedSummoningBell])
            throw new InvalidOperationException("The game is occupied and cannot open a new summoning-bell interaction.");
        if (!bell.IsTargetable || Plugin.ObjectTable.LocalPlayer == null || Vector3.Distance(bell.Position, Plugin.ObjectTable.LocalPlayer.Position) > 4)
            throw new InvalidOperationException("Summoning bell is not within interaction range.");
        var targetSystem = TargetSystem.Instance();
        if (targetSystem == null) throw new InvalidOperationException("The game's target system is not ready.");
        Plugin.TargetManager.Target = bell;
        Trace(trace, $"action summoning-bell interaction begin; object={bell.GameObjectId}; distance={Vector3.Distance(bell.Position, Plugin.ObjectTable.LocalPlayer.Position):F2}");
        var result = targetSystem->InteractWithObject((NativeObject*)bell.Address, false);
        Trace(trace, $"action summoning-bell interaction dispatched; nativeReturn={result}; awaiting RetainerList");
    }
}

[Sheet]
internal readonly struct RetainerDialogueRow(ExcelPage page, uint offset, uint rowId) : IExcelRow<RetainerDialogueRow>
{
    public ExcelPage ExcelPage => page;
    public uint RowOffset => offset;
    public uint RowId => rowId;
    public ReadOnlySeString Text => page.ReadString(offset + 4, offset);
    public static RetainerDialogueRow Create(ExcelPage page, uint offset, uint rowId) => new(page, offset, rowId);
}
