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
    internal int Navigation(WorkspacePreferences preferences, bool connected, string state, string version)
    {
        var selected = preferences.Page;
        var brand = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(brand,brand+new Vector2(TraderStyle.Px(32)),ImGui.GetColorU32(TraderStyle.Elevated),TraderStyle.Px(8));
        TraderStyle.DrawIcon(UiIcon.Transfer,brand+new Vector2(TraderStyle.Px(16)),TraderStyle.Accent,9);
        ImGui.Dummy(new(TraderStyle.Px(32))); ImGui.SameLine();
        ImGui.BeginGroup(); ImGui.TextColored(TraderStyle.Text,"Ashe's"); ImGui.TextDisabled("Trader"); ImGui.EndGroup();
        ImGui.Dummy(new(0, TraderStyle.Px(8)));
        if (TraderStyle.SecondaryButton("Go to…", new(-1, 32))) OpenSearch();
        TraderStyle.Tooltip("Quick navigation · Ctrl+K while this window is focused");
        ImGui.Dummy(new(0, TraderStyle.Px(8)));
        if (ImGui.BeginChild("NavigationItems", new(0, Math.Max(TraderStyle.Px(100), ImGui.GetContentRegionAvail().Y - (3 * ImGui.GetTextLineHeightWithSpacing() + TraderStyle.Px(18))))))
        {
            for (var i = 0; i < Areas.Length; i++)
            {
                if (i is 0 or 7)
                {
                    if (i == 7) ImGui.Dummy(new(0, TraderStyle.Px(16)));
                    ImGui.TextDisabled(i == 0 ? "WORKSPACE" : "SETUP");
                }
                var active = WorkspaceNavigation.Get(selected).Area == Areas[i];
                if (NavigationRow(Areas[i], i, active))
                    selected = i == 0 ? preferences.TransferPage : i == 7 ? preferences.ConnectionPage : Pages[i];
                TraderStyle.Tooltip(Descriptions[i]);
            }
        }
        ImGui.EndChild(); ImGui.Separator();
        TraderStyle.Badge(state, state == "Working" ? TraderStyle.Success : state is "Paused" or "Needs attention" or "Recovering" ? TraderStyle.Gold : TraderStyle.Muted);
        TraderStyle.StatusLine(connected ? "Connected" : "Offline",connected?TraderStyle.Success:TraderStyle.Muted,UiIcon.Clients);
        TraderStyle.Tooltip(connected ? "Your paired game client is connected." : "Your paired game client is offline. Open Connections to pair or reconnect.");
        ImGui.TextDisabled(version);
        return selected;
    }
    private static bool NavigationRow(string label, int icon, bool selected)
    {
        var p = ImGui.GetCursorScreenPos(); var size = new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(TraderStyle.Px(40), ImGui.GetFrameHeight()));
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? Vector4.Lerp(TraderStyle.Sidebar,TraderStyle.Accent,.15f) : TraderStyle.Sidebar);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        var clicked = ImGui.Button("##" + label, size); ImGui.PopStyleVar(); ImGui.PopStyleColor();
        var color = ImGui.GetColorU32(selected ? TraderStyle.Text : TraderStyle.Muted);
        var draw = ImGui.GetWindowDrawList();
        var c = p + new Vector2(TraderStyle.Px(16), size.Y * .5f); var r = TraderStyle.Px(5);
        draw.PushClipRect(p, p + size, true);
        TraderStyle.DrawIcon(icon switch { 1 => UiIcon.Search, 2 => UiIcon.Store, 3 => UiIcon.Fuel, 4 => UiIcon.Tools, 5 => UiIcon.Clock, 6 => UiIcon.Receipt, 7 => UiIcon.Clients, 8 => UiIcon.Settings, _ => UiIcon.Transfer },c,selected?TraderStyle.Accent:TraderStyle.Muted,7);
        if(selected) draw.AddRectFilled(p+new Vector2(0,TraderStyle.Px(10)),p+new Vector2(TraderStyle.Px(3),size.Y-TraderStyle.Px(10)),ImGui.GetColorU32(TraderStyle.Accent),TraderStyle.Px(2));
        draw.AddText(p + new Vector2(TraderStyle.Px(36), (size.Y - ImGui.GetTextLineHeight()) * .5f), color, label);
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
