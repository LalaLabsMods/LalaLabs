using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private int quickBarExtentRevision=-1;
    private int quickBarLargestCategory;
    private void DrawQuickEmoteBar(Vector2 dock,Vector2 dockSize,bool preview=false,DockEdge? edge=null)
    {
        if(!quickEmotes.Enabled||(preview?!quickDockPreview:!quickBarOpen||!docked))return;
        var scale=Scale;var entries=QuickEntries();var viewport=ImGui.GetMainViewport();
        var layout=quickEmotes.Layout;var iconSize=(layout.IconSize==0?36:layout.IconSize==1?46:58)*scale;
        if(quickBarExtentRevision!=quickRevision)
        {
            quickBarLargestCategory=quickEmotes.Entries.GroupBy(e=>e.Category).Select(g=>g.Count()).DefaultIfEmpty(0).Max();
            quickBarExtentRevision=quickRevision;
        }
        var padding=6*scale;var frameHeight=iconSize+8*scale;var gap=4*scale;
        var cell=new Vector2(frameHeight,frameHeight+(layout.ShowNames?18*scale:0));
        var dockEdge=edge??dockPlacement.Edge;
        var bounds=QuickEmotePanelBounds.Beside(viewport.WorkPos,viewport.WorkSize,dock,dockSize,dockEdge,5*scale);
        if(bounds.Size.X<cell.X+2*padding||bounds.Size.Y<cell.Y+2*padding+26*scale)return;
        var availableWidth=bounds.Size.X;
        var occupiedColumns=Math.Max(1,Math.Min(layout.Columns,entries.Length));
        var columns=Math.Min(occupiedColumns,Math.Max(1,(int)((availableWidth-2*padding+gap)/(cell.X+gap))));
        var rows=Math.Max(1,(entries.Length+columns-1)/columns);
        var tabHeight=quickEmotes.Categories.Count>1?26*scale:0;
        var messageHeight=preview||quickPlaybackError is null?0:34*scale;
        var naturalHeight=entries.Length==0?32*scale:rows*cell.Y+(rows-1)*gap;
        var gridLimit=Math.Min(430*scale,bounds.Size.Y-tabHeight-2*padding-34*scale);
        var gridHeight=Math.Min(naturalHeight,gridLimit);
        var scrollbar=naturalHeight>gridHeight?ImGui.GetStyle().ScrollbarSize:0;
        var content=entries.Length==0?150*scale:columns*cell.X+(columns-1)*gap+scrollbar;
        var maxColumns=Math.Min(Math.Max(1,Math.Min(layout.Columns,quickBarLargestCategory)),Math.Max(1,(int)((availableWidth-2*padding+gap)/(cell.X+gap))));
        var maxWidth=Math.Min(availableWidth,Math.Max(150*scale,maxColumns*cell.X+(maxColumns-1)*gap+ImGui.GetStyle().ScrollbarSize)+2*padding);
        var tabsWidth=tabHeight>0?Math.Min(maxWidth-2*padding,quickEmotes.Categories.Count*29*scale-3*scale):0;
        var width=Math.Min(availableWidth,Math.Max(content,tabsWidth)+2*padding);
        var gridTop=tabHeight+padding;var size=new Vector2(width,gridTop+gridHeight+padding+messageHeight);
        var maxRows=Math.Max(1,(quickBarLargestCategory+maxColumns-1)/maxColumns);
        var maxHeight=Math.Max(size.Y,gridTop+Math.Min(Math.Max(32*scale,maxRows*cell.Y+(maxRows-1)*gap),gridLimit)+padding+34*scale);
        var anchor=dockEdge switch
        {
            DockEdge.Left=>dock+new Vector2(dockSize.X+5*scale+maxWidth,-tabHeight),
            DockEdge.Top=>dock+new Vector2(dockSize.X,dockSize.Y+5*scale),
            DockEdge.Bottom=>dock+new Vector2(dockSize.X,-maxHeight-5*scale),
            _=>dock+new Vector2(-5*scale,-tabHeight),
        };
        anchor=bounds.Anchor(anchor,maxWidth,maxHeight);
        var desired=new Vector2(anchor.X-width,anchor.Y);
        ImGui.SetNextWindowPos(SnapToPixel(desired),ImGuiCond.Always);ImGui.SetNextWindowSize(size,ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,10*scale);ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,6*scale);ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,scale);
        ImGui.PushStyleColor(ImGuiCol.WindowBg,Tint(.055f,.105f,.15f));ImGui.PushStyleColor(ImGuiCol.Border,Accent with{W=.5f});
        ImGui.PushStyleColor(ImGuiCol.Text,QuickHeading);ImGui.PushStyleColor(ImGuiCol.FrameBg,ThemeColor(.085f,.145f,.16f));
        ImGui.PushStyleColor(ImGuiCol.Button,ThemeColor(.12f,.22f,.21f));ImGui.PushStyleColor(ImGuiCol.ButtonHovered,ThemeColor(.17f,.30f,.28f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg,Vector4.Zero);ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab,Accent with{W=.45f});
        var flags=ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoTitleBar|ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoSavedSettings
            |ImGuiWindowFlags.NoCollapse|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse|ImGuiWindowFlags.NoFocusOnAppearing;
        if(preview&&PromptOpen)flags|=ImGuiWindowFlags.NoInputs;
        var shown=ImGui.Begin(preview?"Quick Emotes preview###LalaLabsQuickPreviewBar":"Quick Emotes###LalaLabsQuickBar",flags);
        try
        {
            if(!shown)return;
            var window=ImGui.GetWindowPos();var panel=window+new Vector2(0,tabHeight);var draw=ImGui.GetWindowDrawList();
            // The content clip excludes the outer edges; draw the shell in the full window clip.
            draw.PushClipRect(window,window+size,false);
            try
            {
                draw.AddRectFilled(panel,window+size,Tint(.055f,.105f,.15f),8*scale);
                var inset=new Vector2(.5f*scale);
                draw.AddRect(panel+inset,window+size-inset,ImGui.GetColorU32(Accent with{W=.5f}),8*scale,ImDrawFlags.None,scale);
                if(tabHeight>0)DrawQuickBarCategories(window+new Vector2(width-padding-tabsWidth,0),tabsWidth,tabHeight+scale);
            }
            finally{draw.PopClipRect();}
            content=width-2*padding;
            ImGui.SetCursorScreenPos(window+new Vector2(padding,gridTop));
            var grid=ImGui.BeginChild("quick-emote-icons",new Vector2(content,gridHeight),false,ImGuiWindowFlags.NoBackground);
            try
            {
                if(grid)
                {
                    if(entries.Length==0){using(fonts?.Small.Push())ImGui.TextWrapped("Add emotes from Animation tools.");}
                    else
                    {
                        var origin=ImGui.GetCursorScreenPos();var available=ImGui.GetContentRegionAvail().X;
                        var tileWidth=Math.Min(cell.X,(available-gap*(columns-1))/columns);
                        origin.X+=Math.Max(0,(available-columns*tileWidth-gap*(columns-1))/2);
                        var first=Math.Max(0,(int)(ImGui.GetScrollY()/(cell.Y+gap))-1);
                        var last=Math.Min(rows,first+(int)Math.Ceiling(gridHeight/(cell.Y+gap))+2);
                        for(var i=first*columns;i<Math.Min(entries.Length,last*columns);i++)
                        {
                            var entry=entries[i];var at=origin+new Vector2(i%columns*(tileWidth+gap),i/columns*(cell.Y+gap));
                            ImGui.SetCursorScreenPos(at);ImGui.BeginDisabled(preview||quickPlaybackTask is not null);
                            var clicked=ImGui.InvisibleButton("##quick-play-"+entry.Id,new Vector2(tileWidth,cell.Y));
                            var hover=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
                            var edit=!preview&&hover&&ImGui.IsMouseClicked(ImGuiMouseButton.Right);
                            var tileDraw=ImGui.GetWindowDrawList();var active=quickActiveEntry==entry.Id;
                            tileDraw.AddRectFilled(at,at+new Vector2(tileWidth,frameHeight),hover||active?Tint(.12f,.22f,.28f):Tint(.075f,.135f,.18f),7*scale);
                            tileDraw.AddRect(at,at+new Vector2(tileWidth,frameHeight),ImGui.GetColorU32(Accent with{W=hover||active?.85f:.35f}),7*scale);
                            var icon=Math.Min(iconSize,tileWidth-8*scale);
                            ImGui.SetCursorScreenPos(at+new Vector2((tileWidth-icon)/2,(frameHeight-icon)/2));DrawIcon(new(entry.Name,entry.Icon,null,""),icon);
                            if(layout.ShowNames)using(fonts?.Small.Push())
                            {
                                var text=FitSingleLine(entry.Name,tileWidth-2*scale);var textWidth=ImGui.CalcTextSize(text).X;
                                tileDraw.AddText(SnapToPixel(at+new Vector2((tileWidth-textWidth)/2,frameHeight+3*scale)),ImGui.GetColorU32(QuickHeading),text);
                            }
                            if(hover)DrawQuickTooltip(entry.Name,entry.ModName+"\n"+ReviewOptionLabel(entry.OptionLabel).Name,
                                preview?"Layout preview":quickPlaybackTask is null?"Click to play · Right-click to edit":"Preparing animation…",at,at+new Vector2(tileWidth,cell.Y));
                            if(edit){Open();OpenQuickEmotes();if(screen==Screen.QuickEmotes)Run(()=>OpenQuickEntry(entry));return;}
                            if(clicked&&!preview)
                            {
                                try{PlayQuickEmote(entry);}
                                catch(Exception ex){quickPlaybackError=ex.Message;log.Debug(ex,"Quick Emote request was unavailable");}
                            }
                        }
                        ImGui.SetCursorScreenPos(origin+new Vector2(0,rows*cell.Y+(rows-1)*gap-1));ImGui.Dummy(Vector2.One);
                    }
                }
            }
            finally{ImGui.EndChild();}
            if(!preview&&quickPlaybackError is {} error)
            {
                ImGui.SetCursorScreenPos(ImGui.GetWindowPos()+new Vector2(padding,gridTop+gridHeight+4*scale));
                using(fonts?.Small.Push())ImGui.TextWrapped("Unable to play. Hover for details.");
                if(ImGui.IsItemHovered())DrawQuickTooltip("Unable to play",error);
            }
        }
        finally{ImGui.End();ImGui.PopStyleColor(8);ImGui.PopStyleVar(6);}
    }
}
