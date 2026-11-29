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
        return slot.Head > 0 || slot.Body > 0 || slot.Gloves > 0 || slot.Legs > 0 || slot.Feet > 0
            || slot.Ears > 0 || slot.Neck > 0 || slot.Wrists > 0 || slot.FingerL > 0 || slot.FingerR > 0;
    }
    public static ListingProfile CaptureTarget(Plugin plugin, string label, uint itemId, bool hq)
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
        if (item == null || !SupportedPaymentItem(item.Value) || hq && !item.Value.CanBeHq) throw new InvalidOperationException("Choose tradable armor or an accessory as the payment item.");
        var p = target.Position;
        return new(Guid.NewGuid(), plugin.Config.Workflow.PeerId, label, character.ContentId.ToString(), character.Name,
            character.World, $"ls-house:{address.World}:{address.City}:{address.Ward}:{address.Plot}", "", itemId, hq,
            [p.X, p.Y, p.Z], target.BaseId, Plugin.ClientState.TerritoryType);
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
    public static bool RegistrationMenuBlocked => new[] { "SelectString", "SelectIconString", "SelectYesno", "Talk", "MerchantSetting", "MerchantEquipSelect", "RetainerSell", "RetainerList", "Trade" }.Any(n => NativeRetainers.Ready(n) != null);
    public static string? ReadAssignedRetainer(IEnumerable<string> names) => MannequinRegistration.AssignedRetainer(Values(NativeRetainers.Ready("MerchantSetting")), names);
    public static string ItemName(uint id) => Plugin.DataManager.GetExcelSheet<Item>().GetRow(id).Name.ToString();
    public static uint BagCount(ListingProfile p) => NativeRetainers.ReadBags(p.ItemId, p.HighQuality).Quantity;
    public static bool HasPaymentGear(ListingProfile p) => NativeRetainers.ReadBags(p.ItemId, p.HighQuality).Slots.Any(s => s.ItemId == p.ItemId && s.HighQuality == p.HighQuality && s.Movable && s.Quantity > 0);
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
        var evt = button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var i = 0; evt != null && i < 32; i++, evt = evt->NextEvent)
            if (evt->State.EventType == AtkEventType.ButtonClick) { addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt); return true; }
        return false;
    }
    public static bool SelectSlot(ListingProfile p)
    {
        var slot = Plugin.DataManager.GetExcelSheet<Item>().GetRow(p.ItemId).EquipSlotCategory.Value;
        string[] labels = slot.FingerL > 0 || slot.FingerR > 0 ? ["Ring", "Rings", "Right Ring", "Left Ring"]
            : slot.Head > 0 ? ["Head"] : slot.Body > 0 ? ["Body"] : slot.Gloves > 0 ? ["Hands"] : slot.Legs > 0 ? ["Legs"] : slot.Feet > 0 ? ["Feet"]
            : slot.Ears > 0 ? ["Earrings", "Ears"] : slot.Neck > 0 ? ["Necklace", "Neck"] : slot.Wrists > 0 ? ["Bracelets", "Wrists"] : [];
        var addon = NativeRetainers.Ready("MerchantSetting");
        // Only an empty equipment slot may be selected. Never replace another listing.
        return SelectList(addon, text => labels.Any(l => text.Split('\n').Any(t => Normalize(t) == Normalize(l)))
            && text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).All(t => labels.Any(l => Normalize(t) == Normalize(l)) || Normalize(t) is "empty" or "(empty)" or "-"), false);
    }
    public static bool SelectGear(ListingProfile p)
    {
        var name = ItemName(p.ItemId); var expected = Normalize(name + (p.HighQuality ? " " : ""));
        return SelectList(NativeRetainers.Ready("MerchantEquipSelect"), text => text.Split('\n').Any(t => Normalize(t) == expected), true);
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
        if (NativeRetainers.Ready("Talk") != null || NativeRetainers.HasActiveCutscene) return false;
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
    public static bool HasListing(ListingProfile p, long amount)
    {
        if (!HasRetainer(p.RetainerName)) return false;
        var name = Normalize(ItemName(p.ItemId) + (p.HighQuality ? " " : ""));
        foreach (var pointer in Components(NativeRetainers.Ready("MerchantSetting")))
        {
            var component = (AtkComponentBase*)pointer; if (component->GetComponentType() != ComponentType.List) continue;
            var list = (AtkComponentList*)component; if (list->ListLength is < 0 or > 100) continue;
            for (var i = 0; i < list->ListLength; i++)
            {
                var lines = RendererText(list->GetItemRenderer(i)).Split('\n');
                if (lines.Any(t => Normalize(t) == name) && lines.Any(t => long.TryParse(new string(t.Where(char.IsDigit).ToArray()), out var value) && value == amount)) return true;
            }
        }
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
