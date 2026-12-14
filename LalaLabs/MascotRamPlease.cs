using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float RamPleaseDuration = 5.2f;

    private static float RamPleaseEnvelope(float time) =>
        GlassEase((time - 1.1f) / .35f) * (1 - GlassEase((time - 4.25f) / .5f));

    private void DrawRamPleaseFace(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        // The box is on his right: glance down at it, ask the user, then
        // glance back once more before returning smoothly to his normal face.
        var boxLook = GlassEase((time - .2f) / .35f) * (1 - GlassEase((time - 1.05f) / .35f))
            + GlassEase((time - 3.7f) / .3f) * (1 - GlassEase((time - 4.35f) / .35f));
        var colour = ImGui.GetColorU32(MascotScreenColour);
        for (var side = -1; side <= 1; side += 2)
            draw.AddCircleFilled(At(side * 14.5f + boxLook * 8, 64 + boxLook * 5), 5.5f * scale, colour);
        var begging = RamPleaseEnvelope(time);
        var opening = MathF.Pow(MathF.Max(0, MathF.Sin((time - 1.45f) * MathF.Tau / .8f)), 2) * begging;
        if (opening > .05f)
        {
            draw.AddRectFilled(At(-5, 76 - opening * 2), At(5, 78 + opening * 5), colour, 4 * scale);
            draw.AddRectFilled(At(-3, 79), At(3, 80 + opening * 2), Tint(.07f, .14f, .17f), 2 * scale);
        }
        else
            draw.AddBezierCubic(At(-5, 76), At(-2, 80), At(2, 80), At(5, 76), colour, 1.8f * scale);
    }

    private static void DrawRamPleaseFinMotion(ImDrawListPtr draw, int start, Vector2 hinge, float time, int side)
    {
        var energy = RamPleaseEnvelope(time);
        // A little upward, inward flutter on both sides: impatient but friendly.
        var angle = -side * (.26f + .19f * MathF.Sin(time * 17 + side * .35f)) * energy;
        RotateBotFin(draw, start, hinge, angle);
    }
}
