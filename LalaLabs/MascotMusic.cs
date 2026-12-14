using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float MusicDanceDuration = 7.2f;

    private static float MusicDanceEnergy(float time)
    {
        var fade = Math.Clamp(MathF.Min(time / .5f, (MusicDanceDuration - time) / .7f), 0, 1);
        return fade * fade * (3 - 2 * fade);
    }

    private static Vector4 MusicColour(float phase, float alpha)
    {
        return new Vector4(.55f + .4f * MathF.Sin(phase), .55f + .4f * MathF.Sin(phase + 2.1f),
            .55f + .4f * MathF.Sin(phase + 4.2f), alpha);
    }

    private void DrawMusicLights(Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        var energy = MusicDanceEnergy(time);
        var beat = .75f + .25f * MathF.Cos(time * 12);
        var center = origin + new Vector2(0, 75) * scale;
        // Soft concentric colour washes stay readable in the small dock.
        for (var layer = 5; layer >= 1; layer--)
            draw.AddCircleFilled(center, (38 + layer * 7) * scale,
                ImGui.GetColorU32(MusicColour(time * 1.6f + layer * .22f, .025f * energy * beat)), 32);
        if (compact) return;

        // Narrow, translucent fans sweep beside the chassis; the bot is drawn over them.
        for (var side = -1; side <= 1; side += 2)
        {
            var source = origin + new Vector2(side * 84, 128) * scale;
            for (var beam = 0; beam < 3; beam++)
            {
                var sweep = MathF.Sin(time * 1.9f + beam * 1.7f + side) * 23;
                var tip = origin + new Vector2(side * (61 + beam * 13) + sweep, 9 + beam * 10) * scale;
                var colour = MusicColour(time * 1.3f + beam * 2 + side, energy * .075f * beat);
                draw.AddTriangleFilled(source, tip - new Vector2(5 * scale, 0), tip + new Vector2(5 * scale, 0),
                    ImGui.GetColorU32(colour));
                draw.AddLine(source, tip, ImGui.GetColorU32(colour with { W = energy * .25f * beat }), scale);
            }
        }
    }

    private void DrawMusicVisualiser(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        var fade = Math.Clamp(time / .35f, 0, 1);
        for (var bar = 0; bar < 9; bar++)
        {
            var wave = .5f + .5f * MathF.Sin(time * (8 + bar * .31f) + bar * 1.9f);
            var pulse = .5f + .5f * MathF.Cos(time * 12 - MathF.Abs(bar - 4) * .6f);
            var height = (5 + 14 * wave + 7 * pulse) * fade;
            var x = -27 + bar * 6;
            var colour = MusicColour(time * 1.4f + bar * .45f, fade);
            draw.AddRectFilled(origin + new Vector2(x, 81 - height) * scale,
                origin + new Vector2(x + 3.5f, 81) * scale, ImGui.GetColorU32(colour), 1.4f * scale);
            draw.AddRectFilled(origin + new Vector2(x, 78 - height) * scale,
                origin + new Vector2(x + 3.5f, 79 - height) * scale,
                ImGui.GetColorU32(colour with { W = fade * .5f }), .5f * scale);
        }
    }

    private static void DrawMusicFinMotion(ImDrawListPtr draw, int vertexStart, Vector2 hinge, float time, int side)
    {
        // Rock the entire shaded fin around its attachment, with a small phase
        // difference between sides. The later chassis sway carries both with it.
        var energy = MusicDanceEnergy(time);
        var angle = side * (.36f * MathF.Sin(time * 6 + side * .65f)
            + .06f * MathF.Sin(time * 12)) * energy;
        RotateBotFin(draw, vertexStart, hinge, angle);
    }

    private static void RotateBotFin(ImDrawListPtr draw, int vertexStart, Vector2 hinge, float angle)
    {
        var cosine = MathF.Cos(angle); var sine = MathF.Sin(angle);
        for (var index = vertexStart; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var offset = vertex.Pos - hinge;
            vertex.Pos = hinge + new Vector2(offset.X * cosine - offset.Y * sine,
                offset.X * sine + offset.Y * cosine);
            draw.VtxBuffer[index] = vertex;
        }
    }

    private static void DrawMusicDanceMotion(ImDrawListPtr draw, int vertexStart, Vector2 origin, float scale, float hover, float time)
    {
        var energy = MusicDanceEnergy(time);
        var sway = MathF.Sin(time * 6);
        var angle = sway * .13f * energy;
        var cosine = MathF.Cos(angle);
        var sine = MathF.Sin(angle);
        var pivot = origin + new Vector2(0, 113 + hover) * scale;
        var translation = new Vector2(sway * 5, -MathF.Abs(MathF.Sin(time * 6)) * 4) * (energy * scale);
        for (var index = vertexStart; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var offset = vertex.Pos - pivot;
            vertex.Pos = pivot + translation + new Vector2(offset.X * cosine - offset.Y * sine,
                offset.X * sine + offset.Y * cosine);
            draw.VtxBuffer[index] = vertex;
        }
    }
}
