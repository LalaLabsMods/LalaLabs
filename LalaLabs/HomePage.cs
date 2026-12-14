using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private float HomeSpeechOffset(float centerY, float halfHeight, float scale)
    {
        if (screen != Screen.Welcome || settingsOpen || helpOpen || changelogOpen || botEditorOpen) return 0;
        // A taller/two-line bubble must also clear the header at the minimum window height.
        var minimumCenter = ImGui.GetWindowPos().Y + 6 * Scale + halfHeight;
        return Math.Max(6 * scale, minimumCenter - centerY);
    }

    private void DrawInterfaceBackdrop(bool fullPage = false)
    {
        var position = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var draw = ImGui.GetWindowDrawList();
        uint Colour(float r, float g, float b) => ImGui.GetColorU32(new Vector4(r, g, b, 1));
        draw.PushClipRect(position, position + size, false);
        try
        {
            draw.AddRectFilled(position + Vector2.One, position + size - Vector2.One, Colour(.045f, .085f, .135f), 14 * Scale);
            if (fullPage) return;
            var top = position + new Vector2(1, 55 * Scale);
            var bottom = position + new Vector2(size.X - 1, size.Y - 40 * Scale);
            draw.AddRectFilledMultiColor(top, bottom, Colour(.055f, .12f, .18f), Colour(.055f, .12f, .18f),
                Colour(.035f, .075f, .115f), Colour(.035f, .075f, .115f));
        }
        finally { draw.PopClipRect(); }
    }

    private void DrawInterfaceFrame(bool showHeaderRule = true)
    {
        var position = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var draw = ImGui.GetWindowDrawList();
        var background = new Vector4(.045f, .085f, .135f, 1);
        draw.PushClipRect(position, position + size, false);
        try
        {
            // Paint after the header so its fill cannot cover the upper border.
            // Match the native border's half-pixel placement to avoid a second rim.
            draw.AddRect(position + new Vector2(.5f), position + size - new Vector2(.5f),
                ImGui.GetColorU32(Vector4.Lerp(background, Accent, .42f)), 14 * Scale);
            if (showHeaderRule)
            {
                var divider = position + new Vector2(1, 55 * Scale);
                draw.AddLine(divider, new Vector2(position.X + size.X - 1, divider.Y),
                    ImGui.GetColorU32(Vector4.Lerp(background, Accent, .18f)));
            }
        }
        finally { draw.PopClipRect(); }
    }

    private void DrawHome()
    {
        var scale = Scale;
        var status = PenumbraStatus;
        var ready = status == Readiness.Ready;
        var start = ImGui.GetCursorPos();
        var tools = start + new Vector2(0, 14 * scale);
        start.Y += Math.Max(0, ImGui.GetContentRegionAvail().Y - 415 * scale) / 2;

        ImGui.SetCursorPosY(start.Y + 20 * scale);
        DrawMascot(MascotExpression.Welcome, 1.05f);
        DrawHomeCustomisation(tools);
        DrawUsersOnline(tools.Y - 10 * scale
            + (drawingChristmasHome ? ChristmasHomepageArt.OnlineCountOffset * scale : 0));

        ImGui.SetCursorPosY(start.Y + 191 * scale);
        using (fonts?.Wordmark.Push()) Center("LalaLabs", new Vector4(.95f, .98f, 1, 1));
        ImGui.SetCursorPosY(start.Y + 247 * scale);
        using (fonts?.Subtitle.Push()) Center("Lala Emote Studio", Accent);
        ImGui.SetCursorPosY(start.Y + 279 * scale);
        Center(status switch
        {
            Readiness.Unavailable => "Enable Penumbra in Dalamud",
            Readiness.FolderInaccessible => "Check the mods folder in Penumbra settings.",
            Readiness.VersionFailed => "Penumbra version check failed.",
            _ => "Give your favourite Penumbra emotes",
        }, status is Readiness.Unavailable or Readiness.FolderInaccessible or Readiness.VersionFailed ? Amber : Muted);
        ImGui.SetCursorPosY(start.Y + 299 * scale);
        if (status == Readiness.Unavailable) Center("to browse your mods.", Muted);
        else if (status == Readiness.VersionFailed) Center("Check the footer for details.", Muted);
        else if (status != Readiness.FolderInaccessible) Center("a little Lalafell magic.", Muted);

        var community = communityConversions.Latest;
        var personal = conversionHistory.Count;
        var stacked = personal > 0 && community is not null;
        ImGui.SetCursorPosY(start.Y + (stacked ? 329 : 341) * scale);
        var available = ImGui.GetContentRegionAvail().X;
        var width = Math.Min(Math.Max(1, available - 36 * scale), 420 * scale);
        ImGui.SetCursorPosX(start.X + (available - width) / 2);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 10 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Lerp(Accent, Vector4.One, .50f));
        bool clicked; float textWidth;
        ImGui.BeginDisabled(!ready);
        try { clicked = Primary("Choose a mod##welcome", new Vector2(width, 44 * scale), out textWidth, semibold: true); }
        finally
        {
            ImGui.EndDisabled();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }
        var minimum = ImGui.GetItemRectMin(); var maximum = ImGui.GetItemRectMax();
        if (drawingChristmasHome) ChristmasHomepageArt.DrawButtonSnow(minimum, maximum, scale);
        var center = (minimum + maximum) / 2;
        var offset = new Vector2(textWidth / 2 + 17 * scale, 0);
        DrawGlyph(FontAwesomeIcon.FolderOpen, center - offset, ready ? Ink : Muted);
        DrawGlyph(FontAwesomeIcon.ArrowRight, center + offset, ready ? Ink : Muted);

        var count = center + new Vector2(0, 37 * scale);
        DrawWelcomeConversionCount(count, personal);
        if (community is not null) DrawCommunityConversionCount(count + new Vector2(0, stacked ? 17 * scale : 0), community);
        if (clicked && PenumbraStatus == Readiness.Ready) Run(Browse);
    }

    private void DrawHomeCustomisation(Vector2 position)
    {
        ImGui.SetCursorPos(position);
        var top = ImGui.GetCursorScreenPos();
        var size = new Vector2(32 * Scale);
        var locked = !supporterMembership.Latest.Active;
        ImGui.BeginDisabled(locked);
        var clicked = ImGui.InvisibleButton("##open-bot-editor", size);
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(top, top + size, ImGui.GetColorU32(Accent with { W = locked ? .035f : hovered ? .20f : .10f }), 8 * Scale);
        draw.AddRect(top, top + size, ImGui.GetColorU32(Accent with { W = locked ? .20f : .65f }), 8 * Scale);
        DrawGlyph(FontAwesomeIcon.PaintBrush, top + size / 2, locked ? Muted with { W = .30f } : Accent);
        if (locked) DrawGlyph(FontAwesomeIcon.Lock, top + new Vector2(25, 7) * Scale, Amber);
        if (hovered) ShowTooltip(locked ? "Bot customisation requires Ko-Fi membership" : "Customise your bot");
        if (clicked) OpenBotEditor();
        ImGui.SetCursorPos(position+new Vector2(0,40*Scale));
        var toolsTop=ImGui.GetCursorScreenPos();
        var toolsClick=ImGui.InvisibleButton("##home-tools-menu",size);
        var toolsHover=ImGui.IsItemHovered();
        draw.AddRectFilled(toolsTop,toolsTop+size,ImGui.GetColorU32(Accent with{W=toolsHover||homeToolsMenuOpen?.20f:.10f}),8*Scale);
        draw.AddRect(toolsTop,toolsTop+size,ImGui.GetColorU32(Accent with{W=.65f}),8*Scale);
        DrawGlyph(FontAwesomeIcon.EllipsisH,toolsTop+size/2,Accent);
        if(toolsHover&&!homeToolsMenuOpen)ShowTooltip("More tools");
        if(toolsClick)homeToolsMenuOpen=!homeToolsMenuOpen;
        homeToolsMenuAnchor=toolsTop+new Vector2(size.X+6*Scale,0);
    }
    private void DrawMascotHero(Vector2 origin, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        // Bounded static draw-list effects, without textures, tasks or new timers.
        // Let the glow reach the page's existing clip boundary. Only the grid
        // needs the tighter hero rectangle; clipping the glow there made a seam.
        for (var layer = 10; layer >= 1; layer--)
            draw.AddCircleFilled(origin + new Vector2(0, 74) * scale, (30 + layer * 8) * scale,
                ImGui.GetColorU32(Accent with { W = .012f }), 32);
        draw.PushClipRect(origin + new Vector2(-150, -8) * scale, origin + new Vector2(150, 150) * scale, true);
        try
        {
            for (var row = 0; row < 7; row++)
            {
                var y = (15 + row * 22) * scale;
                var fade = 1 - Math.Abs(row - 3) / 4f;
                for (var col = -6; col < 6; col++)
                {
                    var alpha = .07f * fade * (1 - Math.Abs(col + .5f) / 6);
                    var a = origin + new Vector2(col * 22 * scale, y);
                    var b = a + new Vector2(22 * scale, 0);
                    draw.AddLine(a, b, ImGui.GetColorU32(Accent with { W = alpha }));
                    if (row < 6) draw.AddLine(a, a + new Vector2(0, 22 * scale), ImGui.GetColorU32(Accent with { W = alpha }));
                }
            }
        }
        finally { draw.PopClipRect(); }
    }

    private void DrawMascotPlatform(Vector2 origin, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        for (var layer = 6; layer >= 1; layer--)
        {
            var center = origin + new Vector2(0, 146) * scale;
            for (var step = 0; step < 32; step++)
            {
                var angle = step * MathF.Tau / 32;
                draw.PathLineTo(center + new Vector2(MathF.Cos(angle) * (69 + layer * 6), MathF.Sin(angle) * (3 + layer * 2)) * scale);
            }
            draw.PathFillConvex(ImGui.GetColorU32(Accent with { W = .025f }));
        }
        var top = origin + new Vector2(-103, 132) * scale;
        var bottom = origin + new Vector2(103, 146) * scale;
        draw.AddRectFilled(top, bottom, ImGui.GetColorU32(new Vector4(.085f, .19f, .29f, 1)), 7 * scale);
        draw.AddRect(top, bottom, ImGui.GetColorU32(Accent with { W = .60f }), 7 * scale);
        draw.AddLine(top + new Vector2(9, 1) * scale, new Vector2(bottom.X - 9 * scale, top.Y + scale),
            ImGui.GetColorU32(Vector4.Lerp(Accent, Vector4.One, .25f)), scale);
    }
}
