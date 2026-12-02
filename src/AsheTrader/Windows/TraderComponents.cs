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
        for (var i = 0; i < labels.Count; i++) required += ImGui.CalcTextSize(labels[i]).X + Px(IconFor(labels[i]) == UiIcon.None ? 24 : 44);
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
            for (var i = 0; i < labels.Count; i++)
            {
                if (i > 0) ImGui.SameLine(0, Px(4));
                ImGui.PushStyleColor(ImGuiCol.Button, i == selected ? Elevated : Background);
                ImGui.PushStyleColor(ImGuiCol.Text, i == selected ? Text : Muted);
                if (ActionButton(labels[i])) { selected = i; changed = true; }
                ImGui.PopStyleColor(2);
                if (i == selected)
                {
                    var min = ImGui.GetItemRectMin(); var max = ImGui.GetItemRectMax();
                    ImGui.GetWindowDrawList().AddLine(new(min.X + Px(8), max.Y), new(max.X - Px(8), max.Y), ImGui.GetColorU32(Accent), Px(2));
                }
            }
            ImGui.PopStyleVar();
        }
        ImGui.PopID(); ImGui.Separator();
        return changed;
    }
    internal static bool Toggle(string label, ref bool value)
    {
        var p = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight(); var width = Px(32);
        var visible = label.Contains("##", StringComparison.Ordinal) ? label[..label.IndexOf("##", StringComparison.Ordinal)] : label;
        var hitWidth = width + Px(8) + ImGui.CalcTextSize(visible).X;
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        var clicked = ImGui.Button("##" + label, new(hitWidth, height));
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        if (clicked) value = !value;
        var draw = ImGui.GetWindowDrawList(); var y = p.Y + (height - Px(18)) * .5f;
        draw.AddRectFilled(new(p.X, y), new(p.X + width, y + Px(18)), ImGui.GetColorU32(value ? Accent : Border), Px(9));
        draw.AddCircleFilled(new(p.X + Px(value ? 23 : 9), y + Px(9)), Px(6), ImGui.GetColorU32(value ? OnAccent : Text));
        draw.AddText(p+new Vector2(width+Px(8),(height-ImGui.GetTextLineHeight())*.5f),ImGui.GetColorU32(Text),visible);
        return clicked;
    }
    internal static bool ConfirmButton(string id, string label, string title, string detail, string confirm = "Confirm")
    {
        ImGui.PushID(id);
        if (DangerButton(label)) ImGui.OpenPopup("Confirm");
        var accepted = false;
        ImGui.SetNextWindowSize(new(Px(420), 0), ImGuiCond.Appearing);
        if (ImGui.BeginPopupModal("Confirm", ImGuiWindowFlags.AlwaysAutoResize))
        {
            Section(title); ImGui.TextWrapped(detail); ImGui.Spacing();
            if (DangerButton(confirm)) { accepted = true; ImGui.CloseCurrentPopup(); }
            ImGui.SameLine(); if (SecondaryButton("Cancel")) ImGui.CloseCurrentPopup();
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
