using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal static partial class TraderStyle
{
    internal static void Appearance(AsheTrader.Core.Ui.WorkspacePreferences preferences, Action save)
    {
        TraderStyle.Section("Appearance", "A soft light workspace, or a darker look for evening sessions.");
        var darkMode = preferences.DarkMode;
        if (TraderStyle.Toggle("Dark mode", ref darkMode)) { preferences.DarkMode = darkMode; save(); }
        TraderStyle.NextAction(180);
        if (TraderStyle.SecondaryButton("Use default appearance"))
        { preferences.DarkMode = false; preferences.Accent = 3; preferences.HighContrast = false; preferences.TextSize = 1; save(); }
        ImGui.Spacing();
        TraderStyle.Section("Text size", "Applies to every workspace, table, menu and help popup.");
        var textSize = preferences.TextSize;
        if (TraderStyle.Segmented("TextSize", TraderStyle.TextSizeNames, ref textSize))
        { preferences.TextSize = textSize; save(); }
        ImGui.TextWrapped("Comfortable is the default. Your Dalamud UI scale still applies on top.");
        ImGui.Spacing();
        TraderStyle.Section("Accent color", "Applied across every workspace");
        var accent = preferences.Accent;
        for (var i = 0; i < TraderStyle.AccentNames.Length; i++)
        {
            if (i > 0) TraderStyle.NextAction(38);
            if (TraderStyle.AccentChoice(i, accent == i)) { preferences.Accent = i; save(); }
        }
        ImGui.Spacing();
        var contrast = preferences.HighContrast;
        if (TraderStyle.Toggle("Higher contrast", ref contrast)) { preferences.HighContrast = contrast; save(); }
        ImGui.TextWrapped("Strengthens borders and secondary text. Sizes follow your Dalamud UI scale.");
        ImGui.Spacing();
    }

    // Draw at the current font's scale without changing the surrounding ImGui layout or style stack.
    internal static void DisplayText(string text, float scale, Vector4 color)
    {
        var p = ImGui.GetCursorScreenPos();
        var measured = ImGui.CalcTextSize(text);
        scale = Math.Min(scale, ImGui.GetContentRegionAvail().X / Math.Max(1, measured.X));
        if (scale < 1)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextWrapped(text);
            ImGui.PopStyleColor();
            return;
        }
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * scale, p, ImGui.GetColorU32(color), text);
        ImGui.Dummy(new(measured.X * scale, ImGui.GetTextLineHeight() * scale));
    }

    internal static void SummaryBubble(string id, UiIcon icon, string label, string value, string caption, Vector4 tone, bool compact = false)
    {
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var height = compact ? Px(88) : Px(152);
        var tint = Vector4.Lerp(Surface, tone, DarkMode ? .08f : .045f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, tint);
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Lerp(Border, tone, .12f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Px(16));
        ImGui.PushID(id);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Px(16)));
        if (ImGui.BeginChild("Content", new(width, height), true, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (!compact)
            {
                var iconPos = ImGui.GetCursorScreenPos();
                ImGui.GetWindowDrawList().AddCircleFilled(iconPos + new Vector2(Px(18)), Px(18), ImGui.GetColorU32(Vector4.Lerp(tint, tone, .12f)));
                DrawIcon(icon, iconPos + new Vector2(Px(18)), tone, 10);
                ImGui.Dummy(new(Px(36)));
                ImGui.SameLine(0, Px(10));
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Px(8));
                ImGui.TextColored(Muted, label);
            }
            else ImGui.TextColored(Muted, label);
            DisplayText(value, compact ? 1.25f : 1.7f, tone);
            if (!compact) ImGui.TextColored(Muted, caption);
        }
        ImGui.EndChild(); ImGui.PopStyleVar(2); ImGui.PopStyleColor(2); ImGui.PopID();
    }

    internal static bool Segmented(string id, IReadOnlyList<string> labels, ref int selected)
    {
        ImGui.PushID(id); ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Px(18));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(Px(18), Px(8)));
        var changed = false;
        for (var i = 0; i < labels.Count; i++)
        {
            if (i > 0) NextAction(ImGui.CalcTextSize(labels[i]).X / Scale + 40);
            ImGui.PushStyleColor(ImGuiCol.Button, i == selected ? Vector4.Lerp(Surface, Accent, .13f) : Elevated);
            ImGui.PushStyleColor(ImGuiCol.Text, i == selected ? Accent : Muted);
            if (ImGui.Button(labels[i])) { selected = i; changed = true; }
            ImGui.PopStyleColor(2);
        }
        ImGui.PopStyleVar(2); ImGui.PopID(); return changed;
    }
}
