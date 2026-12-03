using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal sealed partial class StorePanel
{
    // Keep search and status together; narrow windows stack the same controls.
    // Call EndTable only when this returns true.
    private static bool BeginStoreFilters(string id)
    {
        var wide = ImGui.GetContentRegionAvail().X >= TraderStyle.Px(580);
        if (!ImGui.BeginTable(id, wide ? 2 : 1, ImGuiTableFlags.SizingStretchProp)) return false;
        ImGui.TableSetupColumn("Search", ImGuiTableColumnFlags.WidthStretch);
        if (wide) ImGui.TableSetupColumn("Filter", ImGuiTableColumnFlags.WidthFixed, TraderStyle.Px(220));
        ImGui.TableNextRow(); ImGui.TableNextColumn();
        return true;
    }
}
