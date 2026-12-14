using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

// Christmas-only presentation. Set Enabled to false after Christmas to restore the
// regular homepage, blue platform and plain button. No saved settings or timers.
internal static class ChristmasHomepageArt
{
    internal static bool Enabled => true;
    internal const float OnlineCountOffset = 12;

    private static uint Colour(float r, float g, float b, float a = 1) =>
        ImGui.GetColorU32(new Vector4(r, g, b, a));

    internal static void DrawBackdrop(Vector2 top, Vector2 size, float scale, double time)
    {
        if (size.X <= 0 || size.Y <= 0 || scale <= 0) return;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(top, top + size, true);
        try
        {
            // A fixed, small amount of work, derived from ImGui time only while drawn.
            // Paint before the normal homepage so text, controls and the bot stay clear.
            for (var i = 0; i < 28; i++)
            {
                var phase = (time * (.018 + i % 3 * .003) + i * .61803398875) % 1;
                var x = (float)((i * .754877666 + .17) % 1) * size.X
                    + (float)Math.Sin(time * .6 + i * 2.4) * 5 * scale;
                var y = 22 * scale + (float)phase * Math.Max(1, size.Y - 22 * scale);
                var point = top + new Vector2(x, y);
                var fade = MathF.Min(1, MathF.Min((float)phase * 12, (1 - (float)phase) * 12));
                var colour = Colour(.80f, .92f, 1, fade * (i % 4 == 0 ? .68f : .42f));
                if (i % 9 == 0 && (x < size.X * .22f || x > size.X * .78f))
                {
                    var radius = 3.2f * scale;
                    for (var arm = 0; arm < 3; arm++)
                    {
                        var angle = MathF.PI * arm / 3;
                        var axis = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                        draw.AddLine(point - axis * radius, point + axis * radius, colour, .8f * scale);
                        for (var side = -1; side <= 1; side += 2)
                        {
                            var tip = point + axis * (radius * .65f * side);
                            var cross = new Vector2(-axis.Y, axis.X) * radius * .24f;
                            var root = tip - axis * radius * .25f * side;
                            draw.AddLine(tip, root + cross, colour, .65f * scale);
                            draw.AddLine(tip, root - cross, colour, .65f * scale);
                        }
                    }
                }
                else draw.AddCircleFilled(point, (.7f + i % 3 * .25f) * scale, colour, 8);
            }
            DrawLights(top, size.X, scale);
        }
        finally { draw.PopClipRect(); }
    }

    private static void DrawLights(Vector2 top, float width, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        // A hanging cable and visible sockets, with room above the lowered seasonal count.
        var left = top + new Vector2(30, 1) * scale;
        var right = top + new Vector2(width - 30 * scale, scale);
        var span = right.X - left.X;
        draw.AddBezierCubic(left, left + new Vector2(span / 3, 10 * scale),
            right + new Vector2(-span / 3, 10 * scale), right, Colour(.29f, .36f, .45f), 1.25f * scale);
        for (var i = 0; i < 9; i++)
        {
            var t = (i + .5f) / 9;
            var point = Vector2.Lerp(left, right, t) + new Vector2(0, 30 * t * (1 - t) * scale);
            var rgb = (i % 4) switch
            {
                0 => new Vector3(.98f, .31f, .37f),
                1 => new Vector3(1, .77f, .30f),
                2 => new Vector3(.36f, .85f, .50f),
                _ => new Vector3(.38f, .79f, 1),
            };
            draw.AddRectFilled(point - new Vector2(1.8f, .6f) * scale,
                point + new Vector2(1.8f, 3.8f) * scale, Colour(.29f, .37f, .45f), .7f * scale);
            draw.AddLine(point + new Vector2(-1.2f, .2f) * scale,
                point + new Vector2(1.2f, .2f) * scale, Colour(.43f, .51f, .60f), .7f * scale);
            var bulb = point + new Vector2(0, 7.3f * scale);
            for (var glow = 8; glow >= 1; glow--)
                draw.AddCircleFilled(bulb, (3.7f + glow * .9f) * scale, Colour(rgb.X, rgb.Y, rgb.Z, .018f), 24);
            for (var segment = 0; segment < 24; segment++)
            {
                var angle = segment * MathF.Tau / 24;
                draw.PathLineTo(bulb + new Vector2(MathF.Cos(angle) * 3.5f, MathF.Sin(angle) * 4.1f) * scale);
            }
            draw.PathFillConvex(Colour(rgb.X, rgb.Y, rgb.Z));
            draw.AddCircleFilled(bulb + new Vector2(-.25f, -.6f) * scale, 2.4f * scale,
                Colour(1, .98f, .88f, .58f), 20);
            draw.AddCircleFilled(bulb + new Vector2(-.8f, -1.4f) * scale, 1.05f * scale, Colour(1, 1, .96f, .90f), 12);
        }
    }

    internal static void DrawPlatform(Vector2 origin, float scale, Vector4 accent)
    {
        var draw = ImGui.GetWindowDrawList();
        // Retain the original workbench dimensions, glow and thin blue outline.
        for (var layer = 6; layer >= 1; layer--)
        {
            var center = origin + new Vector2(0, 146) * scale;
            for (var step = 0; step < 32; step++)
            {
                var angle = step * MathF.Tau / 32;
                draw.PathLineTo(center + new Vector2(MathF.Cos(angle) * (69 + layer * 6),
                    MathF.Sin(angle) * (3 + layer * 2)) * scale);
            }
            draw.PathFillConvex(ImGui.GetColorU32(accent with { W = .025f }));
        }
        var top = origin + new Vector2(-103, 132) * scale;
        var bottom = origin + new Vector2(103, 146) * scale;
        draw.AddRectFilled(top, bottom, Colour(1, .93f, .81f), 7 * scale);
        for (var x = -12; x < 230; x += 25) DrawCandyStripe(top, scale, x);
        draw.PushClipRect(top + new Vector2(0, 7) * scale, bottom, true);
        try { draw.AddRectFilled(top, bottom, Colour(.25f, .21f, .28f, .12f), 7 * scale); }
        finally { draw.PopClipRect(); }
        draw.AddLine(top + new Vector2(8, 3.5f) * scale,
            new Vector2(bottom.X - 8 * scale, top.Y + 3.5f * scale), Colour(1, .99f, .93f, .25f), scale);
        draw.AddRect(top, bottom, ImGui.GetColorU32(accent with { W = .70f }), 7 * scale);
        DrawSnowRibbon(top + new Vector2(1, 0) * scale, 204 * scale, 6.5f * scale, scale, false);
    }

    // A capsule is convex. Clip each diagonal stripe against its rounded outline,
    // keeping the ends round without painting over the background or glow.
    private static readonly Vector2[] Capsule = CreateCapsule();
    private static Vector2[] CreateCapsule()
    {
        var points = new Vector2[26];
        for (var i = 0; i <= 12; i++)
        {
            var angle = -MathF.PI / 2 + MathF.PI * i / 12;
            points[i] = new Vector2(199, 7) + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 7;
            points[i + 13] = new Vector2(7, 7) - new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 7;
        }
        return points;
    }
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    private static void DrawCandyStripe(Vector2 top, float scale, float x)
    {
        Span<Vector2> polygon = stackalloc Vector2[40];
        Span<Vector2> clipped = stackalloc Vector2[40];
        polygon[0] = new(x, 0); polygon[1] = new(x + 12, 0);
        polygon[2] = new(x, 14); polygon[3] = new(x - 12, 14);
        var count = 4;
        for (var edge = 0; edge < Capsule.Length && count > 0; edge++)
        {
            var a = Capsule[edge]; var direction = Capsule[(edge + 1) % Capsule.Length] - a;
            var length = 0;
            var previous = polygon[count - 1];
            var previousSide = Cross(direction, previous - a);
            for (var i = 0; i < count; i++)
            {
                var point = polygon[i]; var side = Cross(direction, point - a);
                if ((side >= 0) != (previousSide >= 0))
                    clipped[length++] = Vector2.Lerp(previous, point, previousSide / (previousSide - side));
                if (side >= 0) clipped[length++] = point;
                previous = point; previousSide = side;
            }
            clipped[..length].CopyTo(polygon); count = length;
        }
        if (count < 3) return;
        var draw = ImGui.GetWindowDrawList();
        foreach (var point in polygon[..count]) draw.PathLineTo(top + point * scale);
        draw.PathFillConvex(Colour(.86f, .29f, .35f));
    }

    internal static void DrawButtonSnow(Vector2 minimum, Vector2 maximum, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        // Only the top corners are decorated; the label and original hit box stay clear.
        draw.PushClipRect(minimum - new Vector2(3, 12) * scale,
            maximum + new Vector2(2, 0) * scale, true);
        try
        {
            var width = maximum.X - minimum.X;
            DrawSnowRibbon(minimum - new Vector2(1, 0) * scale,
                Math.Min(width * .22f, 61 * scale), 8.5f * scale, scale, true);
            var rightWidth = Math.Min(width * .14f, 38 * scale);
            DrawSnowRibbon(new Vector2(maximum.X - rightWidth - 3 * scale, minimum.Y),
                rightWidth, 4.5f * scale, scale, true);
        }
        finally { draw.PopClipRect(); }
    }

    private static void DrawSnowRibbon(Vector2 start, float width, float height, float scale, bool mound)
    {
        var draw = ImGui.GetWindowDrawList();
        const int steps = 64;
        Span<Vector2> upper = stackalloc Vector2[steps + 1];
        Span<Vector2> lower = stackalloc Vector2[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            // Short elliptical ends give each drift rounded shoulders. Clamp the
            // radicand: a fractional power of sin(pi) could previously produce NaN.
            var left = Math.Clamp(t / .045f, 0, 1);
            var right = Math.Clamp((1 - t) / .045f, 0, 1);
            var edge = MathF.Sqrt(Math.Max(0, left * (2 - left) * right * (2 - right)));
            static float Bump(float value, float center, float spread)
            {
                var distance = (value - center) / spread;
                return MathF.Exp(-distance * distance);
            }
            var crest = mound
                ? .46f + .55f * Bump(t, .23f, .22f) + .20f * Bump(t, .61f, .16f)
                : .42f + .65f * Bump(t, .07f, .09f) + .23f * Bump(t, .22f, .07f)
                    + .12f * Bump(t, .44f, .08f) + .30f * Bump(t, .72f, .09f) + .55f * Bump(t, .93f, .07f);
            var overhang = mound
                ? 1.2f + Math.Min(4.5f, height / scale * .53f) * Bump(t, .065f, .055f) + .8f * Bump(t, .68f, .18f)
                : 1.4f + 2.5f * Bump(t, .045f, .022f) + .9f * Bump(t, .90f, .04f);
            var middle = (mound ? 1.5f : .7f) * scale;
            upper[i] = start + new Vector2(t * width, middle - edge * height * crest);
            lower[i] = start + new Vector2(t * width, middle + edge * overhang * scale);
        }
        var flags = draw.Flags;
        draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            for (var i = 0; i < steps; i++)
            {
                for (var band = 0; band < 3; band++)
                {
                    var from = band / 3f; var to = (band + 1) / 3f;
                    var colour = band switch
                    {
                        0 => Colour(.99f, .995f, 1),
                        1 => Colour(.95f, .98f, 1),
                        _ => Colour(.85f, .93f, .98f),
                    };
                    draw.AddQuadFilled(Vector2.Lerp(upper[i], lower[i], from), Vector2.Lerp(upper[i + 1], lower[i + 1], from),
                        Vector2.Lerp(upper[i + 1], lower[i + 1], to), Vector2.Lerp(upper[i], lower[i], to), colour);
                }
            }
        }
        finally { draw.Flags = flags; }
        foreach (var point in upper) draw.PathLineTo(point);
        draw.PathStroke(Colour(1, .99f, .95f), ImDrawFlags.None, .8f * scale);
        foreach (var point in lower) draw.PathLineTo(point);
        draw.PathStroke(Colour(.69f, .84f, .94f), ImDrawFlags.None, scale);
    }
}
