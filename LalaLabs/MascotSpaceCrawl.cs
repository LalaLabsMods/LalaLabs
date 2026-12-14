using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float SpaceCrawlDuration = 12.4f;
    private static readonly string[] SpaceCrawlLines =
    [
        "LALA LABS", "A LITTLE", "LALAFELL MAGIC", "", "ACROSS EORZEA,",
        "EMOTES AWAIT", "A SMALLER HERO.", "", "ONE BRAVE BOT", "BEGINS THE", "CONVERSION...",
    ];

    private static float SpaceCrawlFade(float time) =>
        Math.Clamp(MathF.Min(time / .6f, (SpaceCrawlDuration - .4f - time) / .7f), 0, 1);

    private void DrawSpaceCrawl(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        var fade = SpaceCrawlFade(time);
        for (var star = 0; star < 15; star++)
        {
            var x = -30 + (star * .618034f % 1) * 60;
            var y = 49 + (star * .754878f % 1) * 36;
            draw.AddCircleFilled(origin + new Vector2(x, y) * scale, .55f * scale,
                Tint(.60f, .76f, .92f, fade * .28f), 8);
        }

        using var font = fonts?.Small.Push();
        var fontSize = 8 * scale;
        var ratio = fontSize / ImGui.GetFontSize();
        for (var row = 0; row < SpaceCrawlLines.Length; row++)
        {
            var line = SpaceCrawlLines[row];
            if (line.Length == 0) continue;
            var y = 94 + row * 8 - Math.Max(0, time - .35f) * 12;
            if (y < 46 || y > 89) continue;
            var width = ImGui.CalcTextSize(line).X * ratio;
            var lineAlpha = GlassEase((y - 48) / 15) * fade;
            var start = draw.VtxBuffer.Size;
            draw.AddText(ImGui.GetFont(), fontSize, origin + new Vector2(-width / (2 * scale), y) * scale,
                ImGui.GetColorU32(new Vector4(1, .80f, .24f, lineAlpha)), line);
            // Project the glyph vertices onto a receding plane: each scanline
            // narrows toward the horizon, not just uniformly smaller text rows.
            for (var index = start; index < draw.VtxBuffer.Size; index++)
            {
                var vertex = draw.VtxBuffer[index];
                var local = (vertex.Pos - origin) / scale;
                var depth = Math.Clamp((local.Y - 46) / 43, .05f, 1);
                var perspective = .20f + .80f * depth;
                vertex.Pos = origin + new Vector2(local.X * perspective,
                    y + (local.Y - y) * (.45f + .55f * depth)) * scale;
                draw.VtxBuffer[index] = vertex;
            }
        }
    }

    private void DrawSpaceShips(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        var fade = SpaceCrawlFade(time);
        for (var ship = 0; ship < 3; ship++)
        {
            var side = ship == 1 ? -1 : 1;
            var phase = time * .23f + ship * 2.1f;
            var center = origin + new Vector2(side * (83 + 9 * MathF.Sin(phase)),
                54 + MathF.Sin(phase * .8f) * 43 + ship * 4) * scale;
            var size = scale * (ship == 2 ? .58f : .8f);
            var angle = MathF.Sin(phase) * .25f + (ship == 1 ? -.25f : .2f);
            var cosine = MathF.Cos(angle); var sine = MathF.Sin(angle);
            Vector2 At(float x, float y) => center + new Vector2(x * cosine - y * sine, x * sine + y * cosine) * size;
            var hull = Tint(.62f, .72f, .80f, fade);
            var shade = Tint(.25f, .36f, .46f, fade);
            var light = Tint(.83f, .93f, 1, fade);
            if (ship == 1)
            {
                // Twin dark hexagonal solar wings and a round central cockpit.
                for (var wing = -1; wing <= 1; wing += 2)
                {
                    draw.AddLine(At(0, 0), At(wing * 11, 0), hull, 2 * size);
                    draw.PathLineTo(At(wing * 7, -8));
                    draw.PathLineTo(At(wing * 11, -12));
                    draw.PathLineTo(At(wing * 15, -8));
                    draw.PathLineTo(At(wing * 15, 8));
                    draw.PathLineTo(At(wing * 11, 12));
                    draw.PathLineTo(At(wing * 7, 8));
                    draw.PathFillConvex(shade);
                    draw.AddLine(At(wing * 11, -11), At(wing * 11, 11), hull, size);
                }
                draw.AddCircleFilled(At(0, 0), 5.4f * size, hull, 20);
                draw.AddCircleFilled(At(0, 0), 3.4f * size, Tint(.08f, .18f, .27f, fade), 16);
                draw.AddLine(At(-2, -2), At(2, 2), light, .8f * size);
            }
            else
            {
                // Narrow nose, four splayed wings and little red engine lights.
                draw.AddQuadFilled(At(0, -14), At(3, 7), At(0, 11), At(-3, 7), hull);
                for (var wing = -1; wing <= 1; wing += 2)
                {
                    draw.AddTriangleFilled(At(wing, -3), At(wing * 12, 5), At(wing * 3, 8), hull);
                    draw.AddTriangleFilled(At(wing * 2, 3), At(wing * 10, -5), At(wing * 3, 8), shade);
                    draw.AddLine(At(wing * 12, -2), At(wing * 12, 10), light, 1.1f * size);
                    draw.AddCircleFilled(At(wing * 5, 9), 3.2f * size, Tint(1, .33f, .45f, fade * .12f), 12);
                    draw.AddCircleFilled(At(wing * 5, 9), 1.3f * size, Tint(1, .53f, .62f, fade), 12);
                }
                draw.AddLine(At(0, -7), At(0, -1), Tint(.28f, .56f, .80f, fade), 1.6f * size);
            }
        }
    }
}
