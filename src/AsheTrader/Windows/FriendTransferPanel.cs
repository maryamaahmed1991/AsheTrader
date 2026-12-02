using System.Numerics;
using AsheTrader.Core.Store;
using AsheTrader.Workflow;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private string supplyItemSearch = "";
    private string friendSource = "";
    private ulong friendRecipient;
    private readonly Dictionary<(uint, bool), int> friendCart = [];
    private bool confirmFriendRequest;
    private bool DrawSupplyMeeting()
    {
        var service = plugin.Friends; var profile = service.Supply; var changed = false;
            if (TraderStyle.BeginCard("SupplyMeeting"))
            {
                TraderStyle.Guide("Meeting point", "One outdoor location; the world is chosen automatically for each delivery.");
                if (profile.Meeting.TerritoryId != 0)
                {
                    var place = Plugin.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(profile.Meeting.TerritoryId)?.PlaceName.Value.Name.ToString();
                    ImGui.TextWrapped($"{place ?? profile.Meeting.TerritoryId.ToString()} · ({profile.Meeting.X:F1}, {profile.Meeting.Y:F1}, {profile.Meeting.Z:F1})");
                }
                if (TraderStyle.ActionButton(profile.Meeting.TerritoryId == 0 ? "Record my current location##supply" : "Replace with my current location##supply")) plugin.QueueAction(service.CaptureSupplyMeeting);
                if (profile.Meeting.TerritoryId != 0 && ImGui.CollapsingHeader("Arrival aetheryte##supply"))
                {
                    var choices = Plugin.DataManager.GetExcelSheet<Aetheryte>().Where(a => a.IsAetheryte && a.Territory.RowId == profile.Meeting.TerritoryId).ToArray();
                    var current = choices.FirstOrDefault(a => a.RowId == profile.Meeting.AetheryteId);
                    if (ImGui.BeginCombo("##supplyAetheryte", current.RowId == 0 ? "Select aetheryte" : current.PlaceName.Value.Name.ToString()))
                    {
                        foreach (var choice in choices) if (ImGui.Selectable(choice.PlaceName.Value.Name.ToString(), choice.RowId == profile.Meeting.AetheryteId)) { profile.Meeting.AetheryteId = choice.RowId; changed = true; }
                        ImGui.EndCombo();
                    }
                }
            }
            TraderStyle.EndCard();
        return changed;
    }

    private bool DrawSupplyItemPicker()
    {
        var profile = plugin.Friends.Supply; var changed = false;
                catalog ??= Plugin.DataManager.GetExcelSheet<Item>().Where(x => x.RowId > 1 && !x.Name.IsEmpty && !x.IsUntradable).Select(x => (x.RowId, x.Name.ToString())).OrderBy(x => x.Item2).ToList();
                ImGui.SetNextItemWidth(-1); ImGui.InputTextWithHint("##supplyItemSearch", "Find items to provide…", ref supplyItemSearch, 200);
                if (supplyItemSearch.Trim().Length >= 2)
                {
                    if (ImGui.BeginChild("SupplyItemMatches", new Vector2(0, TraderStyle.Px(145)), true))
                    {
                        foreach (var item in catalog.Where(i => i.Name.Contains(supplyItemSearch.Trim(), StringComparison.OrdinalIgnoreCase)).Take(80))
                        {
                            ImGui.PushID((int)item.Id);
                            foreach (var hq in new[] { false, true })
                            {
                                if (hq && Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(item.Id)?.CanBeHq != true) continue;
                                var selected = profile.Items.Any(i => i.ItemId == item.Id && i.HighQuality == hq);
                                ImGui.BeginDisabled(!selected && profile.Items.Count >= 50);
                                if (ImGui.Checkbox(hq ? "HQ" : "Normal", ref selected))
                                { if (selected) profile.Items.Add(new() { ItemId = item.Id, HighQuality = hq }); else profile.Items.RemoveAll(i => i.ItemId == item.Id && i.HighQuality == hq); changed = true; }
                                ImGui.EndDisabled(); ImGui.SameLine();
                            }
                            ImGui.TextUnformatted(item.Name); ImGui.PopID();
                        }
                    }
                    ImGui.EndChild();
                }
        return changed;
    }

    private bool DrawSupplyItemProviders(FriendSupplyItem item, bool expanded = false)
    {
        var profile = plugin.Friends.Supply; var changed = false;
                    if (ImGui.CollapsingHeader($"Providers{(item.HighQuality ? " HQ" : "")} · {(item.Providers == null ? "All selected providers" : $"{item.Providers.Count} specific providers")}###SupplyItemProviders", expanded ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
                    {
                        var custom = item.Providers != null;
                        if (ImGui.Checkbox("Choose different providers for this item", ref custom)) { item.Providers = custom ? profile.Providers.ToList() : null; changed = true; }
                        if (item.Providers is { } providers)
                        {
                            if (TraderStyle.SmallAction("Select All##itemProviders")) { item.Providers = profile.Providers.ToList(); providers = item.Providers; changed = true; }
                            ImGui.SameLine(); if (TraderStyle.SmallAction("Select None##itemProviders")) { providers.Clear(); changed = true; }
                            if (ImGui.BeginChild("ItemProviderChoices", new Vector2(0, TraderStyle.Px(Math.Clamp(profile.Providers.Count * 36, 72, 200))), true))
                            {
                            foreach (var character in plugin.Config.Characters.Where(c => profile.Providers.Contains(c.ContentId)).OrderBy(c => c.World).ThenBy(c => c.Name))
                            {
                                var selected = providers.Contains(character.ContentId);
                                if (ImGui.Checkbox($"{character.Name}@{character.World}##itemProvider{character.ContentId}", ref selected))
                                { if (selected) providers.Add(character.ContentId); else providers.Remove(character.ContentId); changed = true; }
                            }
                            }
                            ImGui.EndChild();
                            if (providers.Any(id => !profile.Providers.Contains(id)))
                            {
                                UiTone.Wrapped(UiTone.Warning, "Some item providers are no longer selected above. Reselect them or remove them here.");
                                if (TraderStyle.SmallAction("Remove deselected providers")) { providers.RemoveAll(id => !profile.Providers.Contains(id)); changed = true; }
                            }
                        }
                    }
        return changed;
    }
}
