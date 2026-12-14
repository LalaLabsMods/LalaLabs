using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawConversionMachine(Vector2 origin, float scale, float time, bool reverse)
    {
        var draw = ImGui.GetWindowDrawList();
        var phase = time % 5.2f / 5.2f;
        float Ease(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        uint Colour(float opacity = 1) => ImGui.GetColorU32(Accent with { W = opacity });
        var arrive = Ease(phase / .1f);
        var leave = Ease((phase - .9f) / .1f);
        var travel = Ease((phase - .05f) / .9f);
        if (reverse) travel = 1 - travel;
        var cardCenter = new Vector2(-112 + 224 * travel, 70 - 116 * MathF.Sin(travel * MathF.PI));
        var transform = Ease((cardCenter.X + 18) / 36);
        var pulse = MathF.Sin(transform * MathF.PI);
        // One card follows a continuous arch over the bot and shrinks while crossing
        // the gate. The larger headroom keeps the path clear of equipped hats.
        Card(cardCenter, -.15f + travel * .30f, arrive * (1 - leave), transform,
            reverse ? cardCenter.X < -24 : cardCenter.X > 24, 1.2f - transform * .55f);
        var center = new Vector2(0, -46);
        var half = new Vector2(27 - pulse * 2, 32 - pulse * 3);
        for (var side = -1; side <= 1; side += 2)
        for (var vertical = -1; vertical <= 1; vertical += 2)
        {
            var corner = center + new Vector2(side * half.X, vertical * half.Y);
            var a = corner - new Vector2(side * 6, 0);
            var b = corner - new Vector2(0, vertical * 6);
            foreach (var glow in new[] { true, false })
            {
                var color = Colour(glow ? .09f + pulse * .06f : .65f + pulse * .35f);
                var thickness = (glow ? 6 : 2) * scale;
                draw.AddLine(At(a.X, a.Y), At(corner.X, corner.Y), color, thickness);
                draw.AddLine(At(corner.X, corner.Y), At(b.X, b.Y), color, thickness);
            }
        }
        for (var sparkle = 0; sparkle < 2; sparkle++)
        {
            var position = At(sparkle == 0 ? -38 : 38, sparkle == 0 ? -62 : -28);
            var radius = (2 + pulse * 1.5f) * scale;
            var color = Colour(.25f + pulse * .65f);
            draw.AddQuadFilled(position - new Vector2(0, radius * 1.4f), position + new Vector2(radius * .65f, 0),
                position + new Vector2(0, radius * 1.4f), position - new Vector2(radius * .65f, 0), color);
        }

        void Card(Vector2 center, float angle, float opacity, float small, bool complete, float cardScale)
        {
            if (opacity <= .001f) return;
            Vector2 P(float x, float y) => At(center.X + (x * MathF.Cos(angle) - y * MathF.Sin(angle)) * cardScale,
                center.Y + (x * MathF.Sin(angle) + y * MathF.Cos(angle)) * cardScale);
            // Rounded, lightly tilted holographic cards, matching the analysing animation.
            Span<Vector2> contour = stackalloc Vector2[28];
            for (var corner = 0; corner < 4; corner++)
            {
                var cornerCenter = corner switch { 0 => new Vector2(12, -20), 1 => new(12, 20), 2 => new(-12, 20), _ => new(-12, -20) };
                for (var step = 0; step <= 6; step++)
                {
                    var a = -MathF.PI / 2 + corner * MathF.PI / 2 + step * MathF.PI / 12;
                    contour[corner * 7 + step] = P(cornerCenter.X + MathF.Cos(a) * 5, cornerCenter.Y + MathF.Sin(a) * 5);
                }
            }
            foreach (var point in contour) draw.PathLineTo(point);
            draw.PathFillConvex(ImGui.GetColorU32(ThemeColor(.075f, .18f, .22f, opacity * .9f)));
            foreach (var point in contour) draw.PathLineTo(point);
            draw.PathStroke(Colour(opacity * .75f), ImDrawFlags.Closed, scale * cardScale);
            Figure(P, small, opacity, cardScale);
            if (!complete) return;
            var check = P(14, -23);
            draw.AddCircleFilled(check, 6 * scale, ImGui.GetColorU32(ThemeColor(.08f, .24f, .20f, opacity)));
            var success = ImGui.GetColorU32(new Vector4(.54f, .94f, .73f, opacity));
            draw.AddCircle(check, 6 * scale, success, 20, scale);
            draw.AddLine(check + new Vector2(-3, 0) * scale, check + new Vector2(-.5f, 2.5f) * scale, success, 1.7f * scale);
            draw.AddLine(check + new Vector2(-.5f, 2.5f) * scale, check + new Vector2(3.5f, -2.5f) * scale, success, 1.7f * scale);
        }

        void Figure(Func<float, float, Vector2> point, float small, float opacity, float size)
        {
            var sway = MathF.Sin(time * 3.8f);
            var bodyScale = 1 - small * .43f;
            Vector2 P(float x, float y) => point(x * bodyScale, y * bodyScale + small * 5);
            void Line(Vector2 a, Vector2 b, float width = 2) =>
                draw.AddLine(P(a.X, a.Y), P(b.X, b.Y), Colour(opacity), width * size * scale);
            var head = new Vector2(sway * 1.5f, -14);
            var shoulder = new Vector2(sway, -6);
            var hip = new Vector2(-sway, 4);
            draw.AddCircleFilled(P(head.X, head.Y), (3.5f + small * 1.5f) * size * scale, Colour(opacity));
            Line(head + new Vector2(0, 3), shoulder);
            Line(shoulder, hip, 2.8f);
            foreach (var side in new[] { -1, 1 })
            {
                var elbow = shoulder + new Vector2(side * 6, side * sway * 3);
                var hand = elbow + new Vector2(side * 3, -7);
                var knee = hip + new Vector2(side * 5, 7 + side * sway * 2);
                var foot = knee + new Vector2(side * 4, 5 - side * sway * 2);
                Line(shoulder, elbow); Line(elbow, hand);
                Line(hip, knee); Line(knee, foot);
            }
        }
    }
}
