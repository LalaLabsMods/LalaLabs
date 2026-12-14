using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private int quickCategoryTabOffset;
    private string? quickCategoryTabsSelected;
    private int quickCategoryTabsCapacity=-1;
    private int quickCategoryTabsRevision=-1;

    private void DrawQuickBarCategories(Vector2 position,float width,float height)
    {
        var scale=Scale;var count=quickEmotes.Categories.Count;
        var tabWidth=26*scale;var gap=3*scale;var arrowWidth=14*scale;
        var overflow=count*(tabWidth+gap)-gap>width;
        var room=width-(overflow?2*arrowWidth:0);
        var shown=Math.Max(1,(int)((room+gap)/(tabWidth+gap)));
        var selected=quickEmotes.Categories.FindIndex(c=>c.Id==quickEmotes.SelectedCategory);
        if(quickCategoryTabsSelected!=quickEmotes.SelectedCategory||quickCategoryTabsCapacity!=shown||quickCategoryTabsRevision!=quickRevision)
        {
            if(selected<quickCategoryTabOffset)quickCategoryTabOffset=selected;
            if(selected>=quickCategoryTabOffset+shown)quickCategoryTabOffset=selected-shown+1;
            quickCategoryTabsSelected=quickEmotes.SelectedCategory;
            quickCategoryTabsCapacity=shown;quickCategoryTabsRevision=quickRevision;
        }
        quickCategoryTabOffset=Math.Clamp(quickCategoryTabOffset,0,Math.Max(0,count-shown));
        var draw=ImGui.GetWindowDrawList();
        if(overflow)
        {
            ImGui.SetCursorScreenPos(position);
            if(QuickToolbarIcon("category-previous",FontAwesomeIcon.ChevronLeft,new(arrowWidth,height),"Previous categories"))
                quickCategoryTabOffset=Math.Max(0,quickCategoryTabOffset-1);
            ImGui.SetCursorScreenPos(position+new Vector2(width-arrowWidth,0));
            if(QuickToolbarIcon("category-next",FontAwesomeIcon.ChevronRight,new(arrowWidth,height),"More categories"))
                quickCategoryTabOffset=Math.Min(Math.Max(0,count-shown),quickCategoryTabOffset+1);
        }
        for(var i=quickCategoryTabOffset;i<Math.Min(count,quickCategoryTabOffset+shown);i++)
        {
            var category=quickEmotes.Categories[i];var active=category.Id==quickEmotes.SelectedCategory;
            var at=SnapToPixel(position+new Vector2((overflow?arrowWidth:0)+(i-quickCategoryTabOffset)*(tabWidth+gap),0));
            ImGui.SetCursorScreenPos(at);
            var clicked=ImGui.InvisibleButton("##quick-category-number-"+category.Id,new Vector2(tabWidth,height));
            var hovered=ImGui.IsItemHovered();
            var fill=active?ImGui.GetColorU32(Accent):hovered?Tint(.12f,.22f,.28f):Tint(.055f,.105f,.15f);
            draw.AddRectFilled(at,at+new Vector2(tabWidth,height),fill,5*scale,ImDrawFlags.RoundCornersTop);
            draw.AddRect(at,at+new Vector2(tabWidth,height),ImGui.GetColorU32(Accent with{W=active?.9f:.5f}),5*scale,ImDrawFlags.RoundCornersTop);
            // Join the tab to the panel without a gap or a second horizontal border.
            draw.AddRectFilled(at+new Vector2(scale,height-2*scale),at+new Vector2(tabWidth-scale,height+scale),fill);
            using(fonts?.Subtitle.Push())
            {
                var label=(i+1).ToString();var text=ImGui.CalcTextSize(label);
                draw.AddText(SnapToPixel(at+(new Vector2(tabWidth,height)-text)/2),ImGui.GetColorU32(active?Ink:QuickHeading),label);
            }
            if(hovered)DrawQuickTooltip(category.Name,anchorMin:at,anchorMax:at+new Vector2(tabWidth,height));
            if(clicked){quickEmotes.SelectedCategory=category.Id;EditQuickLibrary();}
        }
    }
}
