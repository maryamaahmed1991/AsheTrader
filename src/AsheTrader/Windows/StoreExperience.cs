using System.Numerics;
using AsheTrader.Core.Store;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    private static Vector4 SupplierTone(string state) => state == "ready" ? TraderStyle.Success : state == "unknown" ? TraderStyle.Muted : TraderStyle.Gold;
    private static void DrawSupplierReadiness(FriendOffer offer)
    {
        var state = StorePresentation.Readiness(offer.Delivery, DateTimeOffset.UtcNow);
        TraderStyle.Badge(StorePresentation.ReadinessLabel(state), SupplierTone(state));
        TraderStyle.Tooltip(StorePresentation.ReadinessHint(state));
        ImGui.SameLine();
        TraderStyle.Help("SupplierReadiness", "When will delivery start?", StorePresentation.ReadinessHint(state)
            + "\nReadiness updates about once a minute. It is separate from stock publication and is not a guarantee of an immediate start.");
        if (state != "ready") ImGui.TextWrapped(StorePresentation.ReadinessHint(state));
    }

    private static void DrawStockCount(FriendOffer offer, StoreStockItem item)
    {
        ImGui.PushID($"stock{item.ItemId}:{item.HighQuality}");
        ImGui.PushStyleColor(ImGuiCol.Text, item.Quantity > 0 ? TraderStyle.Accent : TraderStyle.Muted);
        if (ImGui.Selectable($"{item.Quantity:N0}##quantity")) ImGui.OpenPopup("Breakdown");
        ImGui.PopStyleColor();
        TraderStyle.Tooltip("View published, reserved and available stock");
        if (ImGui.BeginPopup("Breakdown"))
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + TraderStyle.Px(330));
            TraderStyle.Section(item.Name + (item.HighQuality ? " · HQ" : ""));
            var count = offer.Stock?.FirstOrDefault(s => s.ItemId == item.ItemId && s.HighQuality == item.HighQuality);
            if (count != null)
            {
                ImGui.TextUnformatted($"Published stock     {count.Published:N0}");
                ImGui.TextUnformatted($"Reserved stock      {count.Reserved:N0}");
                ImGui.Separator();
            }
            else ImGui.TextWrapped("This service does not provide a reservation breakdown yet.");
            ImGui.TextColored(TraderStyle.Accent, $"Available to request     {item.Quantity:N0}");
            ImGui.TextWrapped($"Published {offer.UpdatedAt.ToLocalTime():g}");
            ImGui.Spacing();
            ImGui.TextWrapped("Only this supplier's shared items are counted. Inventory search may include other characters, items or storage. Published counts come from cached inventory; they are not a live stock check.");
            ImGui.PopTextWrapPos(); ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private void DrawShopRefreshState()
    {
        var failed = shopCatalogue ? plugin.Store.BrowseError : plugin.Friends.OffersError;
        var at = shopCatalogue ? plugin.Store.SelectedAccess?.Url == shopAccess?.Url ? plugin.Store.Catalogue?.RetrievedAt : null
            : plugin.Friends.SelectedAccess?.Url == shopAccess?.Url ? plugin.Friends.OffersUpdatedAt : null;
        if (plugin.Store.Busy || plugin.Friends.Busy) TraderStyle.Loading("Refreshing stock…");
        else if (failed.Length > 0) TraderStyle.Badge("Refresh failed · cached results", TraderStyle.Gold);
        else if (at == null) TraderStyle.Badge("Waiting for stock", TraderStyle.Muted);
        else TraderStyle.Badge($"Fetched {at.Value.ToLocalTime():t}", TraderStyle.Muted);
        TraderStyle.Tooltip("Checks the hosted snapshot every 30 seconds while open. Fetch time is not the time inventory was observed in game.");
        if (failed.Length > 0) UiTone.Wrapped(UiTone.Warning, failed);
    }
}

internal static partial class TraderStyle
{
    /// <summary>Read-only milestones, wrapped at small widths. Never an interactive step selector.</summary>
    internal static void Journey(string id, IReadOnlyList<string> labels, int completed, bool warning = false)
    {
        ImGui.PushID(id);
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        for (var i = 0; i < labels.Count; i++)
        {
            var caption = labels[i] == "Paid" && i == completed ? "Awaiting payment" : labels[i];
            var width = ImGui.CalcTextSize(caption).X + Px(38);
            if (i > 0 && right - ImGui.GetItemRectMax().X > width + Px(12)) ImGui.SameLine();
            var p = ImGui.GetCursorScreenPos();
            var tone = i < completed ? Success : i == completed ? warning ? Gold : Accent : Muted;
            DrawIcon(i < completed ? UiIcon.Check : i == completed ? UiIcon.Clock : UiIcon.None, p + new Vector2(Px(9), ImGui.GetTextLineHeight()*.5f), tone, 6);
            ImGui.Dummy(new(Px(22), ImGui.GetTextLineHeight())); ImGui.SameLine();
            ImGui.TextColored(tone, caption);
        }
        ImGui.PopID(); ImGui.Spacing();
    }
}
