using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawConversionTooltip(string description, bool multi, Vector2 window, Vector2 size)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var padding = new Vector2(11, 8) * scale;
        var lower = window + new Vector2(12 * scale);
        var upper = window + size - new Vector2(12 * scale);
        var width = MathF.Min(260 * scale, upper.X - lower.X - 2 * padding.X);
        var textSize = ImGui.CalcTextSize(description, false, width);
        var rowHeight = MathF.Max(20 * scale, ImGui.GetTextLineHeight() + 5 * scale);
        var gridY = textSize.Y + 13 * scale;
        var box = new Vector2(width + 2 * padding.X, gridY + 3 * rowHeight + 2 * padding.Y);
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
            var content = position + padding;
            ImGui.SetCursorScreenPos(content);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            try { ImGui.TextUnformatted(description); }
            finally { ImGui.PopTextWrapPos(); }
            var separator = content + new Vector2(0, textSize.Y + 6 * scale);
            draw.AddLine(separator, separator + new Vector2(width, 0), Tint(.25f, .41f, .40f));
            DrawConversionFeatureGrid(content + new Vector2(0, gridY), width, multi);
        }
        finally { ImGui.PopClipRect(); }
    }

    private float DrawConversionFeatureGrid(Vector2 origin, float width, bool multi)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var rowHeight = MathF.Max(20 * scale, ImGui.GetTextLineHeight() + 5 * scale);
        Feature("Lip-Sync", 0, 0, multi);
        Feature("Expressions", 1, 0, multi);
        Feature("Bone Filters", 0, 1, multi);
        Feature("LivePose", 1, 1, multi);
        Feature("VFX", 0, 2, false);
        Feature("Summons", 1, 2, false);
        return 3 * rowHeight;

        void Feature(string label, int column, int row, bool available)
        {
            var start = origin + new Vector2(column * width / 2, row * rowHeight);
            var colour = available ? new Vector4(.40f, .92f, .64f, 1) : new Vector4(1, .43f, .43f, 1);
            DrawGlyph(available ? FontAwesomeIcon.Check : FontAwesomeIcon.Times,
                start + new Vector2(7 * scale, rowHeight / 2), colour);
            ImGui.GetWindowDrawList().AddText(SnapToPixel(start + new Vector2(21 * scale, (rowHeight - ImGui.GetTextLineHeight()) / 2)),
                ImGui.GetColorU32(Muted), label);
        }
    }
}
