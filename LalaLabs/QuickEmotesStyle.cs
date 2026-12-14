using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static readonly Vector4 QuickHeading=new(.93f,.96f,.98f,1);

    private bool QuickToolbarIcon(string id,FontAwesomeIcon icon,Vector2 size,string hint)
    {
        var at=ImGui.GetCursorScreenPos();var clicked=ImGui.InvisibleButton("##quick-toolbar-"+id,size);var hovered=ImGui.IsItemHovered();
        if(hovered)ImGui.GetWindowDrawList().AddRectFilled(at,at+size,ImGui.GetColorU32(Accent with{W=.12f}),5*Scale);
        DrawGlyph(icon,at+size/2,hovered?QuickHeading:Muted);
        if(hovered){if(docked||quickDockPreview)DrawQuickTooltip(hint,anchorMin:at,anchorMax:at+size);else if(PromptOpen)ImGui.SetTooltip(hint);else ShowTooltip(hint);}
        return clicked;
    }

    private bool QuickCheckbox(string label,ref bool value)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,4*Scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg,value?Accent:ThemeColor(.075f,.13f,.18f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,value?Accent:Accent with{W=.25f});
        ImGui.PushStyleColor(ImGuiCol.CheckMark,Ink);
        try{return ImGui.Checkbox(label,ref value);}
        finally{ImGui.PopStyleColor(3);ImGui.PopStyleVar();}
    }

    private bool QuickEnableSwitch(ref bool enabled)
    {
        var at=ImGui.GetCursorScreenPos();var size=new Vector2(40,22)*Scale;
        var clicked=ImGui.InvisibleButton("##quick-enable",size);var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        if(clicked)enabled=!enabled;
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(at,at+size,ImGui.GetColorU32(enabled?Accent:ThemeColor(.16f,.23f,.29f)),size.Y/2);
        var radius=8*Scale;
        draw.AddCircleFilled(at+new Vector2(enabled?size.X-11*Scale:11*Scale,size.Y/2),radius,ImGui.GetColorU32(QuickHeading));
        if(hovered)ShowTooltip(enabled?"Disable Quick Emotes":"Enable Quick Emotes");
        return clicked;
    }
}
