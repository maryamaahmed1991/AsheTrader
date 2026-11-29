using System.Numerics;
using System.Text;
using AsheTrader.Core.Store;
using AsheTrader.Fuel;
using AsheTrader.Workflow.Native;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AsheTrader.Store;

/// <summary>Semantic UI actions: no guessed mannequin callback indices or agent offsets.</summary>
internal static unsafe class NativeMannequin
{
    private static string Text(byte* value) => value == null ? "" : SeString.Parse(value).TextValue;
    private static string Normalize(string value) => value.Trim().TrimEnd('.').ToLowerInvariant();
    public static bool IsMannequin(IGameObject target) => Plugin.DataManager.GetExcelSheet<ENpcBase>()
        .GetRowOrDefault(target.BaseId)?.ENpcData[0].RowId == 721407;
    public static bool SupportedPaymentItem(Item item)
    {
        if (item.IsUntradable || item.EquipSlotCategory.RowId == 0) return false;
        var slot = item.EquipSlotCategory.Value;
        return slot.MainHand > 0 || slot.OffHand > 0 || slot.Head > 0 || slot.Body > 0 || slot.Gloves > 0 || slot.Legs > 0 || slot.Feet > 0
            || slot.Ears > 0 || slot.Neck > 0 || slot.Wrists > 0 || slot.FingerL > 0 || slot.FingerR > 0;
    }
    public static ListingProfile CaptureTarget(Plugin plugin, string label, uint itemId, bool hq, string? patterns = null)
    {
        if (!Plugin.Framework.IsInFrameworkUpdateThread) throw new InvalidOperationException("Capture must run on the game thread.");
        if (string.IsNullOrWhiteSpace(label) || label.Length > 80) throw new InvalidOperationException("Enter a profile name of up to 80 characters.");
        var target = Plugin.TargetManager.Target;
        if (target == null || !IsMannequin(target)) throw new InvalidOperationException("Select an existing mannequin in the game first.");
        if (Plugin.ObjectTable.LocalPlayer is not { } player || !target.IsTargetable || Vector3.Distance(player.Position, target.Position) > 3)
            throw new InvalidOperationException("Stand beside the selected mannequin, then register it.");
        var house = HousingManager.Instance();
        if (house == null || !house->IsInside() || house->IsInWorkshop() || !NativeHousingLocation.TryRead(out var address, out _, out _)) throw new InvalidOperationException("Register the mannequin inside its FC estate hall.");
        var character = plugin.Config.Characters.FirstOrDefault(c => c.ContentId == Plugin.PlayerState.ContentId)
            ?? throw new InvalidOperationException("Import this character from AutoRetainer first.");
        var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        if (patterns != null) { MannequinEquipmentSlots.ParsePatterns(patterns); itemId = 0; }
        else if (item == null || !SupportedPaymentItem(item.Value) || hq && !item.Value.CanBeHq) throw new InvalidOperationException("Choose tradable equipment as the payment item.");
        var p = target.Position;
        return new(Guid.NewGuid(), plugin.Config.Workflow.PeerId, label, character.ContentId.ToString(), character.Name,
            character.World, $"ls-house:{address.World}:{address.City}:{address.Ward}:{address.Plot}", "", itemId, hq,
            [p.X, p.Y, p.Z], target.BaseId, Plugin.ClientState.TerritoryType, PaymentPatterns: patterns);
    }
    public static IGameObject? Find(ListingProfile profile, bool requireTargetable = true) => Plugin.ObjectTable.Where(o => o.BaseId == profile.DataId && (!requireTargetable || o.IsTargetable)
        && Vector3.Distance(o.Position, new(profile.Position[0], profile.Position[1], profile.Position[2])) < 0.6f && IsMannequin(o)).SingleOrDefault();
    public static void VerifyLocation(ListingProfile p)
    {
        if (Plugin.PlayerState.ContentId.ToString() != p.CharacterId || Plugin.ClientState.TerritoryType != p.TerritoryId
            || !NativeHousingLocation.TryRead(out var a, out _, out _) || p.HouseAddress != $"ls-house:{a.World}:{a.City}:{a.Ward}:{a.Plot}")
            throw new InvalidOperationException("The listing character or house no longer matches the registered mannequin.");
    }
    public static bool HasRetainer(string name) => Values(NativeRetainers.Ready("MerchantSetting")).Any(x => string.Equals(x.Trim(), name.Trim(), StringComparison.Ordinal));
    public static bool SettingsOpen => NativeRetainers.Ready("MerchantSetting") != null;
    public static bool EquipmentPickerOpen => NativeRetainers.Ready("MerchantEquipSelect") != null;
    public static bool RegistrationMenuBlocked => new[] { "SelectString", "SelectIconString", "SelectYesno", "Talk", "MerchantSetting", "MerchantEquipSelect", "RetainerSell", "RetainerList", "Trade" }.Any(n => NativeRetainers.Ready(n) != null);
    public static string? ReadAssignedRetainer(IEnumerable<string> names) => MannequinRegistration.AssignedRetainer(Values(NativeRetainers.Ready("MerchantSetting")), names);
    public static string ItemName(uint id) => Plugin.DataManager.GetExcelSheet<Item>().GetRow(id).Name.ToString();
    private static ItemInventory PaymentInventory(ListingProfile p)
    {
        var slot = Plugin.DataManager.GetExcelSheet<Item>().GetRow(p.ItemId).EquipSlotCategory.Value;
        var armoury = slot.MainHand > 0 ? InventoryType.ArmoryMainHand : slot.OffHand > 0 ? InventoryType.ArmoryOffHand
            : slot.FingerL > 0 || slot.FingerR > 0 ? InventoryType.ArmoryRings
            : slot.Head > 0 ? InventoryType.ArmoryHead : slot.Body > 0 ? InventoryType.ArmoryBody
            : slot.Gloves > 0 ? InventoryType.ArmoryHands : slot.Legs > 0 ? InventoryType.ArmoryLegs
            : slot.Feet > 0 ? InventoryType.ArmoryFeets : slot.Ears > 0 ? InventoryType.ArmoryEar
            : slot.Neck > 0 ? InventoryType.ArmoryNeck : InventoryType.ArmoryWrist;
        return NativeRetainers.ReadContainers([InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4, armoury], p.ItemId, p.HighQuality);
    }
    public static uint PaymentCount(ListingProfile p) => PaymentInventory(p).Quantity;
    public static bool HasPaymentGear(ListingProfile p) => PaymentInventory(p).Slots.Any(s => s.ItemId == p.ItemId && s.HighQuality == p.HighQuality && s.Movable && s.Quantity > 0);

    public static ListingProfile[] PaymentCandidates(ListingProfile profile)
    {
        if (profile.PaymentPatterns == null) return HasPaymentGear(profile) ? [profile] : [];
        var terms = MannequinEquipmentSlots.ParsePatterns(profile.PaymentPatterns);
        var matches = Plugin.DataManager.GetExcelSheet<Item>().Where(i => SupportedPaymentItem(i)
            && MannequinEquipmentSlots.NameMatches(i.Name.ToString(), terms)).Select(i => i.RowId).ToHashSet();
        if (matches.Count == 0) return [];
        // Read all carried and armoury slots once. Equipped gear, retainers and saddlebags are excluded.
        var inventory = NativeRetainers.ReadContainers([InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
            InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
            InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
            InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings], matches.First(), profile.HighQuality);
        return inventory.Slots.Where(s => s.Movable && s.Quantity > 0 && s.HighQuality == profile.HighQuality && matches.Contains(s.ItemId))
            .DistinctBy(s => s.ItemId).OrderBy(s => s.ItemId).Select(s => profile with { ItemId = s.ItemId }).ToArray();
    }

    public static bool FitsSlot(ListingProfile p, MannequinSlotBinding binding) => PaymentSlots(p).Contains(binding);
    public static bool EmptySlot(MannequinSlotBinding binding)
    {
        var state = ReadSlot(NativeRetainers.Ready("MerchantSetting"), binding, out _);
        if (!state.LayoutValid) throw new InvalidOperationException("The mannequin equipment control layout changed. Use Copy mannequin diagnostics.");
        return MannequinEquipmentSlots.IsEmpty(state);
    }
    public static bool OpenSlot(ListingProfile p, MannequinSlotBinding binding)
    {
        var addon = NativeRetainers.Ready("MerchantSetting");
        if (addon == null || !HasRetainer(p.RetainerName)) return false;
        RequireIndividualSales(addon);
        var state = ReadSlot(addon, binding, out var button);
        return MannequinEquipmentSlots.IsEmpty(state) && Click(addon, button);
    }

    // Returns false only while the picker is not ready. A ready picker without a usable match
    // is closed so the caller can try the next empty slot without changing any equipment.
    public static bool ChoosePaymentGear(ListingProfile[] candidates, out ListingProfile? selected)
    {
        selected = null;
        var addon = NativeRetainers.Ready("MerchantEquipSelect");
        if (addon == null) return false;
        var list = Components(addon).FirstOrDefault(c => ((AtkComponentBase*)c)->GetComponentType() == ComponentType.List);
        if (list == 0) return false;
        foreach (var candidate in candidates)
            if (SelectGear(candidate)) { selected = candidate; return true; }
        addon->Close(true);
        return true;
    }
    public static void Interact(IGameObject target)
    {
        Plugin.TargetManager.Target = target;
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address, false);
    }
    // Call only after we initiated interaction, with the character/estate/target already verified.
    // True means dialogue is present (or a cutscene is still running); callers must not act on menus yet.
    public static bool HandleOpeningDialogue(IGameObject mannequin, ulong expectedTarget, IReadOnlyList<string> allowedRetainers, Action<string> trace)
    {
        if (NativeRetainers.HasActiveCutscene) return true;
        var talk = (AddonTalk*)NativeRetainers.Ready("Talk");
        if (talk == null) return false;
        if (talk->AtkTextNode220 == null || talk->AtkTextNode228 == null) return true;
        var speaker = Text(talk->AtkTextNode220->NodeText.StringPtr.Value);
        var expected = mannequin.GameObjectId == expectedTarget && Plugin.TargetManager.Target?.GameObjectId == expectedTarget;
        var blocked = NativeRetainers.HasNumeric || NativeRetainers.HasUnrelatedModal
            || NativeRetainers.Ready("MerchantEquipSelect") != null || NativeRetainers.Ready("RetainerSell") != null;
        if (!MannequinDialogue.CanAdvance(expected, NativeRetainers.HasActiveCutscene, blocked, mannequin.Name.TextValue, speaker, allowedRetainers))
            throw new InvalidOperationException("An unrelated dialogue or confirmation appeared during mannequin interaction. Use Copy mannequin diagnostics.");
        var ui = AtkStage.Instance();
        if (ui == null) return true;
        var evt = new AtkEvent { Listener = (AtkEventListener*)talk, Target = &ui->AtkEventTarget, State = new() { StateFlags = (AtkEventStateFlags)132 } };
        var data = new AtkEventData();
        trace($"Mannequin dialogue: advancing {(string.IsNullOrWhiteSpace(speaker) ? "narrator text" : "greeting")}; target={expectedTarget}.");
        talk->ReceiveEvent(AtkEventType.MouseDown, 0, &evt, &data);
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        talk->ReceiveEvent(AtkEventType.MouseUp, 0, &evt, &data);
        return true;
    }
    public static bool OpenSettings()
    {
        var menu = (AddonSelectString*)NativeRetainers.Ready("SelectString");
        if (menu == null || menu->PopupMenu.PopupMenu.EntryCount > 40) return false;
        var found = -1;
        for (var i = 0; i < menu->PopupMenu.PopupMenu.EntryCount; i++)
            if (Normalize(Text(menu->PopupMenu.PopupMenu.EntryNames[i].Value)) == "select gear to sell") { if (found >= 0) return false; found = i; }
        if (found < 0) return false;
        var value = new AtkValue { Type = AtkValueType.Int, Int = found }; menu->FireCallback(1, &value, true); return true;
    }
    private static List<string> Values(AtkUnitBase* addon)
    {
        var result = new List<string>();
        if (addon == null || addon->AtkValuesCount > 2048) return result;
        for (var i = 0; i < addon->AtkValuesCount; i++)
            if (addon->AtkValues[i].Type is AtkValueType.String or AtkValueType.ManagedString) result.Add(Text(addon->AtkValues[i].String.Value));
        return result;
    }
    private static List<nint> Components(AtkUnitBase* addon)
    {
        var result = new List<nint>();
        if (addon != null) Walk(&addon->UldManager, result, 0);
        return result;
    }
    private static void Walk(AtkUldManager* uld, List<nint> result, int depth)
    {
        if (depth > 4 || uld->NodeListCount > 2048) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i]; if (node == null || (int)node->Type < 1000 || !node->IsVisible()) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || result.Contains((nint)component)) continue;
            result.Add((nint)component); Walk(&component->UldManager, result, depth + 1);
        }
    }
    private static string RendererText(AtkComponentListItemRenderer* renderer)
    {
        if (renderer == null || renderer->UldManager.NodeListCount > 256) return "";
        var text = new StringBuilder();
        for (var i = 0; i < renderer->UldManager.NodeListCount; i++)
        { var n = renderer->UldManager.NodeList[i]; if (n != null && n->Type == NodeType.Text && n->IsVisible()) text.Append(Text(((AtkTextNode*)n)->NodeText.StringPtr.Value)).Append('\n'); }
        return text.ToString();
    }
    private static bool Click(AtkUnitBase* addon, AtkComponentButton* button)
    {
        if (addon == null || button == null || !button->IsEnabled || button->OwnerNode == null) return false;
        if (!button->OwnerNode->AtkResNode.IsVisible()) return false;
        var evt = button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var i = 0; evt != null && i < 32; i++, evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener != (AtkEventListener*)addon) continue;
            return NativeMannequinEvents.DispatchButton((AtkEventListener*)addon, evt, text => Plugin.Log.Information("[Mannequin] " + text));
        }
        return false;
    }
    public static bool SelectSlot(ListingProfile p)
    {
        var addon = NativeRetainers.Ready("MerchantSetting");
        if (addon == null || !HasRetainer(p.RetainerName)) return false;
        RequireIndividualSales(addon);
        foreach (var binding in PaymentSlots(p))
        {
            var state = ReadSlot(addon, binding, out var button);
            if (!state.LayoutValid) throw new InvalidOperationException("The mannequin equipment control layout changed. Use Copy mannequin diagnostics.");
            if (!MannequinEquipmentSlots.IsEmpty(state)) continue;
            Plugin.Log.Information($"[Mannequin] select empty slot node={binding.Node}; click={binding.ClickParameter}; item={p.ItemId}");
            return Click(addon, button);
        }
        throw new InvalidOperationException("No verified empty slot is available for the payment equipment. Existing gear was left untouched.");
    }
    private static IReadOnlyList<MannequinSlotBinding> PaymentSlots(ListingProfile p)
    {
        var slot = Plugin.DataManager.GetExcelSheet<Item>().GetRow(p.ItemId).EquipSlotCategory.Value;
        var kind = slot.MainHand > 0 ? MannequinEquipmentKind.MainHand : slot.OffHand > 0 ? MannequinEquipmentKind.OffHand
            : slot.FingerL > 0 || slot.FingerR > 0 ? MannequinEquipmentKind.Ring
            : slot.Head > 0 ? MannequinEquipmentKind.Head : slot.Body > 0 ? MannequinEquipmentKind.Body
            : slot.Gloves > 0 ? MannequinEquipmentKind.Hands : slot.Legs > 0 ? MannequinEquipmentKind.Legs
            : slot.Feet > 0 ? MannequinEquipmentKind.Feet : slot.Ears > 0 ? MannequinEquipmentKind.Ears
            : slot.Neck > 0 ? MannequinEquipmentKind.Neck : slot.Wrists > 0 ? MannequinEquipmentKind.Wrists
            : throw new InvalidOperationException("Unsupported payment equipment slot.");
        return MannequinEquipmentSlots.Bindings(kind);
    }
    private static AtkResNode* Node(AtkUldManager* uld, uint id)
    {
        if (uld == null || uld->NodeListCount > 2048) return null;
        for (var i = 0; i < uld->NodeListCount; i++)
            if (uld->NodeList[i] != null && uld->NodeList[i]->NodeId == id) return uld->NodeList[i];
        return null;
    }
    private static AtkComponentBase* Component(AtkResNode* node, ComponentType type)
    {
        if (node == null || (int)node->Type < 1000) return null;
        var c = ((AtkComponentNode*)node)->Component;
        return c != null && c->GetComponentType() == type ? c : null;
    }
    private static bool HasClick(AtkComponentButton* button, uint parameter)
    {
        if (button == null || button->OwnerNode == null) return false;
        var evt = button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var i = 0; evt != null && i < 32; i++, evt = evt->NextEvent)
            if (evt->State.EventType == AtkEventType.ButtonClick) return evt->Param == parameter;
        return false;
    }
    // Verified from installed merchantsetting.uld: slot base -> button 2, item-detail group 3,
    // item name 4, price 5, SOLD OUT 6. Empty slots hide the detail group.
    private static MannequinSlotState ReadSlot(AtkUnitBase* addon, MannequinSlotBinding binding, out AtkComponentButton* button)
    {
        button = null;
        if (addon == null) return default;
        var slotNode = Node(&addon->UldManager, binding.Node);
        var slot = Component(slotNode, ComponentType.Base);
        if (slot == null || !slotNode->IsVisible()) return default;
        button = (AtkComponentButton*)Component(Node(&slot->UldManager, 2), ComponentType.Button);
        var group = Node(&slot->UldManager, 3);
        var item = Node(&slot->UldManager, 4);
        var price = Node(&slot->UldManager, 5);
        var sold = Node(&slot->UldManager, 6);
        if (button == null || group == null || item == null || price == null || sold == null
            || item->Type != NodeType.Text || price->Type != NodeType.Text || sold->Type != NodeType.Text
            || item->ParentNode != group || price->ParentNode != group || sold->ParentNode != group || !HasClick(button, binding.ClickParameter)) return default;
        return new(true, button->IsEnabled, group->IsVisible(), Text(((AtkTextNode*)item)->NodeText.StringPtr.Value),
            Text(((AtkTextNode*)price)->NodeText.StringPtr.Value), group->IsVisible() && sold->IsVisible());
    }
    private static void RequireIndividualSales(AtkUnitBase* addon)
    {
        var checkbox = (AtkComponentCheckBox*)Component(Node(&addon->UldManager, 57), ComponentType.CheckBox);
        if (checkbox == null || checkbox->IsChecked) throw new InvalidOperationException("Turn off Sell Only as Set before creating an individual payment listing.");
    }
    public static bool ApplySettings(ListingProfile p, long amount, MannequinSlotBinding? binding = null)
    {
        var addon = NativeRetainers.Ready("MerchantSetting");
        if (addon == null || !HasListing(p, amount, binding)) return false;
        RequireIndividualSales(addon);
        var button = (AtkComponentButton*)Component(Node(&addon->UldManager, 58), ComponentType.Button);
        // Live report: Apply is node 58 with ButtonClick parameter 14. Addon row 6980
        // explicitly says changes are not reflected until Apply is pressed.
        return HasClick(button, 14) && Click(addon, button);
    }
    public static bool SelectGear(ListingProfile p)
    {
        var name = ItemName(p.ItemId); var expected = Normalize(name + (p.HighQuality ? " " : ""));
        // Identical copies are interchangeable; the price window is checked again before submitting.
        return SelectList(NativeRetainers.Ready("MerchantEquipSelect"), text => text.Split('\n').Any(t => Normalize(t) == expected), false);
    }
    private static bool SelectList(AtkUnitBase* addon, Func<string, bool> matches, bool requireUnique)
    {
        AtkComponentList* found = null; var index = -1;
        foreach (var pointer in Components(addon))
        {
            var c = (AtkComponentBase*)pointer; if (c->GetComponentType() != ComponentType.List) continue;
            var list = (AtkComponentList*)c; if (list->ListLength is < 0 or > 1000) continue;
            for (var i = 0; i < list->ListLength; i++)
            {
                if (list->GetItemDisabledState(i)) continue;
                var text = Text(list->GetItemLabel(i).Value) + "\n" + RendererText(list->GetItemRenderer(i));
                if (!matches(text)) continue;
                if (found != null) { if (requireUnique) return false; continue; } found = list; index = i;
            }
        }
        if (found == null) return false;
        found->SelectItem(index); found->DispatchItemEvent(index, AtkEventType.ListItemClick); return true;
    }
    public static bool PreparePrice(ListingProfile p, int amount)
    {
        var sell = (AddonRetainerSell*)NativeRetainers.Ready("RetainerSell");
        if (sell == null || sell->ItemName == null || sell->AskingPrice == null || sell->Quantity == null) return false;
        var expected = Normalize(ItemName(p.ItemId) + (p.HighQuality ? " " : ""));
        if (Normalize(Text(sell->ItemName->NodeText.StringPtr.Value)) != expected) throw new InvalidOperationException("The selected payment item did not match the profile.");
        sell->Quantity->SetValue(1); sell->AskingPrice->SetValue(amount); return true;
    }
    public static bool ConfirmPrice(ListingProfile p, int amount)
    {
        var sell = (AddonRetainerSell*)NativeRetainers.Ready("RetainerSell");
        if (sell == null || sell->ItemName == null || sell->Quantity == null || sell->AskingPrice == null || sell->Quantity->Value != 1 || sell->AskingPrice->Value != amount) return false;
        if (Normalize(Text(sell->ItemName->NodeText.StringPtr.Value)) != Normalize(ItemName(p.ItemId) + (p.HighQuality ? " " : ""))) return false;
        return Click((AtkUnitBase*)sell, sell->Confirm);
    }
    public static bool CloseCompletedListing(ListingProfile p)
    {
        if (NativeRetainers.Ready("Talk") != null || NativeRetainers.HasActiveCutscene || NativeRetainers.HasUnrelatedModal) return false;
        if (NativeRetainers.Ready("RetainerSell") != null || NativeRetainers.Ready("MerchantEquipSelect") != null) return false;
        var settings = NativeRetainers.Ready("MerchantSetting");
        if (settings != null) { if (HasRetainer(p.RetainerName)) settings->Close(true); return false; }
        var menu = (AddonSelectString*)NativeRetainers.Ready("SelectString");
        if (menu == null) return true;
        if (menu->PopupMenu.PopupMenu.EntryCount > 40) return false;
        for (var i = 0; i < menu->PopupMenu.PopupMenu.EntryCount; i++)
            if (Normalize(Text(menu->PopupMenu.PopupMenu.EntryNames[i].Value)) == "quit")
            { var value = new AtkValue { Type = AtkValueType.Int, Int = i }; menu->FireCallback(1, &value, true); return false; }
        return false;
    }
    public static bool HasListing(ListingProfile p, long amount, MannequinSlotBinding? selected = null)
    {
        if (!HasRetainer(p.RetainerName)) return false;
        var addon = NativeRetainers.Ready("MerchantSetting");
        var name = ItemName(p.ItemId) + (p.HighQuality ? " " : "");
        foreach (var binding in selected is { } chosen ? new[] { chosen } : PaymentSlots(p))
            if (MannequinEquipmentSlots.Matches(ReadSlot(addon, binding, out _), name, amount)) return true;
        return false;
    }
    public static string Diagnostics()
    {
        var result = new StringBuilder("Mannequin UI diagnostics\n");
        var target = Plugin.TargetManager.Target;
        result.AppendLine($"character={Plugin.PlayerState.ContentId}; territory={Plugin.ClientState.TerritoryType}; target={target?.GameObjectId}; targetName={target?.Name.TextValue}; cutscene={NativeRetainers.HasActiveCutscene}");
        var talk = (AddonTalk*)NativeRetainers.Ready("Talk");
        result.AppendLine(talk == null ? "Talk: closed" : "Talk: open");
        if (talk != null)
        {
            result.AppendLine($"Talk speaker: {(talk->AtkTextNode220 == null ? "<unavailable>" : Text(talk->AtkTextNode220->NodeText.StringPtr.Value))}");
            // Include UI readiness, not arbitrary dialogue bodies, in shareable reports.
            result.AppendLine($"Talk text ready: {talk->AtkTextNode228 != null}; text length: {(talk->AtkTextNode228 == null ? 0 : Text(talk->AtkTextNode228->NodeText.StringPtr.Value).Length)}");
        }
        foreach (var name in new[] { "SelectString", "MerchantSetting", "MerchantEquipSelect", "RetainerSell" })
        {
            var addon = NativeRetainers.Ready(name); result.AppendLine(name + (addon == null ? ": closed" : ": open"));
            if (name == "MerchantSetting" && addon != null)
                foreach (var kind in Enum.GetValues<MannequinEquipmentKind>())
                    foreach (var binding in MannequinEquipmentSlots.Bindings(kind))
                        result.AppendLine($"slot {kind} node={binding.Node}; click={binding.ClickParameter}; {ReadSlot(addon, binding, out _)}");
            if (addon != null && addon->AtkValuesCount <= 2048)
                for (var i = 0; i < Math.Min((int)addon->AtkValuesCount, 180); i++)
                {
                    var value = addon->AtkValues[i];
                    var display = value.Type switch
                    {
                        AtkValueType.String or AtkValueType.ManagedString => Text(value.String.Value),
                        AtkValueType.Int => value.Int.ToString(), AtkValueType.UInt => value.UInt.ToString(),
                        AtkValueType.Bool => value.Bool.ToString(), _ => "<non-scalar>",
                    };
                    result.AppendLine($"value[{i}] {value.Type}: {display[..Math.Min(display.Length, 200)]}");
                }
            foreach (var pointer in Components(addon).Take(100))
            {
                var c = (AtkComponentBase*)pointer;
                if (c->OwnerNode == null) continue;
                var node = &c->OwnerNode->AtkResNode;
                result.AppendLine($"component {c->OwnerNode->NodeId}: {c->GetComponentType()}; x={node->X}; y={node->Y}");
                var evt = node->AtkEventManager.Event;
                for (var e = 0; evt != null && e < 12; e++, evt = evt->NextEvent)
                    result.AppendLine($"event {evt->State.EventType}; param={evt->Param}");
                if (c->GetComponentType() != ComponentType.List) continue;
                var list = (AtkComponentList*)c;
                for (var i = 0; i < Math.Clamp(list->ListLength, 0, 40); i++) result.AppendLine($"row {i}: {Text(list->GetItemLabel(i).Value)} | {RendererText(list->GetItemRenderer(i))}");
            }
        }
        if (result.Length > 24000) { result.Length = 24000; result.AppendLine("\n[UI diagnostic limit reached]"); }
        return result.ToString();
    }
}
