using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawQuickEmoteSettingsPage()
    {
        var scale=Scale;PadPlan(12);
        var width=ImGui.GetContentRegionAvail().X;var top=ImGui.GetCursorScreenPos();
        var bottom=top.Y+ImGui.GetContentRegionAvail().Y-12*scale;
        if(QuickIcon("settings-back",FontAwesomeIcon.ChevronLeft,new(23*scale,26*scale),"Back to Quick Emotes"))
        {screen=Screen.QuickEmotes;return;}
        ImGui.SetCursorScreenPos(top+new Vector2(30,1)*scale);
        using(fonts?.Heading.Push())ImGui.TextUnformatted("Panel settings");
        ImGui.BeginDisabled(!quickEmotes.Enabled);
        var layout=quickEmotes.Layout;var draw=ImGui.GetWindowDrawList();
        var card=top+new Vector2(0,39*scale);var cardHeight=100*scale;
        draw.AddRectFilled(card,card+new Vector2(width,cardHeight),Tint(.085f,.145f,.19f),9*scale);
        draw.AddRect(card,card+new Vector2(width,cardHeight),ImGui.GetColorU32(Accent with{W=.43f}),9*scale);
        ImGui.SetCursorScreenPos(card+new Vector2(12,9)*scale);
        using(fonts?.Action.Push())ImGui.TextColored(QuickHeading,"Layout");
        DrawQuickDockPreviewButton(card,width);
        var row=card+new Vector2(12,36)*scale;
        using(fonts?.Small.Push())
        {
            ImGui.SetCursorScreenPos(row+new Vector2(0,5*scale));ImGui.TextColored(QuickHeading,"Columns");
            ImGui.SetCursorScreenPos(row+new Vector2(52*scale,0));
            if(QuickIcon("less-columns",FontAwesomeIcon.Minus,new(22*scale),"Fewer columns",layout.Columns>1)){layout.Columns--;EditQuickLibrary();}
            var count=layout.Columns.ToString();var text=ImGui.CalcTextSize(count);
            draw.AddText(SnapToPixel(row+new Vector2(85*scale-text.X/2,(22*scale-text.Y)/2)),ImGui.GetColorU32(QuickHeading),count);
            ImGui.SetCursorScreenPos(row+new Vector2(97*scale,0));
            if(QuickIcon("more-columns",FontAwesomeIcon.Plus,new(22*scale),"More columns",layout.Columns<12)){layout.Columns++;EditQuickLibrary();}
            var sizeX=Math.Max(133*scale,width-145*scale);
            ImGui.SetCursorScreenPos(card+new Vector2(sizeX,41*scale));ImGui.TextColored(QuickHeading,"Size");
            ImGui.SetCursorScreenPos(card+new Vector2(sizeX+30*scale,36*scale));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(6,5)*scale);
            ImGui.SetNextItemWidth(width-sizeX-42*scale);
            var labels=new[]{"Small","Medium","Large"};
            if(ImGui.BeginCombo("##quick-icon-size",labels[layout.IconSize]))
            {
                for(var i=0;i<labels.Length;i++)if(ImGui.Selectable(labels[i],layout.IconSize==i)){layout.IconSize=i;EditQuickLibrary();}
                ImGui.EndCombo();
            }
            ImGui.PopStyleVar();
        }
        ImGui.SetCursorScreenPos(card+new Vector2(12,71)*scale);
        var showNames=layout.ShowNames;
        if(QuickCheckbox("Show names",ref showNames)){layout.ShowNames=showNames;EditQuickLibrary();}

        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(new Vector2(top.X,bottom-32*scale));
        if(Primary("Done##quick-panel-settings",new Vector2(width,32*scale),out _))
        {screen=Screen.QuickEmotes;}
    }
}
