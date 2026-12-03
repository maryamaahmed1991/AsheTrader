using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AsheTrader.Windows;

/// <summary>Native design tokens and scoped components. Logical dimensions scale exactly once.</summary>
internal static partial class TraderStyle
{
    internal static bool DarkMode { get; private set; }
    internal static Vector4 Background => DarkMode ? new(.129f, .106f, .129f, 1) : new(.988f, .973f, .980f, 1);
    internal static Vector4 Sidebar => DarkMode ? new(.169f, .133f, .169f, 1) : new(.965f, .929f, .949f, 1);
    internal static Vector4 Surface => DarkMode ? new(.188f, .153f, .188f, 1) : Vector4.One;
    internal static Vector4 Elevated => DarkMode ? new(.231f, .184f, .224f, 1) : new(.973f, .949f, .961f, 1);
    // Separators are quieter than the edges of controls and surfaces.
    internal static Vector4 Border => DarkMode ? (highContrast ? new(.56f, .48f, .54f, 1) : new(.37f, .30f, .35f, 1))
        : (highContrast ? new(.48f, .40f, .46f, 1) : new(.78f, .72f, .76f, 1));
    internal static Vector4 Outline => DarkMode ? (highContrast ? new(.72f, .65f, .70f, 1) : new(.51f, .43f, .49f, 1))
        : (highContrast ? new(.36f, .30f, .35f, 1) : new(.58f, .51f, .56f, 1));
    internal static Vector4 Shadow => new(0, 0, 0, DarkMode ? .20f : .08f);
    internal static float OutlineWidth => Px(highContrast ? 1.5f : 1);
    internal static Vector4 Text => DarkMode ? new(.969f, .929f, .957f, 1) : new(.208f, .165f, .208f, 1);
    internal static Vector4 Muted => DarkMode ? (highContrast ? new(.86f, .80f, .84f, 1) : new(.784f, .714f, .769f, 1))
        : (highContrast ? new(.32f, .26f, .31f, 1) : new(.451f, .380f, .439f, 1));
    internal static Vector4 Accent { get; private set; } = new(.608f, .255f, .420f, 1);
    internal static Vector4 Rose => Accent;
    internal static Vector4 Gold => DarkMode ? new(.93f, .73f, .40f, 1) : new(.53f, .35f, .08f, 1);
    internal static Vector4 Danger => DarkMode ? new(.97f, .59f, .63f, 1) : new(.70f, .20f, .27f, 1);
    internal static Vector4 Success => DarkMode ? new(.48f, .85f, .66f, 1) : new(.09f, .43f, .27f, 1);
    internal static Vector4 Information => DarkMode ? new(.55f, .74f, .98f, 1) : new(.19f, .39f, .69f, 1);
    internal static Vector4 AccentSurface => Vector4.Lerp(Surface, Accent, DarkMode ? .18f : .12f);
    private static Vector4 Hover => Vector4.Lerp(Elevated, Accent, .09f);
    private static Vector4 Active => Vector4.Lerp(Elevated, Accent, .17f);
    private static Vector4 OnAccent => DarkMode ? new(.045f, .05f, .07f, 1) : Vector4.One;
    internal static readonly string[] AccentNames = ["Iris", "Blue", "Jade", "Rose", "Amber"];
    private static readonly Vector4[] DarkAccents = [new(.62f, .66f, .96f, 1), new(.48f, .72f, .98f, 1), new(.43f, .80f, .68f, 1), new(.94f, .66f, .78f, 1), new(.93f, .73f, .40f, 1)];
    private static readonly Vector4[] LightAccents = [new(.38f, .34f, .70f, 1), new(.18f, .38f, .68f, 1), new(.08f, .43f, .33f, 1), new(.608f, .255f, .420f, 1), new(.53f, .35f, .08f, 1)];
    private static Vector4[] Accents => DarkMode ? DarkAccents : LightAccents;
    private static bool highContrast;
    internal const float ControlHeight = 36;
    internal const float Radius = 12;
    internal const float SurfaceRadius = 20;
    internal static float TextScale { get; private set; } = 1;
    internal static Func<IDisposable>? PushHeadingFont { get; set; }
    internal static Func<IDisposable>? PushTitleFont { get; set; }
    internal static Func<IDisposable>? PushDisplayFont { get; set; }
    internal static readonly string[] TextSizeNames = ["Standard", "Comfortable", "Large"];
    internal static float FontPixels(int size) => size switch { 0 => 18, 2 => 23, _ => 20 };
    internal static float Scale => ImGuiHelpers.GlobalScale * TextScale;
    internal static float Px(float value) => value * Scale;
    internal static float FramePaddingY => Math.Max(Px(6), (Px(ControlHeight) - ImGui.GetFontSize()) * .5f);
    private static readonly Stack<bool> Sections = [];
    private static readonly Stack<(Vector2 Start, float Width, bool Open)> Surfaces = [];
    internal static ThemeScope Theme(int accent = 3, bool contrast = false, bool darkMode = false, int textSize = 1)
    {
        TextScale = FontPixels(textSize) / 17f;
        DarkMode = darkMode;
        Accent = Accents[Math.Clamp(accent, 0, Accents.Length - 1)];
        highContrast = contrast;
        return new ThemeScope(true);
    }
    internal static void Section(string title, string? subtitle = null)
    {
        using (PushHeadingFont?.Invoke())
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Text);
            ImGui.TextWrapped(title);
            ImGui.PopStyleColor();
        }
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            ImGui.TextWrapped(subtitle);
            ImGui.PopStyleColor();
        }
    }
    /// <remarks>Always call EndCard. Auto-height sections are groups, not nested scrolling cards.</remarks>
    internal static bool BeginCard(string id, float height = 0)
    {
        Sections.Push(height > 0);
        if (height > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Surface);
            return ImGui.BeginChild(id, new Vector2(0, Px(height)), true, ImGuiWindowFlags.AlwaysUseWindowPadding);
        }
        ImGui.PushID(id);
        ImGui.BeginGroup();
        return true;
    }
    internal static void EndCard()
    {
        if (Sections.Pop()) { ImGui.EndChild(); ImGui.PopStyleColor(); }
        else { ImGui.EndGroup(); ImGui.PopID(); }
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
    }
    /// <summary>Auto-height, padded surface using the supported ImGui table API. Do not nest surfaces.</summary>
    internal static bool BeginSurface(string id)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        draw.ChannelsSplit(2); draw.ChannelsSetCurrent(1);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(Px(20), Px(16)));
        var open = ImGui.BeginTable(id, 1, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.PadOuterX);
        Surfaces.Push((start, width, open));
        if (open) { ImGui.TableNextColumn(); ImGui.BeginGroup(); }
        ImGui.PopStyleVar();
        return open;
    }
    internal static void EndSurface()
    {
        var surface = Surfaces.Pop();
        if (surface.Open) { ImGui.EndGroup(); ImGui.EndTable(); }
        var draw = ImGui.GetWindowDrawList();
        draw.ChannelsSetCurrent(0);
        if (surface.Open)
        {
            var end = new Vector2(surface.Start.X + surface.Width, ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y);
            SurfaceShadow(surface.Start, end - surface.Start);
            draw.AddRectFilled(surface.Start, end, ImGui.GetColorU32(Surface), Px(SurfaceRadius));
            // Inset the stroke so it remains inside the parent clip rectangle.
            var inset = new Vector2(OutlineWidth * .5f);
            draw.AddRect(surface.Start + inset, end - inset, ImGui.GetColorU32(Outline), Px(SurfaceRadius), ImDrawFlags.None, OutlineWidth);
        }
        draw.ChannelsMerge(); ImGui.Spacing();
    }
    internal static void SurfaceShadow(Vector2 position, Vector2 size)
    {
        var offset = new Vector2(0, Px(2));
        ImGui.GetWindowDrawList().AddRectFilled(position + offset, position + size + offset, ImGui.GetColorU32(Shadow), Px(SurfaceRadius));
    }
    internal static bool PrimaryButton(string label, Vector2 size = default)
        => Button(label, size, Accent, Vector4.Lerp(Accent, Vector4.One, .12f), Vector4.Lerp(Accent, OnAccent, .12f), OnAccent);
    internal static bool SecondaryButton(string label, Vector2 size = default)
        => Button(label, size, Elevated, Hover, Active, Text);
    internal static bool DangerButton(string label, Vector2 size = default)
        => Button(label, size, Vector4.Lerp(Surface, Danger, .12f), Vector4.Lerp(Surface, Danger, .22f), Vector4.Lerp(Surface, Danger, .30f), Danger);
    private static bool Button(string label, Vector2 size, Vector4 normal, Vector4 hovered, Vector4 active, Vector4 text)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, normal); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active); ImGui.PushStyleColor(ImGuiCol.Text, text);
        try { return VisualButton(label, new(size.X > 0 ? Px(size.X) : size.X, Math.Max(ImGui.GetFrameHeight(), Px(size.Y > 0 ? size.Y : ControlHeight))), IconFor(label)); }
        finally { ImGui.PopStyleColor(4); }
    }
    internal static void Badge(string text, Vector4 color)
    {
        var position = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(text) + new Vector2(Px(28), Px(8));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(position, position + size, ImGui.GetColorU32(Vector4.Lerp(Surface, color, .12f)), size.Y * .5f);
        draw.AddRect(position, position + size, ImGui.GetColorU32(Vector4.Lerp(Outline, color, .25f)), size.Y * .5f, ImDrawFlags.None, OutlineWidth);
        draw.AddCircleFilled(position + new Vector2(Px(9),size.Y*.5f),Px(3),ImGui.GetColorU32(color));
        draw.AddText(position + new Vector2(Px(18), Px(4)), ImGui.GetColorU32(color), text);
        ImGui.Dummy(size);
    }
    internal static bool NavButton(string id, string label, string detail, bool selected, Vector2 size = default)
    {
        var position = ImGui.GetCursorScreenPos();
        var actual = new Vector2(size.X > 0 ? Px(size.X) : ImGui.GetContentRegionAvail().X, Math.Max(Px(size.Y > 0 ? size.Y : 48), ImGui.GetTextLineHeight() * 2 + Px(12)));
        ImGui.PushStyleColor(ImGuiCol.Button, selected ? Vector4.Lerp(Sidebar, Accent, .16f) : new Vector4(0));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Elevated); ImGui.PushStyleColor(ImGuiCol.ButtonActive, Active);
        var clicked = ImGui.Button("##" + id, actual);
        ImGui.PopStyleColor(3);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(position, position + actual, true);
        draw.AddText(position + new Vector2(Px(12), Px(6)), ImGui.GetColorU32(selected ? Accent : Text), label);
        draw.AddText(position + new Vector2(Px(12), Px(6) + ImGui.GetTextLineHeight()), ImGui.GetColorU32(Muted), detail);
        draw.PopClipRect();
        Tooltip(label + " · " + detail);
        return clicked;
    }
    // Value-type scope avoids a theme allocation on every rendered frame.
    internal readonly struct ThemeScope : IDisposable
    {
        private readonly bool active;
        internal ThemeScope(bool active)
        {
            this.active = active;
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Background); ImGui.PushStyleColor(ImGuiCol.ChildBg, Background); ImGui.PushStyleColor(ImGuiCol.PopupBg, Surface);
            ImGui.PushStyleColor(ImGuiCol.Text, Text); ImGui.PushStyleColor(ImGuiCol.TextDisabled, Muted); ImGui.PushStyleColor(ImGuiCol.Border, Outline);
            ImGui.PushStyleColor(ImGuiCol.TitleBg, Sidebar); ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Sidebar); ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, Sidebar);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Elevated); ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Hover); ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Active);
            ImGui.PushStyleColor(ImGuiCol.Button, Elevated); ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Hover); ImGui.PushStyleColor(ImGuiCol.ButtonActive, Active);
            ImGui.PushStyleColor(ImGuiCol.Header, Elevated); ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Hover); ImGui.PushStyleColor(ImGuiCol.HeaderActive, Active);
            ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent); ImGui.PushStyleColor(ImGuiCol.SliderGrab, Accent); ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Accent);
            ImGui.PushStyleColor(ImGuiCol.Separator, Border); ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, Accent); ImGui.PushStyleColor(ImGuiCol.SeparatorActive, Accent);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Background); ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, Border); ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, Muted); ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, Accent);
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, Surface); ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, Border); ImGui.PushStyleColor(ImGuiCol.TableBorderLight, new Vector4(Border.X, Border.Y, Border.Z, .45f));
            ImGui.PushStyleColor(ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0)); ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, DarkMode ? new Vector4(1, 1, 1, .018f) : new Vector4(.15f, .17f, .22f, .025f));
            ImGui.PushStyleColor(ImGuiCol.TextSelectedBg, new Vector4(Accent.X, Accent.Y, Accent.Z, .3f)); ImGui.PushStyleColor(ImGuiCol.PlotHistogram, Accent);
            ImGui.PushStyleColor(ImGuiCol.Tab, Background); ImGui.PushStyleColor(ImGuiCol.TabHovered, Hover);
            ImGui.PushStyleColor(ImGuiCol.TabActive, Elevated); ImGui.PushStyleColor(ImGuiCol.TabUnfocused, Sidebar); ImGui.PushStyleColor(ImGuiCol.TabUnfocusedActive, Elevated);
            ImGui.PushStyleColor(ImGuiCol.NavHighlight, Accent);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Px(16), Px(16)));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(Px(12), FramePaddingY));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(Px(8), Px(8)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new Vector2(Px(8), Px(4)));
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(Px(12), Px(6)));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Px(18)); ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Px(SurfaceRadius));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Px(Radius)); ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Px(12));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, Px(6)); ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, Px(6));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, OutlineWidth); ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, OutlineWidth);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, OutlineWidth); ImGui.PushStyleVar(ImGuiStyleVar.IndentSpacing, Px(16));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, Px(10));
        }
        public void Dispose() { if (active) { ImGui.PopStyleVar(16); ImGui.PopStyleColor(41); } }
    }
}
