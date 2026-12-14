using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record SummonTuning(Review Review, bool Size);
    private SummonTuning? summonTuning;
    private int summonSizePercent = 50;
    private Vector3 summonPositionOffset;

    private void OpenSummonTuning(Review current, bool size)
    {
        if (!supporterMembership.Latest.Active) return;
        summonSizePercent = Math.Clamp(current.Summons!.SizePercent, 10, 120);
        summonPositionOffset = current.Summons.Position
            ? new(current.Summons.OffsetX, current.Summons.OffsetY, current.Summons.OffsetZ) : Vector3.Zero;
        summonTuning = new(current, size);
    }

    private void DrawSummonTuning(Vector2 window, Vector2 size, bool focus)
    {
        if (summonTuning is not { } editor) return;
        if (!supporterMembership.Latest.Active || !ReferenceEquals(editor.Review, review)) { summonTuning = null; return; }
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { summonTuning = null; return; }
        var scale = Scale;
        var panelSize = new Vector2(Math.Min(354 * scale, size.X - 24 * scale), (editor.Size ? 300 : 426) * scale);
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var padding = 16 * scale;
        var width = panelSize.X - padding * 2;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted(editor.Size ? "Adjust summon size" : "Adjust summon position");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 48 * scale));
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            try { ImGui.TextColored(Muted, editor.Size ? "Scale relative to the original summon. Recommended: 50%."
                : "Small offsets from the original position. Each axis is limited to ±2 units."); }
            finally { ImGui.PopTextWrapPos(); }
        }
        if (editor.Size)
        {
            Label("Overall size", $"{summonSizePercent}%", 94);
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, 122 * scale));
            StyleSlider(() => ImGui.SliderInt("##summon-size-percent", ref summonSizePercent, 10, 120, "", ImGuiSliderFlags.AlwaysClamp));
            Endpoints("10%", "120%", 151);
            var marker = panel.X + padding + (width - 14 * scale) * (50 - 10) / 110f + 7 * scale;
            draw.AddLine(new(marker, panel.Y + 145 * scale), new(marker, panel.Y + 150 * scale), ImGui.GetColorU32(Accent));
        }
        else
        {
            Axis("Sideways", "Left", "Right", "##summon-x", ref summonPositionOffset.X, 94);
            Axis("Height", "Down", "Up", "##summon-y", ref summonPositionOffset.Y, 166);
            Axis("Forward / back", "Back", "Forward", "##summon-z", ref summonPositionOffset.Z, 238);
        }
        var resetY = editor.Size ? 178 : 312;
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, resetY * scale));
        if (DrawVfxAction(editor.Size ? "Reset to recommended · 50%" : "Reset position · 0", "##summon-reset-values", new(width, 28 * scale), false, FontAwesomeIcon.UndoAlt))
        {
            if (editor.Size) summonSizePercent = 50; else summonPositionOffset = Vector3.Zero;
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, (resetY + 36) * scale));
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, "Apply, then test the affected emote below.");
        var bottom = panel.Y + panelSize.Y - 50 * scale;
        ImGui.SetCursorScreenPos(new(panel.X + padding, bottom));
        var cancelWidth = width * .34f;
        var cancel = DrawReviewButton("Cancel", new(cancelWidth, 34 * scale));
        ImGui.SameLine(0, 8 * scale);
        var apply = Primary("Apply", new(width - cancelWidth - 8 * scale, 34 * scale), out _);
        if (cancel || apply) summonTuning = null;
        if (apply)
        {
            var percent = summonSizePercent;
            var offset = summonPositionOffset;
            Run(() => ChangeSummonAdjustment(editor.Review, editor.Size ? percent != 100 : null,
                editor.Size ? null : offset != Vector3.Zero, editor.Size ? percent : null, editor.Size ? null : offset));
        }

        void Label(string label, string value, float y)
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, y * scale));
            using (fonts?.Action.Push()) ImGui.TextUnformatted(label);
            ImGui.SetCursorScreenPos(new(panel.X + panelSize.X - padding - ImGui.CalcTextSize(value).X, panel.Y + y * scale));
            ImGui.TextColored(Accent, value);
        }
        void Endpoints(string left, string right, float y)
        {
            using var font = fonts?.Small.Push();
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, y * scale)); ImGui.TextColored(Muted, left);
            ImGui.SetCursorScreenPos(new(panel.X + panelSize.X - padding - ImGui.CalcTextSize(right).X, panel.Y + y * scale)); ImGui.TextColored(Muted, right);
        }
        void Axis(string label, string left, string right, string id, ref float value, float y)
        {
            Label(label, $"{value:+0.00;-0.00;0.00}", y);
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, (y + 26) * scale));
            var selected = value;
            StyleSlider(() => ImGui.SliderFloat(id, ref selected, -SummonAdjustmentLimits.MaximumOffset, SummonAdjustmentLimits.MaximumOffset, "", ImGuiSliderFlags.AlwaysClamp));
            value = MathF.Round(selected, 2);
            var center = panel.X + panelSize.X / 2;
            draw.AddLine(new(center, panel.Y + (y + 49) * scale), new(center, panel.Y + (y + 54) * scale), ImGui.GetColorU32(Muted));
            Endpoints(left, right, y + 50);
        }
        void StyleSlider(Action action)
        {
            ImGui.SetNextItemWidth(width);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9 * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 9 * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale);
            ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, 14 * scale);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.20f, .29f, .39f, 1));
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(.25f, .36f, .47f, 1));
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(.28f, .40f, .52f, 1));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.39f, .53f, .65f, 1));
            ImGui.PushStyleColor(ImGuiCol.SliderGrab, Accent); ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Accent);
            try { action(); }
            finally { ImGui.PopStyleColor(6); ImGui.PopStyleVar(4); }
        }
    }
}
