using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AsheTrader.Windows;

/// <summary>Small, scalable line icons. No font dependency, texture loading or animation timers.</summary>
internal enum UiIcon { None, Transfer, Search, Store, Fuel, Tools, Clients, Settings, Play, Pause, Stop, Add, Close, Refresh, Copy, Save, Edit, Check, Info, Warning, Person, Items, Pin, Clock, Receipt, Send, Arrow }

internal static partial class TraderStyle
{
    internal static bool AccentChoice(int index,bool selected)
    {
        ImGui.PushID(index); var p=ImGui.GetCursorScreenPos(); var size=new Vector2(Px(38));
        ImGui.PushStyleColor(ImGuiCol.Button,selected?Elevated:Surface);
        var clicked=ImGui.Button("##Accent",size); ImGui.PopStyleColor();
        ImGui.GetWindowDrawList().AddCircleFilled(p+size*.5f,Px(10),ImGui.GetColorU32(Accents[index]));
        if(selected) DrawIcon(UiIcon.Check,p+size*.5f,OnAccent,6);
        Tooltip(AccentNames[index]+(selected?" · selected":"")); ImGui.PopID(); return clicked;
    }
    internal static void DrawIcon(UiIcon icon, Vector2 center, Vector4 tone, float radius = 7)
    {
        var d = ImGui.GetWindowDrawList(); var c = ImGui.GetColorU32(tone); var r = Px(radius); var stroke = Px(1.5f);
        Vector2 P(float x, float y) => center + new Vector2(x, y) * r;
        void L(float x, float y, float a, float b) => d.AddLine(P(x, y), P(a, b), c, stroke);
        void R(float x, float y, float a, float b) => d.AddRect(P(x, y), P(a, b), c, Px(1.5f), ImDrawFlags.None, stroke);
        switch (icon)
        {
            case UiIcon.Search: d.AddCircle(P(-.2f,-.2f), r*.65f,c,20,stroke); L(.3f,.3f,1,1); break;
            case UiIcon.Play: d.AddTriangleFilled(P(-.6f,-.85f), P(.9f,0), P(-.6f,.85f), c); break;
            case UiIcon.Pause: R(-.7f,-.8f,-.25f,.8f); R(.25f,-.8f,.7f,.8f); break;
            case UiIcon.Stop: d.AddRectFilled(P(-.7f,-.7f),P(.7f,.7f),c,Px(2)); break;
            case UiIcon.Add: L(-.8f,0,.8f,0); L(0,-.8f,0,.8f); break;
            case UiIcon.Close: L(-.6f,-.6f,.6f,.6f); L(-.6f,.6f,.6f,-.6f); break;
            case UiIcon.Check: L(-.8f,0,-.2f,.6f); L(-.2f,.6f,.9f,-.7f); break;
            case UiIcon.Transfer: L(-1,-.4f,1,-.4f); L(.45f,-.95f,1,-.4f); L(1,.4f,-1,.4f); L(-.45f,.95f,-1,.4f); break;
            case UiIcon.Send: L(-1,-.8f,1,0); L(1,0,-1,.8f); L(-1,.8f,-.5f,0); L(-.5f,0,-1,-.8f); L(-.5f,0,1,0); break;
            case UiIcon.Arrow: L(-1,0,1,0); L(.35f,-.65f,1,0); L(.35f,.65f,1,0); break;
            case UiIcon.Refresh: d.PathArcTo(center,r*.8f,.5f,5.5f,20); d.PathStroke(c,ImDrawFlags.None,stroke); L(.57f,-.57f,.9f,-.1f); L(.9f,-.1f,.25f,-.1f); break;
            case UiIcon.Copy: R(-.4f,-.4f,.85f,.85f); L(-.85f,.4f,-.85f,-.85f); L(-.85f,-.85f,.4f,-.85f); break;
            case UiIcon.Save: R(-.85f,-.85f,.85f,.85f); R(-.4f,-.85f,.4f,-.2f); R(-.45f,.2f,.45f,.85f); break;
            case UiIcon.Edit: L(-.8f,.8f,-.5f,.1f); L(-.5f,.1f,.5f,-.9f); L(.5f,-.9f,.9f,-.5f); L(.9f,-.5f,-.1f,.5f); L(-.1f,.5f,-.8f,.8f); break;
            case UiIcon.Person: d.AddCircle(P(0,-.45f),r*.4f,c,16,stroke); d.PathArcTo(P(0,.8f),r*.8f,MathF.PI,2*MathF.PI,16); d.PathStroke(c,ImDrawFlags.None,stroke); break;
            case UiIcon.Clients: R(-1,-.8f,1,.45f); L(0,.45f,0,.9f); L(-.6f,.9f,.6f,.9f); break;
            case UiIcon.Fuel: R(-.75f,-.9f,.4f,.9f); R(-.5f,-.6f,.15f,-.1f); L(.4f,-.4f,.9f,0); L(.9f,0,.9f,.65f); L(.4f,.65f,.9f,.65f); break;
            case UiIcon.Store: R(-.8f,-.2f,.8f,.85f); R(-.25f,.2f,.25f,.85f); L(-1,-.2f,-.65f,-.9f); L(-.65f,-.9f,.65f,-.9f); L(.65f,-.9f,1,-.2f); L(-1,-.2f,1,-.2f); break;
            case UiIcon.Items: R(-.85f,-.65f,.85f,.85f); L(-.85f,-.65f,0,-1); L(0,-1,.85f,-.65f); L(0,-.65f,0,.15f); break;
            case UiIcon.Receipt: R(-.65f,-1,.65f,1); L(-.3f,-.5f,.3f,-.5f); L(-.3f,0,.3f,0); L(-.3f,.5f,.15f,.5f); break;
            case UiIcon.Clock: d.AddCircle(center,r*.9f,c,24,stroke); L(0,-.55f,0,0); L(0,0,.45f,.25f); break;
            case UiIcon.Pin: d.AddCircle(P(0,-.3f),r*.6f,c,20,stroke); L(-.5f,.05f,0,1); L(.5f,.05f,0,1); d.AddCircleFilled(P(0,-.3f),r*.15f,c); break;
            case UiIcon.Warning: d.AddTriangle(P(0,-1),P(1,.85f),P(-1,.85f),c,stroke); L(0,-.35f,0,.2f); d.AddCircleFilled(P(0,.55f),Px(1),c); break;
            case UiIcon.Info: d.AddCircle(center,r*.9f,c,24,stroke); L(0,-.1f,0,.5f); d.AddCircleFilled(P(0,-.5f),Px(1),c); break;
            case UiIcon.Tools: L(-.8f,.8f,.55f,-.55f); L(.55f,-.55f,.55f,-1); L(.55f,-1,1,-.55f); L(1,-.55f,.55f,-.55f); break;
            case UiIcon.Settings: d.AddCircle(center,r*.55f,c,20,stroke); for(var i=0;i<8;i++){ var a=i*MathF.PI/4; var v=new Vector2(MathF.Cos(a),MathF.Sin(a)); d.AddLine(center+v*r*.75f,center+v*r,c,stroke); } break;
        }
    }

    // Explicit visible verbs keep icon interpretation consistent without allocating a lookup per frame.
    internal static UiIcon IconFor(string label)
    {
        var s = label.AsSpan(); var hidden = s.IndexOf("##"); if(hidden >= 0) s = s[..hidden];
        if (s.Length > 2 && char.IsDigit(s[0])) s = s[1..].TrimStart();
        bool Starts(string word) => label.StartsWith(word, StringComparison.OrdinalIgnoreCase);
        if (s.Contains("diagnostic",StringComparison.OrdinalIgnoreCase) || Starts("Copy")) return UiIcon.Copy;
        if (Starts("+ ") || Starts("New") || Starts("Add") || Starts("Create")) return UiIcon.Add;
        if (Starts("Remove") || Starts("Delete") || Starts("Cancel") || Starts("Clear") || Starts("Forget") || Starts("Select None")) return UiIcon.Close;
        if (Starts("Stop") || Starts("End ")) return UiIcon.Stop;
        if (Starts("Pause")) return UiIcon.Pause;
        if (s.Contains("options", StringComparison.OrdinalIgnoreCase)) return UiIcon.Settings;
        if (Starts("Start") || Starts("Resume") || Starts("Run ") || Starts("Continue") || Starts("Allow")) return UiIcon.Play;
        if (Starts("Refresh") || Starts("Retry") || Starts("Reconcile") || Starts("Import")) return UiIcon.Refresh;
        if (Starts("Save") || Starts("Apply")) return UiIcon.Save;
        if (Starts("Edit") || Starts("Rename") || Starts("Replace")) return UiIcon.Edit;
        if (Starts("Select All") || Starts("Confirm") || Starts("Review") || Starts("Check")) return UiIcon.Check;
        if (Starts("Search") || Starts("Find") || Starts("Go to") || Starts("Inventory")) return UiIcon.Search;
        if (Starts("Record") || s.Contains("destination",StringComparison.OrdinalIgnoreCase) || s.Contains("Meeting",StringComparison.OrdinalIgnoreCase)) return UiIcon.Pin;
        if (s.Contains("Publish",StringComparison.OrdinalIgnoreCase) || Starts("Send") || Starts("Request")) return UiIcon.Send;
        if (s.Contains("Items",StringComparison.OrdinalIgnoreCase) || Starts("My stock")) return UiIcon.Items;
        if (s.Contains("Provider",StringComparison.OrdinalIgnoreCase) || s.Contains("Recipient",StringComparison.OrdinalIgnoreCase) || s.Contains("Character",StringComparison.OrdinalIgnoreCase) || s.Contains("Buyer",StringComparison.OrdinalIgnoreCase) || Starts("People")) return UiIcon.Person;
        if (Starts("Shop") || Starts("Store")) return UiIcon.Store;
        if (Starts("Fuel")) return UiIcon.Fuel;
        if (Starts("Schedule") || Starts("Activity") || Starts("History") || Starts("Past")) return UiIcon.Clock;
        if (s.Contains("Invoice",StringComparison.OrdinalIgnoreCase) || Starts("Receipt")) return UiIcon.Receipt;
        if (Starts("Job") || Starts("Transfer")) return UiIcon.Transfer;
        if (Starts("Connect") || Starts("Pair") || Starts("PC") || Starts("Host")) return UiIcon.Clients;
        if (Starts("Setting") || s.Contains("options",StringComparison.OrdinalIgnoreCase)) return UiIcon.Settings;
        return UiIcon.None;
    }

    internal static bool ActionButton(string label, Vector2 size = default) => VisualButton(label, size, IconFor(label));
    internal static bool SmallAction(string label) => VisualButton(label, default, IconFor(label), true);
    private static bool VisualButton(string label, Vector2 size, UiIcon icon, bool compact = false)
    {
        var end = label.IndexOf("##", StringComparison.Ordinal);
        var visible = end < 0 ? label : label[..end];
        var labelSize = ImGui.CalcTextSize(visible);
        var iconSpace = icon == UiIcon.None ? 0 : Px(24);
        var padding = Px(compact ? 14 : 24);
        var natural = labelSize.X + iconSpace + padding;
        var available = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var width = size.X < 0 ? Math.Max(1, available + size.X) : Math.Min(available, Math.Max(size.X, natural));
        var textWidth = Math.Max(1, width - iconSpace - padding);
        var wrapped = labelSize.X > textWidth + 1;
        if (wrapped) labelSize = ImGui.CalcTextSize(visible, false, textWidth);
        var height = Math.Max(size.Y > 0 ? size.Y : compact ? ImGui.GetTextLineHeight() + Px(6) : Math.Max(ImGui.GetFrameHeight(), Px(ControlHeight)), labelSize.Y + Px(compact ? 6 : 12));
        var p = ImGui.GetCursorScreenPos();
        // Native Button owns keyboard navigation, disabled handling and hit testing.
        ImGui.PushID(label);
        var result = ImGui.Button("##Action", new(width, height));
        ImGui.PopID();
        var tone = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var draw = ImGui.GetWindowDrawList(); draw.PushClipRect(p, p + new Vector2(width, height), true);
        var left = Math.Max(padding * .5f, (width - labelSize.X - iconSpace) * .5f);
        if (icon != UiIcon.None) DrawIcon(icon, p + new Vector2(left + Px(7), height * .5f), tone, compact ? 6 : 7);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), p + new Vector2(left + iconSpace, (height - labelSize.Y) * .5f), ImGui.GetColorU32(tone), visible, wrapped ? textWidth : 0);
        draw.PopClipRect(); return result;
    }

    internal static void Help(string id, string title, string body)
    {
        ImGui.PushID(id);
        var p = ImGui.GetCursorScreenPos(); var size = new Vector2(ImGui.GetFrameHeight());
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,0); ImGui.PushStyleColor(ImGuiCol.Button,Vector4.Zero);
        if(ImGui.Button("##Help",size)) ImGui.OpenPopup("Details");
        ImGui.PopStyleColor(); ImGui.PopStyleVar(); DrawIcon(UiIcon.Info,p+size*.5f,Muted);
        Tooltip("About "+title);
        if(ImGui.BeginPopup("Details"))
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+Math.Min(Px(380),ImGui.GetMainViewport().WorkSize.X-Px(64)));
            ImGui.TextColored(Text,title); ImGui.Spacing(); ImGui.TextWrapped(body);
            ImGui.PopTextWrapPos(); ImGui.EndPopup();
        }
        ImGui.PopID();
    }
    internal static void Guide(string title,string body)
    {
        ImGui.BeginGroup();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(Px(80), width - Px(40)));
        ImGui.AlignTextToFramePadding(); ImGui.TextColored(Text,title);
        ImGui.PopTextWrapPos(); NextAction(32); Help(title,title,body);
        ImGui.EndGroup();
    }
    internal static void HelpText(string title,string body) => Guide(title,body);

    internal static void Metric(UiIcon icon,string value,string label)
    {
        var p=ImGui.GetCursorScreenPos();
        var d=ImGui.GetWindowDrawList(); var box=new Vector2(Px(36));
        d.AddRectFilled(p,p+box,ImGui.GetColorU32(new Vector4(Accent.X,Accent.Y,Accent.Z,.10f)),Px(8));
        DrawIcon(icon,p+box*.5f,Accent,8);
        ImGui.Dummy(box); ImGui.SameLine(); ImGui.BeginGroup();
        using (PushHeadingFont?.Invoke())
        { ImGui.PushStyleColor(ImGuiCol.Text,Text); ImGui.TextWrapped(value); ImGui.PopStyleColor(); }
        ImGui.PushStyleColor(ImGuiCol.Text,Muted); ImGui.TextWrapped(label); ImGui.PopStyleColor(); ImGui.EndGroup();
    }
    internal static void Metrics(string id,UiIcon first,string value1,string label1,UiIcon second,string value2,string label2,UiIcon third,string value3,string label3)
    {
        var columns=ImGui.GetContentRegionAvail().X>=Px(540)?3:1;
        if(!ImGui.BeginTable(id,columns,ImGuiTableFlags.SizingStretchSame))return;
        ImGui.TableNextColumn(); Metric(first,value1,label1);
        ImGui.TableNextColumn(); Metric(second,value2,label2);
        ImGui.TableNextColumn(); Metric(third,value3,label3);
        ImGui.EndTable(); ImGui.Spacing();
    }
    internal static bool Choice(string id,string label,UiIcon icon,bool selected)
    {
        ImGui.PushID(id);
        ImGui.PushStyleColor(ImGuiCol.Button, selected?Vector4.Lerp(Surface,Accent,.18f):Surface);
        ImGui.PushStyleColor(ImGuiCol.Border,selected?Accent:Border);
        ImGui.PushStyleColor(ImGuiCol.Text,selected?Accent:Text);
        var result=VisualButton(label,default,icon);
        ImGui.PopStyleColor(3); ImGui.PopID(); return result;
    }
    internal static void StatusLine(string text,Vector4 color,UiIcon icon)
    {
        var p=ImGui.GetCursorScreenPos(); DrawIcon(icon,p+new Vector2(Px(9),ImGui.GetTextLineHeight()*.5f),color);
        ImGui.Dummy(new(Px(20),ImGui.GetTextLineHeight())); ImGui.SameLine();
        ImGui.BeginGroup(); ImGui.PushStyleColor(ImGuiCol.Text,color); ImGui.TextWrapped(text); ImGui.PopStyleColor(); ImGui.EndGroup();
    }
    internal static void Loading(string label)
    {
        var p=ImGui.GetCursorScreenPos(); var angle=(float)(ImGui.GetTime()%3)*MathF.PI*2/3;
        var d=ImGui.GetWindowDrawList();
        d.PathArcTo(p+new Vector2(Px(9),ImGui.GetTextLineHeight()*.5f),Px(6),angle,angle+MathF.PI*1.5f,20);
        d.PathStroke(ImGui.GetColorU32(Information),ImDrawFlags.None,Px(1.5f));
        ImGui.Dummy(new(Px(20),ImGui.GetTextLineHeight())); ImGui.SameLine(); ImGui.TextUnformatted(label);
    }
    internal static void Participant(string character,string client,string stage,UiIcon icon,bool ready)
    {
        Metric(UiIcon.Person,character,client);
        StatusLine(stage,ready?Success:Information,icon);
    }
    internal static void Steps(string id,IReadOnlyList<string> labels,ref int selected)
    {
        ImGui.PushID(id); var width=ImGui.GetContentRegionAvail().X; var horizontal=width>=Px(600);
        for(var i=0;i<labels.Count;i++)
        {
            if(i>0 && horizontal) ImGui.SameLine(0,Px(8));
            var p=ImGui.GetCursorScreenPos(); var w=horizontal?(width-Px(8)*(labels.Count-1))/labels.Count:width;
            var height=Math.Max(Px(44),ImGui.GetFrameHeight());
            ImGui.PushStyleColor(ImGuiCol.Button,i==selected?Vector4.Lerp(Surface,Accent,.15f):Surface);
            ImGui.PushStyleColor(ImGuiCol.Border,i==selected?Accent:Border);
            if(ImGui.Button("##Step"+i,new(w,height)))selected=i;
            ImGui.PopStyleColor(2);
            var label=labels[i]; if(label.Length>2 && char.IsDigit(label[0]))label=label[1..].TrimStart(' ','.');
            var tone=i==selected?Accent:Muted; var d=ImGui.GetWindowDrawList();
            d.PushClipRect(p,p+new Vector2(w,height),true);
            d.AddCircleFilled(p+new Vector2(Px(22),height*.5f),Px(12),ImGui.GetColorU32(i==selected?Accent:Elevated));
            var number=(i+1).ToString(); var ns=ImGui.CalcTextSize(number);
            d.AddText(p+new Vector2(Px(22),height*.5f)-ns*.5f,ImGui.GetColorU32(i==selected?OnAccent:Muted),number);
            d.AddText(p+new Vector2(Px(44),(height-ImGui.GetTextLineHeight())*.5f),ImGui.GetColorU32(tone),label);
            d.PopClipRect(); Tooltip(label);
        }
        ImGui.PopID(); ImGui.Spacing();
    }
}
