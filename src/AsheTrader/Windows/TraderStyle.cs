using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AsheTrader.Windows;

/// <summary>Native design tokens and scoped components. Logical dimensions scale exactly once.</summary>
internal static partial class TraderStyle
{
    internal static bool DarkMode { get; private set; }
    internal static Vector4 Background => DarkMode ? new(.098f, .106f, .125f, 1) : new(.980f, .980f, .988f, 1);
    internal static Vector4 Sidebar => DarkMode ? new(.078f, .086f, .102f, 1) : new(.945f, .949f, .961f, 1);
    internal static Vector4 Surface => DarkMode ? new(.125f, .137f, .165f, 1) : Vector4.One;
    internal static Vector4 Elevated => DarkMode ? new(.17f, .185f, .216f, 1) : new(.938f, .941f, .957f, 1);
    internal static Vector4 Border => DarkMode ? (highContrast ? new(.40f, .42f, .46f, 1) : new(.23f, .245f, .275f, 1))
        : (highContrast ? new(.49f, .51f, .57f, 1) : new(.855f, .863f, .894f, 1));
    internal static Vector4 Text => DarkMode ? new(.94f, .94f, .96f, 1) : new(.145f, .157f, .192f, 1);
    internal static Vector4 Muted => DarkMode ? (highContrast ? new(.80f, .82f, .86f, 1) : new(.68f, .70f, .76f, 1))
        : (highContrast ? new(.27f, .29f, .34f, 1) : new(.388f, .412f, .467f, 1));
    internal static Vector4 Accent { get; private set; } = new(.608f, .255f, .420f, 1);
    internal static Vector4 Rose => Accent;
    internal static Vector4 Gold => DarkMode ? new(.93f, .73f, .40f, 1) : new(.53f, .35f, .08f, 1);
    internal static Vector4 Danger => DarkMode ? new(.97f, .59f, .63f, 1) : new(.70f, .20f, .27f, 1);
    internal static Vector4 Success => DarkMode ? new(.48f, .85f, .66f, 1) : new(.09f, .43f, .27f, 1);
    internal static Vector4 Information => DarkMode ? new(.55f, .74f, .98f, 1) : new(.19f, .39f, .69f, 1);
    private static Vector4 Hover => Vector4.Lerp(Elevated, Accent, .09f);
    private static Vector4 Active => Vector4.Lerp(Elevated, Accent, .17f);
    private static Vector4 OnAccent => DarkMode ? new(.045f, .05f, .07f, 1) : Vector4.One;
    internal static readonly string[] AccentNames = ["Iris", "Blue", "Jade", "Rose", "Amber"];
    private static readonly Vector4[] DarkAccents = [new(.62f, .66f, .96f, 1), new(.48f, .72f, .98f, 1), new(.43f, .80f, .68f, 1), new(.94f, .66f, .78f, 1), new(.93f, .73f, .40f, 1)];
    private static readonly Vector4[] LightAccents = [new(.38f, .34f, .70f, 1), new(.18f, .38f, .68f, 1), new(.08f, .43f, .33f, 1), new(.608f, .255f, .420f, 1), new(.53f, .35f, .08f, 1)];
    private static Vector4[] Accents => DarkMode ? DarkAccents : LightAccents;
    private static bool highContrast;
    internal const float ControlHeight = 34;
    internal const float Radius = 10;
    internal static float TextScale { get; private set; } = 1;
    internal static Func<IDisposable>? PushHeadingFont { get; set; }
    internal static readonly string[] TextSizeNames = ["Standard", "Comfortable", "Large"];
    internal static float FontPixels(int size) => size switch { 0 => 18, 2 => 23, _ => 20 };
    internal static float Scale => ImGuiHelpers.GlobalScale * TextScale;
    internal static float Px(float value) => value * Scale;
    private static readonly Stack<bool> Sections = [];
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
        draw.AddRectFilled(position, position + size, ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, .10f)), Px(4));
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
            ImGui.PushStyleColor(ImGuiCol.Text, Text); ImGui.PushStyleColor(ImGuiCol.TextDisabled, Muted); ImGui.PushStyleColor(ImGuiCol.Border, Border);
            ImGui.PushStyleColor(ImGuiCol.TitleBg, Sidebar); ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Sidebar); ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, Sidebar);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Surface); ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Elevated); ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Hover);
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
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(Px(12), Px(6)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(Px(8), Px(8)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new Vector2(Px(8), Px(4)));
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(Px(12), Px(6)));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Px(14)); ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Px(Radius));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Px(Radius)); ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Px(12));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, Px(4)); ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, Px(4));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, Px(1)); ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, Px(1));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, highContrast ? Px(1) : 0); ImGui.PushStyleVar(ImGuiStyleVar.IndentSpacing, Px(16));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, Px(8));
        }
        public void Dispose() { if (active) { ImGui.PopStyleVar(16); ImGui.PopStyleColor(41); } }
    }
}
