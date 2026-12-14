using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool homeToolsMenuOpen;
    private Vector2 homeToolsMenuAnchor;

    private void DrawHomeToolsMenu(Vector2 window,Vector2 size,bool justOpened)
    {
        var rows=3;
        var scale=Scale;var dimensions=new Vector2(Math.Min(192*scale,size.X-24*scale),(11+rows*33)*scale);
        var position=SnapToPixel(Vector2.Clamp(homeToolsMenuAnchor,window+new Vector2(12,60)*scale,
            Vector2.Max(window+new Vector2(12,60)*scale,window+size-dimensions-new Vector2(12*scale))));
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)||!justOpened&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            &&!ImGui.IsMouseHoveringRect(position,position+dimensions))
        {homeToolsMenuOpen=false;return;}
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(position,position+dimensions,Tint(.065f,.115f,.15f),8*scale);
        draw.AddRect(position,position+dimensions,ImGui.GetColorU32(Accent with{W=.5f}),8*scale);
        var studio=Row("Expression Studio",FontAwesomeIcon.Smile,0);
        var next=1;
        var create=Row("Create a mod",FontAwesomeIcon.Plus,next++);
        var quick=Row("Quick Emotes",FontAwesomeIcon.ThLarge,next);
        if(studio||create||quick)
        {
            homeToolsMenuOpen=false;
            if(studio)Run(OpenExpressionStudio);
            else if(create)Run(OpenCreateMod);
            else Run(OpenQuickEmotes);
        }
        bool Row(string label,FontAwesomeIcon icon,int index)
        {
            var at=position+new Vector2(5,5+index*33)*scale;var rowSize=new Vector2(dimensions.X-10*scale,33*scale);
            ImGui.SetCursorScreenPos(at);
            var clicked=ImGui.InvisibleButton("##home-tool-"+index,rowSize);var hovered=ImGui.IsItemHovered();
            if(hovered)draw.AddRectFilled(at,at+rowSize,ImGui.GetColorU32(Accent with{W=.12f}),5*scale);
            DrawGlyph(icon,at+new Vector2(16*scale,rowSize.Y/2),Accent);
            using(fonts?.Body.Push())
            {
                var text=ImGui.CalcTextSize(label);
                draw.AddText(SnapToPixel(at+new Vector2(36*scale,(rowSize.Y-text.Y)/2)),ImGui.GetColorU32(QuickHeading),label);
            }
            if(hovered)ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            return clicked;
        }
    }
}
