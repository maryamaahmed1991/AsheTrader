using System.Numerics;
using AsheTrader.Core.Ui;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

/// <summary>Persistent task navigation and a keyboard-friendly navigation palette.</summary>
internal sealed class WorkspaceShell
{
    private string query = "";
    private bool focusSearch;
    private bool requestSearch;
    private static readonly string[] Areas = ["Transfers", "Inventory", "Stores", "Fuel", "Utilities", "Timeline", "Ledger", "Connections", "Settings"];
    private static readonly int[] Pages = [1, 6, 7, 4, 8, 13, 14, 0, 5];
    private static readonly string[] Descriptions = ["Jobs, schedules and receipts", "Search all your stock", "Shop and supply items", "FC credits and storage", "Character unlocks", "History and unattended status", "Gil, item growth and treasure value", "PCs, plugins and characters", "Appearance and preferences"];
    private static readonly int[] PrimaryAreas = [0, 1, 2, 3, 6];
    private static readonly int[] MoreAreas = [4, 5, 7, 8];
    internal int Navigation(WorkspacePreferences preferences, bool connected, string state, string version)
    {
        var selected = preferences.Page;
        var activeArea = WorkspaceNavigation.Get(selected).Area;
        var available = ImGui.GetContentRegionAvail().X;
        var height = Math.Max(TraderStyle.Px(36), ImGui.GetFrameHeight());
        var gap = TraderStyle.Px(4);
        var brandWidth = ImGui.CalcTextSize("Ashe's Trader").X + TraderStyle.Px(42);
        var moreLabel = Array.Exists(MoreAreas, i => Areas[i] == activeArea) ? activeArea : "More";
        var moreWidth = ImGui.CalcTextSize(moreLabel).X + TraderStyle.Px(38);
        var stateWidth = ImGui.CalcTextSize(state).X + TraderStyle.Px(28);
        var required = brandWidth + moreWidth + height * 2 + stateWidth + gap * 10;
        foreach (var i in PrimaryAreas) required += ImGui.CalcTextSize(Areas[i]).X + TraderStyle.Px(36);
        var full = available >= required;
        var p = ImGui.GetCursorScreenPos();
        TraderStyle.DrawIcon(UiIcon.Store, p + new Vector2(TraderStyle.Px(16), height * .5f), TraderStyle.Accent, 11);
        ImGui.Dummy(new(brandWidth, height));
        ImGui.GetWindowDrawList().AddText(p + new Vector2(TraderStyle.Px(38), (height - ImGui.GetTextLineHeight()) * .5f), ImGui.GetColorU32(TraderStyle.Text), "Ashe's Trader");
        TraderStyle.Tooltip("Ashe's Trader · " + version);
        ImGui.SameLine(0, gap);
        if (full)
        {
            foreach (var i in PrimaryAreas)
            {
                if (NavigationRow(Areas[i], i, activeArea == Areas[i], height)) selected = ResolvePage(i, preferences);
                TraderStyle.Tooltip(Descriptions[i]); ImGui.SameLine(0, gap);
            }
            ImGui.PushStyleColor(ImGuiCol.Button, moreLabel != "More" ? TraderStyle.AccentSurface : Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.Text, moreLabel != "More" ? TraderStyle.Accent : TraderStyle.Muted);
            ImGui.PushStyleColor(ImGuiCol.Border, TraderStyle.Accent);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, moreLabel != "More" ? TraderStyle.OutlineWidth : 0);
            var morePosition = ImGui.GetCursorScreenPos();
            if (ImGui.Button("##MoreAreas", new(moreWidth, height))) ImGui.OpenPopup("MoreWorkspaces");
            var moreColor = ImGui.GetColorU32(moreLabel != "More" ? TraderStyle.Accent : TraderStyle.Muted);
            var draw = ImGui.GetWindowDrawList();
            draw.AddText(morePosition + new Vector2(TraderStyle.Px(12), (height - ImGui.GetTextLineHeight()) * .5f), moreColor, moreLabel);
            var chevron = morePosition + new Vector2(moreWidth - TraderStyle.Px(13), height * .5f);
            draw.AddTriangleFilled(chevron + new Vector2(-TraderStyle.Px(4), -TraderStyle.Px(2)), chevron + new Vector2(TraderStyle.Px(4), -TraderStyle.Px(2)), chevron + new Vector2(0, TraderStyle.Px(3)), moreColor);
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();
            if (ImGui.BeginPopup("MoreWorkspaces"))
            {
                foreach (var i in MoreAreas)
                {
                    if (ImGui.Selectable(Areas[i], activeArea == Areas[i])) selected = ResolvePage(i, preferences);
                    TraderStyle.Tooltip(Descriptions[i]);
                }
                ImGui.EndPopup();
            }
        }
        else
        {
            // Compact mode keeps the current workspace named and every route one selection away.
            ImGui.SetNextItemWidth(Math.Max(TraderStyle.Px(100), available - brandWidth - height * 2 - stateWidth - gap * 5));
            if (ImGui.BeginCombo("##Workspace", activeArea))
            {
                for (var i = 0; i < Areas.Length; i++)
                {
                    if (ImGui.Selectable(Areas[i], Areas[i] == activeArea)) selected = ResolvePage(i, preferences);
                    TraderStyle.Tooltip(Descriptions[i]);
                }
                ImGui.EndCombo();
            }
        }
        ImGui.SameLine(0, gap);
        if (HeaderIcon("FindWorkspace", UiIcon.Search, height, TraderStyle.Muted)) OpenSearch();
        TraderStyle.Tooltip("Go to a workspace · Ctrl+K");
        ImGui.SameLine(0, gap);
        if (HeaderIcon("ConnectionState", UiIcon.Clients, height, connected ? TraderStyle.Success : TraderStyle.Muted)) selected = preferences.ConnectionPage;
        TraderStyle.Tooltip((connected ? "Paired client connected" : "Paired client offline") + " · " + state + "\nOpen Connections · v" + version);
        ImGui.SameLine(0, gap);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Math.Max(0, (height - ImGui.GetTextLineHeight() - TraderStyle.Px(8)) * .5f));
        TraderStyle.Badge(state, state == "Working" ? TraderStyle.Success : state == "Needs attention" ? TraderStyle.Danger
            : state is "Paused" or "Recovering" ? TraderStyle.Gold : TraderStyle.Muted);
        TraderStyle.Tooltip("Current task status · open Timeline for recent activity.");
        return selected;
    }
    private static int ResolvePage(int index, WorkspacePreferences preferences)
        => index == 0 ? preferences.TransferPage : index == 7 ? preferences.ConnectionPage : Pages[index];
    private static bool HeaderIcon(string id, UiIcon icon, float height, Vector4 tone)
    {
        var p = ImGui.GetCursorScreenPos();
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        var clicked = ImGui.Button("##" + id, new(height));
        ImGui.PopStyleVar(); ImGui.PopStyleColor();
        TraderStyle.DrawIcon(icon, p + new Vector2(height * .5f), tone, 9);
        return clicked;
    }
    private static bool NavigationRow(string label, int icon, bool selected, float height)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.CalcTextSize(label).X + TraderStyle.Px(36), height);
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? TraderStyle.AccentSurface : Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, selected ? TraderStyle.OutlineWidth : 0);
        ImGui.PushStyleColor(ImGuiCol.Border, TraderStyle.Accent);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, height * .5f);
        var clicked = ImGui.Button("##" + label, size);
        ImGui.PopStyleVar(2); ImGui.PopStyleColor(2);
        var tone = selected ? TraderStyle.Accent : TraderStyle.Muted;
        TraderStyle.DrawIcon(icon switch { 1 => UiIcon.Search, 2 => UiIcon.Store, 3 => UiIcon.Fuel, 6 => UiIcon.Receipt, _ => UiIcon.Transfer }, p + new Vector2(TraderStyle.Px(15), height * .5f), tone, 7);
        ImGui.GetWindowDrawList().AddText(p + new Vector2(TraderStyle.Px(29), (height - ImGui.GetTextLineHeight()) * .5f), ImGui.GetColorU32(tone), label);
        return clicked;
    }
    private void OpenSearch() { requestSearch = true; }
    internal int Palette(int selected)
    {
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.K, false)) OpenSearch();
        if (requestSearch) { query = ""; focusSearch = true; requestSearch = false; ImGui.OpenPopup("Go to###WorkspacePalette"); }
        ImGui.SetNextWindowPos(ImGui.GetWindowPos() + new Vector2(ImGui.GetWindowWidth() * .5f, TraderStyle.Px(72)), ImGuiCond.Appearing, new Vector2(.5f, 0));
        ImGui.SetNextWindowSize(new(Math.Min(TraderStyle.Px(520), ImGui.GetMainViewport().WorkSize.X - TraderStyle.Px(32)), 0), ImGuiCond.Appearing);
        if (ImGui.BeginPopup("Go to###WorkspacePalette", ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (focusSearch) { ImGui.SetKeyboardFocusHere(); focusSearch = false; }
            TraderStyle.SearchField("##NavigationSearch", "Find a page or action…", ref query);
            ImGui.TextDisabled("Enter to open the first match · Escape to close");
            var first = true;
            if (ImGui.BeginChild("Results", new(0, TraderStyle.Px(320))))
            {
                foreach (var route in WorkspaceNavigation.Routes)
                {
                    if (!WorkspaceNavigation.Matches(route, query)) continue;
                    if (ImGui.Selectable($"{route.Area} / {route.Title}##{route.Id}", selected == route.Id) || first && ImGui.IsKeyPressed(ImGuiKey.Enter, false))
                    { selected = route.Id; ImGui.CloseCurrentPopup(); }
                    TraderStyle.Tooltip(route.Detail); first = false;
                }
                if (first) TraderStyle.EmptyState("No matching pages", "Try jobs, fuel, stock, characters or settings.");
            }
            ImGui.EndChild(); ImGui.EndPopup();
        }
        return selected;
    }
}
