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
    private static readonly string[] Areas = ["Transfers", "Inventory", "Stores", "Fuel", "Utilities", "Connections", "Settings"];
    private static readonly int[] Pages = [1, 6, 7, 4, 8, 0, 5];
    private static readonly string[] Descriptions = ["Jobs, schedules and receipts", "Search all your stock", "Shop and supply items", "FC credits and storage", "Character unlocks", "PCs, plugins and characters", "Appearance and preferences"];
    internal int Navigation(WorkspacePreferences preferences, bool connected, string state, string version)
    {
        var selected = preferences.Page;
        ImGui.TextColored(TraderStyle.Text, "Ashe's Trader");
        ImGui.TextDisabled("Character operations");
        ImGui.Dummy(new(0, TraderStyle.Px(8)));
        if (TraderStyle.SecondaryButton("Go to…", new(-1, 32))) OpenSearch();
        TraderStyle.Tooltip("Quick navigation · Ctrl+K while this window is focused");
        ImGui.Dummy(new(0, TraderStyle.Px(8)));
        if (ImGui.BeginChild("NavigationItems", new(0, Math.Max(TraderStyle.Px(100), ImGui.GetContentRegionAvail().Y - TraderStyle.Px(80)))))
        {
            for (var i = 0; i < Areas.Length; i++)
            {
                if (i is 0 or 5)
                {
                    if (i == 5) ImGui.Dummy(new(0, TraderStyle.Px(16)));
                    ImGui.TextDisabled(i == 0 ? "WORKSPACE" : "SETUP");
                }
                var active = WorkspaceNavigation.Get(selected).Area == Areas[i];
                if (NavigationRow(Areas[i], i, active))
                    selected = i == 0 ? preferences.TransferPage : i == 5 ? preferences.ConnectionPage : Pages[i];
                TraderStyle.Tooltip(Descriptions[i]);
            }
        }
        ImGui.EndChild(); ImGui.Separator();
        TraderStyle.Badge(state, state == "Running" ? TraderStyle.Success : state == "Paused" ? TraderStyle.Gold : TraderStyle.Muted);
        ImGui.TextDisabled(connected ? "Paired PC connected" : "Paired PC offline");
        ImGui.TextDisabled(version);
        return selected;
    }
    private static bool NavigationRow(string label, int icon, bool selected)
    {
        var p = ImGui.GetCursorScreenPos(); var size = new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(TraderStyle.Px(32), ImGui.GetFrameHeight()));
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? TraderStyle.Elevated : TraderStyle.Sidebar);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        var clicked = ImGui.Button("##" + label, size); ImGui.PopStyleVar(); ImGui.PopStyleColor();
        var color = ImGui.GetColorU32(selected ? TraderStyle.Text : TraderStyle.Muted);
        var draw = ImGui.GetWindowDrawList();
        var c = p + new Vector2(TraderStyle.Px(16), size.Y * .5f); var r = TraderStyle.Px(5);
        draw.PushClipRect(p, p + size, true);
        // A single compact line-icon family; all shapes share the same stroke and footprint.
        if (icon == 1) { draw.AddCircle(c - new Vector2(r * .3f), r, color, 16, TraderStyle.Px(1)); draw.AddLine(c + new Vector2(r * .4f), c + new Vector2(r * 1.2f), color, TraderStyle.Px(1)); }
        else if (icon is 2 or 4) { draw.AddRect(c - new Vector2(r), c + new Vector2(r), color, TraderStyle.Px(1)); draw.AddLine(c - new Vector2(r, 0), c + new Vector2(r, 0), color); }
        else if (icon == 3) { draw.AddRect(c - new Vector2(r * .7f, r), c + new Vector2(r * .7f, r), color, TraderStyle.Px(1)); draw.AddLine(c + new Vector2(r * .7f, 0), c + new Vector2(r * 1.3f, r), color); }
        else if (icon == 5) { draw.AddRect(c - new Vector2(r * 1.2f, r * .8f), c + new Vector2(r * 1.2f, r * .5f), color); draw.AddLine(c + new Vector2(-r, r), c + new Vector2(r, r), color); }
        else if (icon == 6) { draw.AddCircle(c, r, color, 16); draw.AddCircle(c, r * .35f, color, 12); }
        else { draw.AddLine(c + new Vector2(-r, -r * .5f), c + new Vector2(r, -r * .5f), color); draw.AddLine(c + new Vector2(r, -r * .5f), c + new Vector2(r * .4f, -r * 1.1f), color); draw.AddLine(c + new Vector2(r, r * .5f), c + new Vector2(-r, r * .5f), color); draw.AddLine(c + new Vector2(-r, r * .5f), c + new Vector2(-r * .4f, r * 1.1f), color); }
        draw.AddText(p + new Vector2(TraderStyle.Px(32), (size.Y - ImGui.GetTextLineHeight()) * .5f), color, label);
        draw.PopClipRect();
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
