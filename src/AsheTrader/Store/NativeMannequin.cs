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
    public static ListingProfile Capture(Plugin plugin, string label, string retainer, uint itemId, bool hq)
    {
        if (!Plugin.Framework.IsInFrameworkUpdateThread) throw new InvalidOperationException("Capture must run on the game thread.");
        var target = Plugin.TargetManager.Target;
        if (target == null || !IsMannequin(target)) throw new InvalidOperationException("Target your existing mannequin and open Select gear to sell first.");
        var house = HousingManager.Instance();
        if (house == null || !house->IsInside() || house->IsInWorkshop() || !NativeHousingLocation.TryRead(out var address, out _, out _)) throw new InvalidOperationException("Register the mannequin inside its FC estate hall.");
        var character = plugin.Config.Characters.FirstOrDefault(c => c.ContentId == Plugin.PlayerState.ContentId)
            ?? throw new InvalidOperationException("Import this character from AutoRetainer first.");
        var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        if (item == null || item.Value.IsUntradable || item.Value.EquipSlotCategory.RowId == 0 || hq && !item.Value.CanBeHq) throw new InvalidOperationException("Choose tradable equipment as the payment item.");
        if (string.IsNullOrWhiteSpace(retainer) || retainer.Length > 40) throw new InvalidOperationException("Enter the name of the retainer already assigned to this mannequin.");
        if (!HasRetainer(retainer)) throw new InvalidOperationException("The mannequin settings must show the assigned retainer's name. Open Select gear to sell, then record again.");
        var p = target.Position;
        return new(Guid.NewGuid(), plugin.Config.Workflow.PeerId, label, character.ContentId.ToString(), character.Name,
            character.World, $"ls-house:{address.World}:{address.City}:{address.Ward}:{address.Plot}", retainer.Trim(), itemId, hq,
            [p.X, p.Y, p.Z], target.BaseId, Plugin.ClientState.TerritoryType);
    }
    public static IGameObject? Find(ListingProfile profile) => Plugin.ObjectTable.Where(o => o.BaseId == profile.DataId && o.IsTargetable
        && Vector3.Distance(o.Position, new(profile.Position[0], profile.Position[1], profile.Position[2])) < 0.6f && IsMannequin(o)).SingleOrDefault();
    public static void VerifyLocation(ListingProfile p)
    {
        if (Plugin.PlayerState.ContentId.ToString() != p.CharacterId || Plugin.ClientState.TerritoryType != p.TerritoryId
            || !NativeHousingLocation.TryRead(out var a, out _, out _) || p.HouseAddress != $"ls-house:{a.World}:{a.City}:{a.Ward}:{a.Plot}")
            throw new InvalidOperationException("The listing character or house no longer matches the registered mannequin.");
    }
    public static bool HasRetainer(string name) => Values(NativeRetainers.Ready("MerchantSetting")).Any(x => string.Equals(x.Trim(), name.Trim(), StringComparison.Ordinal));
    public static string ItemName(uint id) => Plugin.DataManager.GetExcelSheet<Item>().GetRow(id).Name.ToString();
    public static uint BagCount(ListingProfile p) => NativeRetainers.ReadBags(p.ItemId, p.HighQuality).Quantity;
    public static bool HasPaymentGear(ListingProfile p) => NativeRetainers.ReadBags(p.ItemId, p.HighQuality).Slots.Any(s => s.ItemId == p.ItemId && s.HighQuality == p.HighQuality && s.Movable && s.Quantity > 0);
    public static void Interact(IGameObject target)
    {
        Plugin.TargetManager.Target = target;
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address, false);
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
        foreach (var name in new[] { "SelectString", "MerchantSetting", "MerchantEquipSelect", "RetainerSell" })
        {
            var addon = NativeRetainers.Ready(name); result.AppendLine(name + (addon == null ? ": closed" : ": open"));
            foreach (var value in Values(addon).Take(150)) result.AppendLine(value);
            foreach (var pointer in Components(addon))
            {
                var c = (AtkComponentBase*)pointer; result.AppendLine($"component {c->OwnerNode->NodeId}: {c->GetComponentType()}");
                if (c->GetComponentType() != ComponentType.List) continue;
                var list = (AtkComponentList*)c;
                for (var i = 0; i < Math.Clamp(list->ListLength, 0, 40); i++) result.AppendLine($"row {i}: {Text(list->GetItemLabel(i).Value)} | {RendererText(list->GetItemRenderer(i))}");
            }
        }
        return result.ToString();
    }
}
