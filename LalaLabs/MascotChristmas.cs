using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float ChristmasTreeDuration = 8;

    private void DrawChristmasTree(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var fade = Math.Clamp(MathF.Min(time / .45f, (ChristmasTreeDuration - .4f - time) / .45f), 0, 1);
        var outline = ImGui.GetColorU32(MascotScreenColour with { W = fade * .9f });
        var fill = ImGui.GetColorU32(MascotScreenColour with { W = fade * .16f });
        // A little illuminated display icon, using the bot's normal screen palette.
        for (var tier = 0; tier < 3; tier++)
        {
            var top = 55 + tier * 6;
            var bottom = top + 13;
            var width = 8 + tier * 4;
            draw.AddTriangleFilled(At(0, top), At(width, bottom), At(-width, bottom), fill);
            draw.AddLine(At(-width, bottom), At(0, top), outline, 1.4f * scale);
            draw.AddLine(At(0, top), At(width, bottom), outline, 1.4f * scale);
            draw.AddLine(At(-width, bottom), At(width, bottom), outline, scale);
        }
        draw.AddRectFilled(At(-2, 80), At(2, 85), outline, scale);
        draw.AddLine(At(-9, 85), At(9, 85), ImGui.GetColorU32(MascotScreenColour with { W = fade * .4f }), scale);
        var star = At(0, 52);
        var sparkle = 2.5f + .35f * MathF.Sin(time * 3);
        draw.AddQuadFilled(star - new Vector2(0, sparkle * scale), star + new Vector2(sparkle * scale, 0),
            star + new Vector2(0, sparkle * scale), star - new Vector2(sparkle * scale, 0), outline);
        for (var bauble = 0; bauble < 5; bauble++)
        {
            var x = bauble % 2 == 0 ? -3 - bauble : 3 + bauble;
            var y = 64 + bauble * 3.5f;
            var twinkle = .65f + .35f * MathF.Sin(time * 2.5f + bauble * 1.8f);
            draw.AddCircleFilled(At(x, y), 1.3f * scale,
                ImGui.GetColorU32(MascotScreenColour with { W = fade * twinkle }), 12);
        }
    }

    private void DrawChristmasSnow(Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        var fade = Math.Clamp(MathF.Min((time - .4f) / .8f, (ChristmasTreeDuration - time) / .7f), 0, 1);
        var count = compact ? 8 : 20;
        var width = compact ? 65 : 94;
        for (var flake = 0; flake < count; flake++)
        {
            var progress = (time * (.12f + flake % 3 * .015f) + flake * .618034f) % 1;
            var x = ((flake * .754878f) % 1 * 2 - 1) * width
                + MathF.Sin(time * 1.3f + flake * 2.4f) * 6;
            var y = -6 + progress * 144;
            // Keep the tree and face clear while flakes drift beside and above him.
            var clearance = Math.Clamp((MathF.Abs(x) - 40) / 13, 0, 1);
            if (y < 37 || y > 106) clearance = 1;
            var alpha = fade * clearance * MathF.Sin(progress * MathF.PI) * .7f;
            if (alpha <= .001f) continue;
            var point = origin + new Vector2(x, y) * scale;
            var radius = (1 + flake % 3 * .4f) * scale;
            var colour = ImGui.GetColorU32(MascotScreenColour with { W = alpha });
            draw.AddCircleFilled(point, radius, colour, 10);
            if (!compact && flake % 4 == 0)
            {
                draw.AddLine(point - new Vector2(radius * 2, 0), point + new Vector2(radius * 2, 0), colour, scale);
                draw.AddLine(point - new Vector2(0, radius * 2), point + new Vector2(0, radius * 2), colour, scale);
            }
        }
    }
}
