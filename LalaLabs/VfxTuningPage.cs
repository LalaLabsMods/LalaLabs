using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private Vector2? vfxOptionsMenu;
    private sealed record VfxTuning(Review Review, bool Size, bool Height = false);
    private VfxTuning? vfxTuning;
    private int vfxTuningPercent = 50;

    private void OpenVfxTuning(Review current, bool size)
    {
        if (!supporterMembership.Latest.Active) return;
        vfxTuningPercent = Math.Clamp(size ? current.Vfx?.SizePercent ?? 50 : current.Vfx?.PositionPercent ?? 50, size ? 10 : 0, 120);
        vfxTuning = new(current, size);
    }

    private void DrawVfxOptionsMenu(Vector2 window, Vector2 size)
    {
        if (vfxOptionsMenu is not { } anchor) return;
        var dimensions = new Vector2(Math.Min(220 * Scale, size.X - 24 * Scale), 122 * Scale);
        var position = Vector2.Clamp(anchor + new Vector2(-dimensions.X + 24 * Scale, 28 * Scale),
            window + new Vector2(12, 60) * Scale, window + size - dimensions - new Vector2(12 * Scale));
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && !ImGui.IsMouseHoveringRect(position, position + dimensions)) { vfxOptionsMenu = null; return; }
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(position, position + dimensions, Tint(.078f, .135f, .155f), 9 * Scale);
        draw.AddRect(position, position + dimensions, Tint(.25f, .41f, .40f), 9 * Scale);
        var current = review;
        var busy = testing is not null || reloadPending || stage is not null || PenumbraStatus != Readiness.Ready || modBatch is not null;
        var rescan = Row("Rescan", FontAwesomeIcon.SyncAlt, 0, current is not null && !busy && supporterMembership.Latest.Active);
        var revert = Row("Revert", FontAwesomeIcon.UndoAlt, 1, current is not null && !busy
            && (current.Vfx?.Active == true || current.Rows.Any(r => r.Animation.VfxPrivateSources is { Count: > 0 })));
        var save=Row("Save VFX to library",FontAwesomeIcon.Save,2,current is not null&&!busy&&expressQueue is null);
        if(save){vfxOptionsMenu=null;Run(()=>OpenVfxLibrary(importing:true));}
        if (rescan || revert)
        {
            vfxOptionsMenu = null;
            Run(() => ChangeVfxAdjustment(current!, null, null, revert, rescan: rescan));
        }
        bool Row(string label, FontAwesomeIcon icon, int index, bool enabled)
        {
            var top = position + new Vector2(4, 4 + index * 38) * Scale;
            var rowSize = new Vector2(dimensions.X - 8 * Scale, 38 * Scale);
            ImGui.SetCursorScreenPos(top); ImGui.BeginDisabled(!enabled);
            var clicked = ImGui.InvisibleButton("##vfx-menu-" + index, rowSize);
            var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled); ImGui.EndDisabled();
            if (hovered && enabled) draw.AddRectFilled(top, top + rowSize, ImGui.GetColorU32(Accent with { W = .08f }), 6 * Scale);
            var colour = enabled ? Accent : Muted with { W = .45f };
            DrawGlyph(icon, top + new Vector2(17, 19) * Scale, colour);
            using(fonts?.Body.Push())draw.AddText(SnapToPixel(top + new Vector2(36 * Scale, (rowSize.Y - ImGui.GetTextLineHeight()) / 2)), ImGui.GetColorU32(colour), label);
            return clicked;
        }
    }

    private void DrawVfxTuning(Vector2 window, Vector2 size, bool focus)
    {
        if (vfxTuning is not { } editor) return;
        if (!supporterMembership.Latest.Active || !ReferenceEquals(editor.Review, review)) { vfxTuning = null; return; }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { vfxTuning = null; return; }
        if (focus) ImGui.SetWindowFocus();
        if (editor.Height) { DrawVfxHeightTuning(window, size, editor); return; }
        var scale = Scale;
        var dimensions = new Vector2(Math.Min(354 * scale, size.X - 24 * scale), 322 * scale);
        var panel = SnapToPixel(window + (size - dimensions) / 2);
        var padding = 16 * scale; var width = dimensions.X - 2 * padding;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + dimensions, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + dimensions, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted(editor.Size ? "Adjust VFX size" : "Adjust VFX spread");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 49 * scale));
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            try { ImGui.TextColored(Muted, editor.Size ? "Scale relative to the original VFX. Recommended: 50%."
                : "Adjust how far the VFX extends from its attachment points. Lower values bring it closer together. Recommended: 50%."); }
            finally { ImGui.PopTextWrapPos(); }
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 107 * scale));
        using (fonts?.Action.Push()) ImGui.TextUnformatted(editor.Size ? "Overall size" : "VFX spread");
        var label = $"{vfxTuningPercent}%";
        ImGui.SetCursorScreenPos(new(panel.X + dimensions.X - padding - ImGui.CalcTextSize(label).X, panel.Y + 107 * scale));
        ImGui.TextColored(Accent, label);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 137 * scale));
        ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9 * scale); ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 9 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale); ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, 14 * scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.20f, .29f, .39f, 1));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(.25f, .36f, .47f, 1));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(.28f, .40f, .52f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.39f, .53f, .65f, 1));
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Accent); ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Accent);
        var minimum = editor.Size ? 10 : 0;
        try { ImGui.SliderInt("##vfx-tuning-percent", ref vfxTuningPercent, minimum, 120, "", ImGuiSliderFlags.AlwaysClamp); }
        finally { ImGui.PopStyleColor(6); ImGui.PopStyleVar(4); }
        using (fonts?.Small.Push())
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, 166 * scale)); ImGui.TextColored(Muted, $"{minimum}%");
            ImGui.SetCursorScreenPos(new(panel.X + dimensions.X - padding - ImGui.CalcTextSize("120%").X, panel.Y + 166 * scale)); ImGui.TextColored(Muted, "120%");
        }
        var marker = panel.X + padding + 7 * scale + (width - 14 * scale) * (50 - minimum) / (120f - minimum);
        draw.AddLine(new(marker, panel.Y + 160 * scale), new(marker, panel.Y + 165 * scale), ImGui.GetColorU32(Accent));
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 195 * scale));
        if (DrawVfxAction("Reset to recommended · 50%", "##vfx-reset-values", new(width, 28 * scale), false, FontAwesomeIcon.UndoAlt)) vfxTuningPercent = 50;
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 234 * scale));
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, "Apply, then test the affected emote below.");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 272 * scale));
        var cancelWidth = width * .34f;
        var cancel = DrawReviewButton("Cancel", new(cancelWidth, 34 * scale));
        ImGui.SameLine(0, 8 * scale);
        var apply = Primary("Apply", new(width - cancelWidth - 8 * scale, 34 * scale), out _);
        if (cancel || apply) vfxTuning = null;
        if (apply)
        {
            var percent = vfxTuningPercent;
            Run(() => ChangeVfxAdjustment(editor.Review, editor.Size ? percent != 100 : null, editor.Size ? null : percent != 100,
                false, editor.Size ? percent : null, editor.Size ? null : percent));
        }
    }
}
