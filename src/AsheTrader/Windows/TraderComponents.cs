using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

internal static partial class TraderStyle
{
    /// <summary>Continue a toolbar on the same line only when its next control fits.</summary>
    internal static void NextAction(float logicalWidth)
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (right - ImGui.GetItemRectMax().X >= Px(logicalWidth) + ImGui.GetStyle().ItemSpacing.X)
            ImGui.SameLine();
    }

    internal static void NextAction(string label)
        => NextAction(ImGui.CalcTextSize(label).X / Scale + 48);

    internal static float ListHeight(float reserve = 48, float minimum = 160, float maximum = 520)
        => Math.Clamp(ImGui.GetContentRegionAvail().Y - Px(reserve), Px(minimum), Px(maximum));

    internal static void FieldLabel(string label)
    {
        ImGui.TextColored(Muted, label);
        ImGui.SetNextItemWidth(-1);
    }

    internal static void DialogSize(float width, float height)
    {
        var available = ImGui.GetMainViewport().WorkSize - new Vector2(Px(32));
        ImGui.SetNextWindowSize(new(Math.Min(Px(width), Math.Max(240, available.X)),
            Math.Min(Px(height), Math.Max(200, available.Y))), ImGuiCond.Appearing);
    }

    internal const ImGuiTableFlags DataTable = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable;
    internal static void Tooltip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        ImGui.BeginTooltip(); ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
        ImGui.TextUnformatted(text); ImGui.PopTextWrapPos(); ImGui.EndTooltip();
    }
    internal static bool SearchField(string id, string hint, ref string value, int maximum = 200, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        var p = ImGui.GetCursorScreenPos(); ImGui.SetNextItemWidth(-1);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(Px(32),Px(8)));
        var changed = ImGui.InputTextWithHint(id, hint, ref value, maximum,flags);
        ImGui.PopStyleVar(); DrawIcon(UiIcon.Search,p+new Vector2(Px(16),ImGui.GetItemRectSize().Y*.5f),Muted);
        return changed;
    }
    internal static void EmptyState(string title, string description)
    {
        ImGui.Dummy(new(0,Px(20))); var p=ImGui.GetCursorScreenPos();
        var d=ImGui.GetWindowDrawList(); d.AddRectFilled(p,p+new Vector2(Px(48)),ImGui.GetColorU32(Elevated),Px(12));
        DrawIcon(UiIcon.Items,p+new Vector2(Px(24)),Accent,12); ImGui.Dummy(new(Px(48)));
        Section(title, description); ImGui.Dummy(new(0, Px(12)));
    }
    internal static bool Tabs(string id, IReadOnlyList<string> labels, ref int selected)
    {
        var changed = false;
        selected = Math.Clamp(selected, 0, labels.Count - 1);
        ImGui.PushID(id);
        var required = Px(4) * (labels.Count-1);
        for (var i = 0; i < labels.Count; i++) required += ImGui.CalcTextSize(labels[i]).X + Px(IconFor(labels[i]) == UiIcon.None ? 24 : 48);
        if (required > ImGui.GetContentRegionAvail().X)
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##View", labels[selected]))
            {
                for (var i = 0; i < labels.Count; i++) if (ImGui.Selectable(labels[i], i == selected)) { selected = i; changed = true; }
                ImGui.EndCombo();
            }
        }
        else
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Px(20));
            for (var i = 0; i < labels.Count; i++)
            {
                if (i > 0) ImGui.SameLine(0, Px(4));
                ImGui.PushStyleColor(ImGuiCol.Button, i == selected ? AccentSurface : Vector4.Zero);
                ImGui.PushStyleColor(ImGuiCol.Text, i == selected ? Accent : Muted);
                if (ActionButton(labels[i])) { selected = i; changed = true; }
                ImGui.PopStyleColor(2);
            }
            ImGui.PopStyleVar(2);
        }
        ImGui.PopID(); ImGui.Dummy(new(0, Px(4)));
        return changed;
    }
    internal static bool Toggle(string label, ref bool value)
    {
        var p = ImGui.GetCursorScreenPos();
        var width = Px(36);
        var visible = label.Contains("##", StringComparison.Ordinal) ? label[..label.IndexOf("##", StringComparison.Ordinal)] : label;
        var available = Math.Max(width + Px(24), ImGui.GetContentRegionAvail().X);
        var wrapWidth = Math.Max(Px(24), available - width - Px(10));
        var textSize = ImGui.CalcTextSize(visible, false, wrapWidth);
        var height = Math.Max(ImGui.GetFrameHeight(), textSize.Y + Px(8));
        var hitWidth = Math.Min(available, width + Px(10) + textSize.X);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        var clicked = ImGui.Button("##" + label, new(hitWidth, height));
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (clicked) value = !value;
        var draw = ImGui.GetWindowDrawList(); var y = p.Y + (height - Px(22)) * .5f;
        draw.AddRectFilled(new(p.X, y), new(p.X + width, y + Px(22)), ImGui.GetColorU32(value ? Accent : Border), Px(11));
        draw.AddCircleFilled(new(p.X + Px(value ? 25 : 11), y + Px(11)), Px(7), ImGui.GetColorU32(value ? OnAccent : Text));
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), p+new Vector2(width+Px(10),(height-textSize.Y)*.5f),ImGui.GetColorU32(Text),visible,wrapWidth);
        return clicked;
    }
    internal static bool ConfirmButton(string id, string label, string title, string detail, string confirm = "Confirm")
    {
        ImGui.PushID(id);
        if (DangerButton(label)) ImGui.OpenPopup("Confirm");
        var accepted = false;
        ImGui.SetNextWindowSize(new(Math.Min(Px(460), ImGui.GetMainViewport().WorkSize.X - Px(32)), 0), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("Confirm", ImGuiWindowFlags.AlwaysAutoResize))
        {
            Section(title); ImGui.TextWrapped(detail); ImGui.Spacing();
            if (DangerButton(confirm)) { accepted = true; ImGui.CloseCurrentPopup(); }
            NextAction("Cancel"); if (SecondaryButton("Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.PopID(); return accepted;
    }
    internal static void Pagination(string id, int count, int pageSize, ref int page)
    {
        page = Math.Clamp(page, 0, Math.Max(0, (count - 1) / pageSize));
        if (count <= pageSize) return;
        ImGui.PushID(id); ImGui.BeginDisabled(page == 0);
        if (ImGui.SmallButton("Previous")) page--;
        ImGui.EndDisabled(); ImGui.SameLine();
        ImGui.TextUnformatted($"{page * pageSize + 1:N0}–{Math.Min(count, (page + 1) * pageSize):N0} of {count:N0}");
        ImGui.SameLine(); ImGui.BeginDisabled((page + 1) * pageSize >= count);
        if (ImGui.SmallButton("Next")) page++;
        ImGui.EndDisabled(); ImGui.PopID();
    }
}
