using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float PetDuration = 3.2f;

    private static float PetEnergy(float time)
    {
        var fade = Math.Clamp(MathF.Min(time / .35f, (PetDuration - time) / .55f), 0, 1);
        return fade * fade * (3 - 2 * fade);
    }

    private static void DrawPetFinMotion(ImDrawListPtr draw, int vertexStart, Vector2 hinge, float time, int side)
    {
        // Lift both fins contentedly, adding a small tremble as he rubs into
        // the hand. The petting envelope returns them to rest at both ends.
        var angle = -side * (.23f + .075f * MathF.Sin(time * 9 + side * .4f)) * PetEnergy(time);
        RotateBotFin(draw, vertexStart, hinge, angle);
    }

    private static void DrawPetMotion(ImDrawListPtr draw, int vertexStart, Vector2 origin, float scale, float hover, float time)
    {
        var energy = PetEnergy(time);
        var rub = MathF.Sin(time * 6);
        var angle = -(.065f + rub * .06f) * energy;
        var cosine = MathF.Cos(angle);
        var sine = MathF.Sin(angle);
        var pivot = origin + new Vector2(0, 112 + hover) * scale;
        var lift = new Vector2(3 + rub * 3, -4 - MathF.Abs(rub) * 2) * (energy * scale);
        for (var index = vertexStart; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var offset = vertex.Pos - pivot;
            vertex.Pos = pivot + lift + new Vector2(offset.X * cosine - offset.Y * sine,
                offset.X * sine + offset.Y * cosine);
            draw.VtxBuffer[index] = vertex;
        }
    }

    private void DrawPetHand(Vector2 origin, float scale, float hover, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        var active = time >= 0;
        var energy = active ? PetEnergy(time) : 0;
        var alpha = active ? energy : .7f;
        var stroke = active ? MathF.Sin(time * 6) * 7 * energy : 0;
        var center = origin + new Vector2(14 + stroke, 31 + hover - 6 * energy) * scale;
        var angle = .18f + (active ? MathF.Sin(time * 6) * .07f * energy : 0);
        var cosine = MathF.Cos(angle);
        var sine = MathF.Sin(angle);
        Vector2 At(float x, float y) => center + new Vector2(x * cosine - y * sine, x * sine + y * cosine) * scale;
        var edge = Tint(.12f, .23f, .29f, alpha);
        var glove = Tint(.94f, .98f, 1, alpha);

        // Draw a single tessellated silhouette. Shared triangle edges are neither
        // stroked nor antialiased, avoiding stacked alpha at the finger joins.
        var points = PetHandMesh.Outline;
        var triangles = PetHandMesh.Triangles;
        var fillFlags = draw.Flags;
        draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            for (var index = 0; index < triangles.Length; index += 3)
            {
                var a = points[triangles[index]];
                var b = points[triangles[index + 1]];
                var c = points[triangles[index + 2]];
                draw.AddTriangleFilled(At(a.X, a.Y), At(b.X, b.Y), At(c.X, c.Y), glove);
            }
        }
        finally { draw.Flags = fillFlags; }
        foreach (var point in points) draw.PathLineTo(At(point.X, point.Y));
        draw.PathStroke(edge, ImDrawFlags.Closed, 1.35f * scale);
        var crease = Tint(.25f, .36f, .42f, alpha * .65f);
        draw.AddBezierCubic(At(-18, -6.5f), At(-12, -8), At(-7, -10), At(-2, -9), crease, .9f * scale);
        draw.AddBezierCubic(At(-9, -3), At(-5, -5), At(-1, -5), At(2, -4), crease, .9f * scale);

        if (!active) return;
        for (var heart = 0; heart < 2; heart++)
        {
            var phase = (time * .65f + heart * .5f) % 1;
            var pink = Tint(1, .57f, .71f, MathF.Sin(phase * MathF.PI) * energy * .85f);
            var point = origin + new Vector2(-38 - heart * 8, 36 - phase * 25 + hover) * scale;
            var radius = (2.5f + heart * .4f) * scale;
            draw.AddCircleFilled(point + new Vector2(-radius * .55f, 0), radius, pink, 12);
            draw.AddCircleFilled(point + new Vector2(radius * .55f, 0), radius, pink, 12);
            draw.AddTriangleFilled(point + new Vector2(-radius * 1.5f, .25f * radius),
                point + new Vector2(radius * 1.5f, .25f * radius), point + new Vector2(0, radius * 1.9f), pink);
        }
    }
}
