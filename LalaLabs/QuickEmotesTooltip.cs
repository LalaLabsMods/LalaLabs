using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawQuickTooltip(string title,string? details=null,string? hint=null,Vector2? anchorMin=null,Vector2? anchorMax=null)
    {
        var min=anchorMin??ImGui.GetItemRectMin();var max=anchorMax??ImGui.GetItemRectMax();
        var scale=Scale;var viewport=ImGui.GetWindowViewport();var padding=new Vector2(12,10)*scale;
        var wrap=Math.Max(40*scale,Math.Min(260*scale,viewport.WorkSize.X-2*padding.X-16*scale));
        float Measure(string text,bool heading)
        {
            using((heading?fonts?.Subtitle:fonts?.Small)?.Push())return ImGui.CalcTextSize(text).X;
        }
        var textWidth=Math.Min(wrap,Math.Max(Measure(title,true),Math.Max(details is null?0:Measure(details,false),hint is null?0:Measure(hint,false))));
        float Height(string text,bool heading)
        {
            using((heading?fonts?.Subtitle:fonts?.Small)?.Push())return ImGui.CalcTextSize(text,false,textWidth).Y;
        }
        var height=Height(title,true)+(details is null?0:5*scale+Height(details,false))+(hint is null?0:8*scale+Height(hint,false));
        var size=SnapToPixel(new Vector2(textWidth,height)+2*padding);
        var position=new Vector2(max.X+8*scale,(min.Y+max.Y-size.Y)/2);
        var boundsMin=viewport.WorkPos+new Vector2(6*scale);var boundsMax=viewport.WorkPos+viewport.WorkSize-new Vector2(6*scale);
        if(position.X+size.X>boundsMax.X)position.X=min.X-size.X-8*scale;
        position=Vector2.Clamp(position,boundsMin,Vector2.Max(boundsMin,boundsMax-size));
        ImGui.SetNextWindowPos(SnapToPixel(position),ImGuiCond.Always);
        ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,padding);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,8*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(0,5)*scale);
        ImGui.PushStyleColor(ImGuiCol.PopupBg,ThemeColor(.065f,.115f,.16f));
        ImGui.PushStyleColor(ImGuiCol.Border,Accent with{W=.5f});
        ImGui.BeginTooltip();
        try
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+textWidth);
            try
            {
                using(fonts?.Subtitle.Push()){ImGui.PushStyleColor(ImGuiCol.Text,QuickHeading);ImGui.TextUnformatted(title);ImGui.PopStyleColor();}
                if(details is not null)using(fonts?.Small.Push()){ImGui.PushStyleColor(ImGuiCol.Text,Muted);ImGui.TextUnformatted(details);ImGui.PopStyleColor();}
                if(hint is not null)
                {
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY()+3*scale);
                    using(fonts?.Small.Push()){ImGui.PushStyleColor(ImGuiCol.Text,Accent);ImGui.TextUnformatted(hint);ImGui.PopStyleColor();}
                }
            }
            finally{ImGui.PopTextWrapPos();}
        }
        finally{ImGui.EndTooltip();ImGui.PopStyleColor(2);ImGui.PopStyleVar(4);}
    }
}
