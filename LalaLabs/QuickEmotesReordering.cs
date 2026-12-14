using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawQuickEntryDropTarget(QuickEmoteEntry[] entries,Vector2 origin,Vector2 list,Vector2 size,float rowStep,float width)
    {
        if(quickDragEntry is not {} id||PromptOpen||!quickEmotes.Enabled)return;
        quickDragActive|=ImGui.IsMouseDragging(ImGuiMouseButton.Left,5*Scale);
        if(!quickDragActive)return;
        windowTooltip=null;
        var mouse=ImGui.GetMousePos();
        if(!ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)||!ImGui.IsMouseHoveringRect(list,list+size))return;
        var slot=Math.Clamp((int)MathF.Floor((mouse.Y-origin.Y)/rowStep+.5f),0,entries.Length);
        var y=origin.Y+slot*rowStep-2*Scale;
        var draw=ImGui.GetWindowDrawList();var colour=ImGui.GetColorU32(Accent);
        draw.AddRectFilled(new Vector2(origin.X,y-3*Scale),new Vector2(origin.X+width,y+3*Scale),ImGui.GetColorU32(Accent with{W=.15f}),3*Scale);
        draw.AddLine(new Vector2(origin.X,y),new Vector2(origin.X+width,y),colour,2*Scale);
        draw.AddCircleFilled(new Vector2(origin.X+2*Scale,y),3*Scale,colour);
        if(ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            if(quickEmotes.MoveEntry(id,slot))EditQuickLibrary();
            quickDragEntry=null;quickDragActive=false;
        }
        else
        {
            var edge=20*Scale;
            var direction=mouse.Y<list.Y+edge?-1:mouse.Y>list.Y+size.Y-edge?1:0;
            if(direction!=0)ImGui.SetScrollY(Math.Clamp(ImGui.GetScrollY()+direction*180*Scale*ImGui.GetIO().DeltaTime,0,ImGui.GetScrollMaxY()));
        }
    }

    private void DrawQuickEntryDragPreview(QuickEmoteEntry[] entries)
    {
        if(!quickDragActive||PromptOpen||!ImGui.IsMouseDown(ImGuiMouseButton.Left)
            ||entries.FirstOrDefault(e=>e.Id==quickDragEntry) is not {} entry)return;
        var scale=Scale;var size=new Vector2(190,45)*scale;
        var viewport=ImGui.GetWindowViewport();var at=ImGui.GetMousePos()+new Vector2(14,16)*scale;
        at=Vector2.Clamp(at,viewport.WorkPos,Vector2.Max(viewport.WorkPos,viewport.WorkPos+viewport.WorkSize-size));
        ImGui.SetNextWindowPos(SnapToPixel(at),ImGuiCond.Always);ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(7)*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,7*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,scale);
        ImGui.PushStyleColor(ImGuiCol.PopupBg,ThemeColor(.075f,.135f,.18f));
        ImGui.PushStyleColor(ImGuiCol.Border,Accent with{W=.8f});
        ImGui.BeginTooltip();
        try
        {
            var start=ImGui.GetCursorScreenPos();DrawIcon(new(entry.Name,entry.Icon,null,""),30*scale);
            ImGui.SetCursorScreenPos(start+new Vector2(38,7)*scale);
            using(fonts?.Subtitle.Push())ImGui.TextColored(QuickHeading,FitSingleLine(entry.Name,size.X-52*scale));
        }
        finally{ImGui.EndTooltip();ImGui.PopStyleColor(2);ImGui.PopStyleVar(3);}
    }
}
