using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal static partial class TraderStyle
{
    internal static void Appearance(AsheTrader.Core.Ui.WorkspacePreferences preferences, Action save)
    {
        if (BeginSurface("AppearanceSurface"))
        {
            Section("Make yourself at home", "Rose Atelier · your workspace, your way");
            ImGui.Spacing();
            var darkMode = preferences.DarkMode;
            if (Toggle("Dark mode", ref darkMode)) { preferences.DarkMode = darkMode; save(); }
            NextAction("Use default appearance");
            if (SecondaryButton("Use default appearance"))
            { preferences.DarkMode = false; preferences.Accent = 3; preferences.HighContrast = false; preferences.TextSize = 1; save(); }
            ImGui.Dummy(new(0, Px(8)));
            Guide("Text size", "Applies to every workspace, table and help popup. Comfortable is the default. Dalamud’s UI scale is applied on top.");
            var textSize = preferences.TextSize;
            if (Segmented("TextSize", TextSizeNames, ref textSize)) { preferences.TextSize = textSize; save(); }
            ImGui.Dummy(new(0, Px(8)));
            Guide("Accent color", "Used for selected controls and primary actions. Gains stay green and losses stay red.");
            var accent = preferences.Accent;
            for (var i = 0; i < AccentNames.Length; i++)
            {
                if (i > 0) NextAction(38);
                if (AccentChoice(i, accent == i)) { preferences.Accent = i; save(); }
            }
            NextAction(100); ImGui.AlignTextToFramePadding(); ImGui.TextColored(Muted, AccentNames[Math.Clamp(accent, 0, AccentNames.Length - 1)]);
            ImGui.Dummy(new(0, Px(8)));
            var contrast = preferences.HighContrast;
            if (Toggle("Higher contrast", ref contrast)) { preferences.HighContrast = contrast; save(); }
            Tooltip("Stronger boundaries and secondary text while keeping the selected theme.");
        }
        EndSurface();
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

    internal static void SummaryBubble(string id, UiIcon icon, string label, string value, string caption, Vector4 tone, bool compact = false, bool hero = false)
    {
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var height = compact ? Px(88) : Px(134);
        var background = hero ? AccentSurface : Surface;
        SurfaceShadow(ImGui.GetCursorScreenPos(), new(width, height));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, background);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Px(SurfaceRadius));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Px(18), Px(16)));
        ImGui.PushID(id);
        if (ImGui.BeginChild("Content", new(width, height), true, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var p = ImGui.GetCursorScreenPos();
            DrawIcon(icon, p + new Vector2(Px(8), ImGui.GetTextLineHeight() * .5f), hero ? Accent : Muted, 7);
            ImGui.Dummy(new(Px(24), ImGui.GetTextLineHeight())); ImGui.SameLine(0, 0);
            ImGui.TextColored(Muted, label);
            ImGui.Dummy(new(0, Px(2)));
            // Use rasterized sizes, never stretch a small glyph atlas or shrink below the body font.
            var font = (compact ? PushHeadingFont : PushDisplayFont)?.Invoke();
            if (ImGui.CalcTextSize(value).X > ImGui.GetContentRegionAvail().X)
            {
                font?.Dispose(); font = PushHeadingFont?.Invoke();
                if (ImGui.CalcTextSize(value).X > ImGui.GetContentRegionAvail().X) { font?.Dispose(); font = null; }
            }
            try { ImGui.PushStyleColor(ImGuiCol.Text, tone); ImGui.TextWrapped(value); ImGui.PopStyleColor(); }
            finally { font?.Dispose(); }
            if (!compact) { ImGui.PushStyleColor(ImGuiCol.Text, Muted); ImGui.TextWrapped(caption); ImGui.PopStyleColor(); }
        }
        ImGui.EndChild(); ImGui.PopID(); ImGui.PopStyleVar(2); ImGui.PopStyleColor();
    }

    internal static float SegmentedWidth(IReadOnlyList<string> labels)
    {
        var width = ImGui.GetStyle().ItemSpacing.X * Math.Max(0, labels.Count - 1);
        for (var i = 0; i < labels.Count; i++) width += ImGui.CalcTextSize(labels[i]).X + Px(36);
        return width;
    }
    internal static bool Segmented(string id, IReadOnlyList<string> labels, ref int selected)
    {
        ImGui.PushID(id); ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Px(18));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(Px(18), FramePaddingY));
        var changed = false;
        for (var i = 0; i < labels.Count; i++)
        {
            if (i > 0) NextAction(ImGui.CalcTextSize(labels[i]).X / Scale + 36);
            ImGui.PushStyleColor(ImGuiCol.Button, i == selected ? AccentSurface : Elevated);
            ImGui.PushStyleColor(ImGuiCol.Text, i == selected ? Accent : Muted);
            ImGui.PushStyleColor(ImGuiCol.Border, i == selected ? Accent : Outline);
            if (ImGui.Button(labels[i])) { selected = i; changed = true; }
            ImGui.PopStyleColor(3);
        }
        ImGui.PopStyleVar(2); ImGui.PopID(); return changed;
    }
}
