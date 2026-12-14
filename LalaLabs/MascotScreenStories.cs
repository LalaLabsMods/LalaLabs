using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static void DrawIdleEllipse(Vector2 centre, Vector2 radius, uint colour)
    {
        var draw = ImGui.GetWindowDrawList();
        for (var index = 0; index < 24; index++)
        {
            var angle = index * MathF.Tau / 24;
            draw.PathLineTo(centre + new Vector2(MathF.Cos(angle) * radius.X, MathF.Sin(angle) * radius.Y));
        }
        draw.PathFillConvex(colour);
    }

    private static float IdleStoryEase(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    private void DrawTinyAquarium(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var fade = IdleStoryEase(time / .3f) * (1 - IdleStoryEase((time - 6.7f) / .7f));
        var cross = IdleStoryEase((time - 2.85f) / .35f) * (1 - IdleStoryEase((time - 3.75f) / .4f));
        var fishX = -43 + 86 * Math.Clamp((time - .3f) / 4.2f, 0, 1);
        var following = time < 4.5f ? fishX : 43 - 86 * Math.Clamp((time - 2.3f) / 3.25f, 0, 1);
        var eyeOffset = Math.Clamp(following * .12f, -5, 5) * fade;
        var ink = ImGui.GetColorU32(MascotScreenColour);
        for (var side = -1; side <= 1; side += 2)
        {
            var x = side * 14.5f + eyeOffset * (1 - cross) - side * 6 * cross;
            draw.AddCircleFilled(At(x, 64 - 4 * fade), (5.5f - .8f * cross) * scale, ink);
        }
        if (cross > .5f) draw.AddCircle(At(0, 73), 2.5f * scale, ink, 12, 1.4f * scale);
        else draw.AddBezierCubic(At(-5, 74), At(-3, 78), At(3, 78), At(5, 74), ink, 1.5f * scale);
        // Bubbles and a low waterline keep the aquarium recognisable at dock size.
        draw.AddBezierCubic(At(-32, 84), At(-12, 82), At(12, 86), At(32, 83),
            ImGui.GetColorU32(MascotScreenColour with { W = fade * .25f }), scale);
        for (var bubble = 0; bubble < 3; bubble++)
        {
            var cycle = (time * .38f + bubble * .31f) % 1;
            var x = -27 + bubble * 26 + MathF.Sin(time * 2 + bubble) * 1.4f;
            draw.AddCircle(At(x, 83 - cycle * 33), (1.1f + bubble * .25f) * scale,
                ImGui.GetColorU32(MascotScreenColour with { W = fade * MathF.Sin(cycle * MathF.PI) * .4f }), 10, .8f * scale);
        }
        if (time is >= .3f and < 4.5f) Fish(fishX, 76 + MathF.Sin(time * 3) * 2, 1, new(1, .73f, .43f, fade));
        if (time is >= 2.3f and < 5.55f)
            Fish(43 - 86 * (time - 2.3f) / 3.25f, 69 + MathF.Sin(time * 2.8f + 1) * 1.6f, -1, new(.76f, .67f, 1, fade));

        void Fish(float x, float y, int direction, Vector4 colour)
        {
            var tint = ImGui.GetColorU32(colour);
            DrawIdleEllipse(At(x, y), new Vector2(5.5f, 3.3f) * scale, tint);
            var flick = MathF.Sin(time * 10) * .7f;
            draw.AddTriangleFilled(At(x - direction * 4, y), At(x - direction * 9, y - 3 + flick), At(x - direction * 9, y + 3 + flick), tint);
            draw.AddTriangleFilled(At(x - 1, y - 2), At(x + 1, y - 5), At(x + 3, y - 2), tint);
            draw.AddCircleFilled(At(x + direction * 2.8f, y - .6f), 1 * scale, Tint(.06f, .12f, .17f, fade));
        }
    }

    private void DrawWindowCleaning(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var up = IdleStoryEase((time - .45f) / 1.2f);
        var down = IdleStoryEase((time - 1.85f) / 1.0f);
        var bladeY = time < .45f ? 96 - 13 * IdleStoryEase(time / .45f)
            : time < 1.85f ? 83 - up * 33
            : time < 2.85f ? 50 + down * 36
            : 86 + 20 * IdleStoryEase((time - 2.85f) / .35f);
        var toolAlpha = IdleStoryEase(time / .2f) * (1 - IdleStoryEase((time - 3.0f) / .2f));
        for (var spot = 0; spot < 5; spot++)
        {
            var x = -27 + spot * 13;
            var y = 53 + spot % 3 * 10;
            var clean = time >= 1.65f || time >= .45f && y >= bladeY;
            if (!clean) draw.AddCircleFilled(At(x, y), (2 + spot % 2) * scale,
                Tint(.56f, .71f, .73f, .20f), 12);
        }
        var ink = ImGui.GetColorU32(MascotScreenColour);
        var blink = toolAlpha * Math.Clamp(1 - Math.Abs(bladeY - 64) / 7, 0, 1);
        foreach (var side in new[] { -1, 1 })
            DrawIdleEllipse(At(side * 14.5f, 64), new Vector2(5.5f, 5.5f - blink * 4.3f) * scale, ink);
        draw.AddBezierCubic(At(-5, 75), At(-3, 79), At(3, 79), At(5, 75), ink, 1.5f * scale);
        if (toolAlpha > 0)
        {
            // A straight rubber blade, silver head and short central grip read as
            // a hand-held squeegee rather than a pivoting windscreen wiper.
            draw.AddQuadFilled(At(-7, bladeY + 1), At(7, bladeY + 1), At(3, bladeY + 7), At(-3, bladeY + 7),
                Tint(.52f, .65f, .72f, toolAlpha));
            draw.AddRectFilled(At(-3, bladeY + 5), At(3, bladeY + 17),
                Tint(.28f, .65f, .53f, toolAlpha), 2 * scale);
            draw.AddLine(At(-1.4f, bladeY + 8), At(-1.4f, bladeY + 14),
                Tint(.65f, .92f, .80f, .65f * toolAlpha), .8f * scale);
            draw.AddRectFilled(At(-29, bladeY - 2), At(29, bladeY + 2),
                Tint(.53f, .68f, .76f, toolAlpha), 1.1f * scale);
            draw.AddLine(At(-27, bladeY - 1), At(27, bladeY - 1),
                Tint(.88f, .95f, 1, .85f * toolAlpha), .8f * scale);
            draw.AddLine(At(-29, bladeY + 2), At(29, bladeY + 2),
                Tint(.10f, .18f, .23f, toolAlpha), 1.6f * scale);
        }
    }

    private void DrawPixelPet(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var fade = IdleStoryEase(time / .3f) * (1 - IdleStoryEase((time - 6.5f) / .7f));
        var walk = IdleStoryEase(time / 2.9f);
        var x = -43 + walk * 66;
        var asleep = IdleStoryEase((time - 2.9f) / .55f);
        var ink = ImGui.GetColorU32(MascotScreenColour);
        // Eyes look down at the visitor, then struggle to stay open as it naps.
        var sleepy = IdleStoryEase((time - 4.2f) / .8f) * (1 - IdleStoryEase((time - 6.3f) / .5f));
        var blink = MathF.Pow(Math.Max(0, MathF.Sin(time * 3.5f)), 8) * sleepy;
        foreach (var side in new[] { -1, 1 })
        {
            var centre = At(side * 14.5f + (x - side * 14.5f) * .08f * fade, 64 - 3 * fade);
            DrawIdleEllipse(centre, new Vector2(5.5f, Math.Max(1.1f, 5.5f - blink * 4.4f)) * scale, ink);
        }
        draw.AddBezierCubic(At(-5, 75), At(-3, 79), At(3, 79), At(5, 75), ink, 1.5f * scale);
        var colour = ImGui.GetColorU32(new Vector4(.82f, .72f, 1, fade));
        var light = ImGui.GetColorU32(new Vector4(.94f, .87f, 1, fade));
        var dark = Tint(.09f, .14f, .20f, fade);
        var bob = (1 - asleep) * MathF.Sin(time * 12) * .6f + asleep * MathF.Sin(time * 2.2f) * .35f;
        var y = 79 + bob;
        if (asleep < 1)
        {
            draw.AddRectFilled(At(x - 7, y - 2), At(x + 4, y + 4), colour, 2 * scale);
            for (var leg = 0; leg < 2; leg++)
            {
                var step = MathF.Sin(time * 12 + leg * MathF.PI) * 1.4f * (1 - asleep);
                draw.AddRectFilled(At(x - 5 + leg * 7 + step, y + 2), At(x - 3 + leg * 7 + step, y + 6), colour, .5f * scale);
            }
            draw.AddBezierCubic(At(x - 7, y), At(x - 14, y - 2), At(x - 9, y - 11), At(x - 14, y - 9 + MathF.Sin(time * 5)),
                colour, 2 * scale);
        }
        else
        {
            DrawIdleEllipse(At(x - 1, y + 1), new Vector2(9, 4.5f) * scale, colour);
            draw.AddBezierCubic(At(x - 9, y + 1), At(x - 8, y + 7), At(x + 4, y + 6), At(x + 1, y + 2), light, 2 * scale);
        }
        var headX = x + 6 - asleep * 2;
        var headY = y - 4 + asleep * 3;
        draw.AddRectFilled(At(headX - 4, headY - 3), At(headX + 4, headY + 3), colour, 1.5f * scale);
        draw.AddTriangleFilled(At(headX - 4, headY - 1), At(headX - 4, headY - 7), At(headX, headY - 3), colour);
        draw.AddTriangleFilled(At(headX, headY - 3), At(headX + 4, headY - 7), At(headX + 4, headY - 1), colour);
        if (asleep < .5f)
        {
            draw.AddRectFilled(At(headX - 2, headY - 1), At(headX - 1, headY + .5f), dark);
            draw.AddRectFilled(At(headX + 1, headY - 1), At(headX + 2, headY + .5f), dark);
        }
        else
        {
            draw.AddLine(At(headX - 2.5f, headY), At(headX - .5f, headY), dark, scale);
            draw.AddLine(At(headX + .5f, headY), At(headX + 2.5f, headY), dark, scale);
            var drift = Math.Max(0, time - 3.2f) % 1.8f / 1.8f;
            var z = At(x - 2, 67 - drift * 8);
            var zColour = ImGui.GetColorU32(new Vector4(.82f, .72f, 1, fade * MathF.Sin(drift * MathF.PI)));
            draw.AddLine(z, z + new Vector2(4, 0) * scale, zColour, scale);
            draw.AddLine(z + new Vector2(4, 0) * scale, z + new Vector2(0, 4) * scale, zColour, scale);
            draw.AddLine(z + new Vector2(0, 4) * scale, z + new Vector2(4, 4) * scale, zColour, scale);
        }
    }
}
