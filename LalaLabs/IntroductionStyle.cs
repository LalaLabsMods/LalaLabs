using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawIntroductionSelection(Vector2 position, Vector2 size, bool selected)
    {
        var draw = ImGui.GetWindowDrawList();
        var navy = new Vector4(.065f, .13f, .21f, 1);
        var fill = selected ? Vector4.Lerp(navy, Accent, .13f) : navy;
        var border = Vector4.Lerp(navy, Accent, selected ? .80f : .38f);
        draw.AddRectFilled(position, position + size, ImGui.GetColorU32(fill), 9 * Scale);
        draw.AddRect(position, position + size, ImGui.GetColorU32(border), 9 * Scale);
        if (selected)
            draw.AddLine(position + new Vector2(10, 2) * Scale,
                position + new Vector2(size.X - 10 * Scale, 2 * Scale), ImGui.GetColorU32(Accent with { W = .24f }));
    }
}
