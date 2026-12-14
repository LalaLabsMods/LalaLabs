using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool vfxPanelExpanded, summonPanelExpanded;
    private const string VfxPanelInfo = "Suggested to be used when the VFX is not already sized correctly";
    private const string SummonPanelInfo = "Summons are larger creature / prop spawns.\nYou can adjust their sizing and position.";

    private bool DrawAdjustmentHeader(string id, string title, FontAwesomeIcon icon, string infoText,
        Vector2 start, float width, ref bool expanded, bool locked, out Vector2? menuClicked)
    {
        var scale = Scale;
        var wasExpanded = expanded;
        var headerHeight = (wasExpanded ? 43 : 48) * scale;
        var gutter = 12 * scale;
        var draw = ImGui.GetWindowDrawList();
        var menu = start + new Vector2(width - gutter - 52 * scale, 12 * scale);
        ImGui.SetCursorScreenPos(start);
        if (ImGui.InvisibleButton("##" + id + "-expand", new Vector2(width - (wasExpanded ? 64 : 0) * scale, headerHeight)))
            expanded = !expanded;
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            draw.AddRectFilled(start, start + new Vector2(width, headerHeight),
                ImGui.GetColorU32(Accent with { W = .07f }), 9 * scale);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        // The expanded header reserves separate hit targets for its menu and
        // chevron; the rest of the header remains one generous toggle target.
        if (wasExpanded)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(width - gutter - 24 * scale, 9 * scale));
            if (ImGui.InvisibleButton("##" + id + "-collapse", new Vector2(24, 30) * scale)) expanded = false;
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        DrawGlyph(icon, start + new Vector2(gutter + 10 * scale, 24 * scale), Accent);
        var badgeWidth = DrawVfxExperimentalBadge(start, width - (wasExpanded ? 60 : 32) * scale, gutter, scale);
        var infoHovered = false;
        using (fonts?.Action.Push())
        {
            title = FitSingleLine(title, Math.Max(1, width - 2 * gutter - badgeWidth - (wasExpanded ? 110 : 82) * scale));
            var position = start + new Vector2(gutter + 28 * scale, 24 * scale - ImGui.GetTextLineHeight() / 2);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(position), ImGui.GetColorU32(ImGuiCol.Text), title);
            var info = new Vector2(position.X + ImGui.CalcTextSize(title).X + 11 * scale, start.Y + 24 * scale);
            var hitbox = new Vector2(8 * scale);
            infoHovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(info - hitbox, info + hitbox);
            DrawGlyph(FontAwesomeIcon.InfoCircle, info, infoHovered ? Accent : Muted);
            if (infoHovered) ShowTooltip(infoText);
            else if (hovered && id == "summon") ShowTooltip("Experimental adjustments can affect other races using the same summon.");
        }
        DrawGlyph(wasExpanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown,
            start + new Vector2(width - gutter - 12 * scale, 24 * scale), Accent);
        menuClicked = null;
        if (wasExpanded)
        {
            ImGui.SetCursorScreenPos(menu);
            if (DrawReviewButton("##" + id + "-panel-menu", new Vector2(24,24) * scale)) menuClicked = menu;
            DrawGlyph(FontAwesomeIcon.EllipsisH, menu + new Vector2(12,12) * scale, Accent);
            if (ImGui.IsItemHovered()) ShowTooltip(id == "vfx" ? "VFX options" : "Summon options");
        }
        if (locked)
        {
            DrawGlyph(FontAwesomeIcon.Lock, start + new Vector2(gutter + 18 * scale, 15 * scale), new Vector4(1,.65f,.25f,1));
            if (hovered && !infoHovered) ShowTooltip("Experimental features require Ko-Fi membership");
        }
        return infoHovered;
    }

    private void DrawCollapsedAdjustment(string id, string title, FontAwesomeIcon icon, string info,
        ref bool expanded, bool locked)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        var bottom = start.Y + 48 * scale;
        draw.AddRectFilled(start,new(start.X+width,bottom),Tint(.072f,.138f,.155f),9*scale);
        draw.AddRect(start,new(start.X+width,bottom),ImGui.GetColorU32(Accent with {W=.75f}),9*scale);
        DrawAdjustmentHeader(id,title,icon,info,start,width,ref expanded,locked,out _);
        ImGui.SetCursorScreenPos(new(start.X,bottom));
        ImGui.Dummy(new Vector2(width,8*scale));
    }

}
