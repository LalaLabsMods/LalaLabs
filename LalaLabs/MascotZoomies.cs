using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawZoomiesMotion(ImDrawListPtr draw, int vertexStart, Vector2 origin, float scale, float hover, float time)
    {
        // Leave enough clearance for every hat and accessory to disappear before
        // changing direction. The current clip is the mini box or homepage viewport.
        var left = (draw.GetClipRectMin().X - origin.X) / scale - 150;
        var right = (draw.GetClipRectMax().X - origin.X) / scale + 150;
        float x, direction, energy;
        static float Smooth(float value) => value * value * (3 - 2 * value);
        if (time < .3f)
        {
            var windup = Smooth(Math.Clamp(time / .3f, 0, 1));
            x = -8 * windup;
            direction = 1;
            energy = windup * .6f;
        }
        else if (time < 1.0f)
        {
            var travel = (time - .3f) / .7f;
            x = -8 + (right + 8) * travel * travel;
            direction = 1;
            energy = 1;
        }
        else if (time < 1.25f)
        {
            x = right;
            direction = -1;
            energy = 1;
        }
        else if (time < 2.45f)
        {
            x = right + (left - right) * ((time - 1.25f) / 1.2f);
            direction = -1;
            energy = 1;
        }
        else if (time < 2.7f)
        {
            x = left;
            direction = 1;
            energy = 1;
        }
        else
        {
            var travel = Math.Clamp((time - 2.7f) / .95f, 0, 1);
            x = left * (1 - travel) * (1 - travel);
            direction = 1;
            energy = 1 - Smooth(travel);
        }

        var bob = MathF.Sin(time * 36) * 2.2f * energy;
        // Positive rotation tilts the head backwards when travelling to the right.
        var angle = direction * .28f * energy;
        var cosine = MathF.Cos(angle);
        var sine = MathF.Sin(angle);
        var pivot = origin + new Vector2(0, 111 + hover) * scale;
        var translation = new Vector2(x, bob) * scale;
        var vertexEnd = draw.VtxBuffer.Size;
        for (var index = vertexStart; index < vertexEnd; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var offset = vertex.Pos - pivot;
            vertex.Pos = pivot + translation + new Vector2(offset.X * cosine - offset.Y * sine,
                offset.X * sine + offset.Y * cosine);
            draw.VtxBuffer[index] = vertex;
        }

        if (time < .3f || energy < .02f) return;
        // A handful of tapered streaks: no particles, timers or per-frame allocations.
        for (var line = 0; line < 5; line++)
        {
            var flutter = (time * 7 + line * .23f) % 1;
            var rear = origin + new Vector2(x - direction * (57 + flutter * 13), 46 + line * 15 + hover + bob) * scale;
            var tail = rear - new Vector2(direction * (15 + (line % 3) * 9), 0) * scale;
            draw.AddLine(tail, rear, ImGui.GetColorU32(Accent with { W = energy * (.22f + .25f * (1 - flutter)) }),
                (line % 2 == 0 ? 1.7f : 1.1f) * scale);
        }
    }
}
