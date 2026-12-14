using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawLivePoseMenuTooltip(Vector2 window, Vector2 size, string? unavailable,string? editingScope=null)
        => DrawExperimentalFeatureMenuTooltip(window, size, "Adjust the animation file with /heels livepose", unavailable, editingScope,
            membershipWhenUnavailable: true);

    private void DrawExperimentalFeatureMenuTooltip(Vector2 window, Vector2 size, string description,
        string? unavailable, string? editingScope = null, bool membershipWhenUnavailable = false)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        const string membership = "Requires Ko-Fi Membership";
        var showMembership = (membershipWhenUnavailable || unavailable is null) && !supporterMembership.Latest.Active;
        var badgeWidth = ImGui.CalcTextSize("Experimental").X + 14 * scale;
        var padding = new Vector2(11, 8) * scale;
        var available = size - new Vector2(24 * scale);
        var wrapWidth = Math.Min(available.X - padding.X * 2,
            showMembership ? Math.Max(260 * scale, badgeWidth + 27 * scale + ImGui.CalcTextSize(membership).X) : 260 * scale);
        var text = description + (unavailable is null ? editingScope is null ? "" : $"\n\n{editingScope}" : $"\n\n{unavailable}");
        var textSize = ImGui.CalcTextSize(text, false, wrapWidth);
        var box = new Vector2(wrapWidth + padding.X * 2, textSize.Y + 30 * scale + padding.Y * 2);
        var lower = window + new Vector2(12 * scale);
        var upper = window + size - new Vector2(12 * scale);
        var mouse = ImGui.GetMousePos();
        var preferred = mouse + new Vector2(13, 18) * scale;
        if (preferred.Y + box.Y > upper.Y) preferred.Y = mouse.Y - box.Y - 11 * scale;
        var position = Vector2.Clamp(SnapToPixel(preferred), lower, Vector2.Max(lower, upper - box));
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(position, position + box, Tint(.10f, .17f, .19f), 7 * scale);
        draw.AddRect(position, position + box, Tint(.32f, .56f, .51f), 7 * scale);
        ImGui.PushClipRect(position + Vector2.One, position + box - Vector2.One, true);
        try
        {
            ImGui.SetCursorScreenPos(position + padding);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrapWidth);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            var badge = position + padding + new Vector2(0, textSize.Y + 8 * scale);
            DrawExperimentalBadge(badge, scale);
            if (showMembership)
            {
                DrawGlyph(FontAwesomeIcon.Lock, badge + new Vector2(badgeWidth + 13 * scale, 10 * scale), Amber);
                draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(badge + new Vector2(badgeWidth + 26 * scale,
                    (20 * scale - ImGui.GetTextLineHeight()) / 2)), ImGui.GetColorU32(Muted), membership);
            }
        }
        finally { ImGui.PopClipRect(); }
    }
}
