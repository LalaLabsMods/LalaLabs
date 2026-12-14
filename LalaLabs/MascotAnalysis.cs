using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawAnalysisCards(Vector2 origin, float scale, float time, float phase)
    {
        var draw = ImGui.GetWindowDrawList();
        float Ease(float value) { value = Math.Clamp(value, 0, 1); return value * value * (3 - 2 * value); }
        // A faint queued card waits behind the one being inspected. Both dissolve gently
        // during the handover, avoiding a visible jump at the looping boundary.
        var arrive = Ease(phase / .16f);
        var leave = Ease((phase - .84f) / .16f);
        var alpha = arrive * (1 - leave);
        var bob = MathF.Sin(time * 1.7f) * 2;
        Card(new(119 + (1 - arrive) * 7, 70 + bob), .72f, .28f * alpha, -.035f, time - .7f);
        Card(new(93 + (1 - arrive) * 14 - leave * 12, 66 + bob - leave * 9), 1, alpha, -.10f + MathF.Sin(time * 1.2f) * .025f, time);

        void Card(Vector2 center, float size, float opacity, float angle, float danceTime)
        {
            if (opacity <= .001f) return;
            Vector2 P(float x, float y)
            {
                var local = new Vector2(x, y) * size;
                var rotated = new Vector2(local.X * MathF.Cos(angle) - local.Y * MathF.Sin(angle),
                    local.X * MathF.Sin(angle) + local.Y * MathF.Cos(angle));
                return origin + (center + rotated) * scale;
            }
            uint Colour(float strength = 1) => ImGui.GetColorU32(Accent with { W = opacity * strength });
            void Line(Vector2 a, Vector2 b, float thickness = 2, float strength = 1) =>
                draw.AddLine(P(a.X, a.Y), P(b.X, b.Y), Colour(strength), thickness * size * scale);
            var contour = new List<Vector2>(28);
            foreach (var corner in new[] { new Vector2(14, -22), new Vector2(14, 22), new Vector2(-14, 22), new Vector2(-14, -22) })
            {
                var firstAngle = corner.X > 0 ? corner.Y < 0 ? -MathF.PI / 2 : 0 : corner.Y > 0 ? MathF.PI / 2 : MathF.PI;
                for (var step = 0; step <= 6; step++)
                {
                    var a = firstAngle + step * MathF.PI / 12;
                    contour.Add(P(corner.X + MathF.Cos(a) * 6, corner.Y + MathF.Sin(a) * 6));
                }
            }
            foreach (var point in contour) draw.PathLineTo(point);
            draw.PathFillConvex(ImGui.GetColorU32(ThemeColor(.075f, .18f, .22f, opacity * .92f)));
            foreach (var point in contour) draw.PathLineTo(point);
            draw.PathStroke(Colour(.85f), ImDrawFlags.Closed, 1.2f * size * scale);

            // A small articulated dancer gives each card a recognisable animation preview.
            var sway = MathF.Sin(danceTime * 3.7f);
            var head = new Vector2(sway * 2, -14);
            var shoulder = new Vector2(sway, -6);
            var hip = new Vector2(-sway * 2, 4);
            draw.AddCircleFilled(P(head.X, head.Y), 3.5f * size * scale, Colour());
            Line(head + new Vector2(0, 4), shoulder);
            Line(shoulder, hip, 2.6f);
            foreach (var side in new[] { -1, 1 })
            {
                var elbow = shoulder + new Vector2(side * 7, -2 + side * sway * 3);
                var hand = elbow + new Vector2(side * 3, -6 - side * sway * 2);
                var knee = hip + new Vector2(side * 6, 7 + side * sway * 2);
                var foot = knee + new Vector2(side * 4, 5 - side * sway * 2);
                Line(shoulder, elbow); Line(elbow, hand);
                Line(hip, knee); Line(knee, foot);
                draw.AddCircleFilled(P(hand.X, hand.Y), 1.5f * size * scale, Colour());
            }
            Line(new(-12, 21), new(7, 21), 2.5f, .65f);
            Line(new(-12, 25), new(0, 25), 2, .4f);
        }
    }
}
