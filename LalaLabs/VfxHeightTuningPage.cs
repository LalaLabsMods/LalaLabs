using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private float vfxHeightOffset;

    private void OpenVfxHeightTuning(Review current)
    {
        if (!supporterMembership.Latest.Active || current.Vfx?.HeightAvailable != true) return;
        vfxHeightOffset = Math.Clamp(current.Vfx.HeightOffset, -VfxParticleScale.MaximumHeight, VfxParticleScale.MaximumHeight);
        vfxTuning = new(current, false, Height: true);
    }

    private void DrawVfxHeightTuning(Vector2 window, Vector2 size, VfxTuning editor)
    {
        var scale = Scale;
        var dimensions = new Vector2(Math.Min(354 * scale, size.X - 24 * scale), 322 * scale);
        var panel = SnapToPixel(window + (size - dimensions) / 2);
        var padding = 16 * scale;
        var width = dimensions.X - padding * 2;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + dimensions, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + dimensions, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Adjust VFX height");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 49 * scale));
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            try { ImGui.TextColored(Muted, "Move supported VFX up or down. Limited to ±2 units. Up follows the effect's attachment orientation."); }
            finally { ImGui.PopTextWrapPos(); }
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 107 * scale));
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Height");
        var label = $"{vfxHeightOffset:+0.00;-0.00;0.00}";
        ImGui.SetCursorScreenPos(new(panel.X + dimensions.X - padding - ImGui.CalcTextSize(label).X, panel.Y + 107 * scale));
        ImGui.TextColored(Accent, label);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 137 * scale));
        ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 9 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, 14 * scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.20f, .29f, .39f, 1));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(.25f, .36f, .47f, 1));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(.28f, .40f, .52f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.39f, .53f, .65f, 1));
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Accent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Accent);
        try { ImGui.SliderFloat("##vfx-height-offset", ref vfxHeightOffset, -VfxParticleScale.MaximumHeight,
            VfxParticleScale.MaximumHeight, "", ImGuiSliderFlags.AlwaysClamp); }
        finally { ImGui.PopStyleColor(6); ImGui.PopStyleVar(4); }
        vfxHeightOffset = MathF.Round(vfxHeightOffset, 2);
        draw.AddLine(new(panel.X + dimensions.X / 2, panel.Y + 160 * scale),
            new(panel.X + dimensions.X / 2, panel.Y + 165 * scale), ImGui.GetColorU32(Muted));
        using (fonts?.Small.Push())
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, 166 * scale)); ImGui.TextColored(Muted, "Down");
            ImGui.SetCursorScreenPos(new(panel.X + dimensions.X - padding - ImGui.CalcTextSize("Up").X, panel.Y + 166 * scale));
            ImGui.TextColored(Muted, "Up");
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 195 * scale));
        if (DrawVfxAction("Reset height · 0", "##vfx-reset-height", new(width, 28 * scale), false, FontAwesomeIcon.UndoAlt)) vfxHeightOffset = 0;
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
            var offset = vfxHeightOffset;
            Run(() => ChangeVfxAdjustment(editor.Review, null, null, false, heightOffset: offset));
        }
    }
}
