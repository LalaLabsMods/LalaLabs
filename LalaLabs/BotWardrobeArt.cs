using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    // Equipment uses the same local coordinates as the chassis. Shared rendering
    // keeps the homepage, mini bot, slot previews and picker thumbnails identical.
    private readonly struct BotWardrobeCanvas(Vector2 origin, float scale, int colour)
    {
        internal Vector2 P(float x, float y) => origin + new Vector2(x, y) * scale;
        internal uint C(float r, float g, float b, float alpha = 1) => ImGui.GetColorU32(
            BotEquipmentPalette.Tint(new(r, g, b, alpha), colour));
        internal void Rect(float x1, float y1, float x2, float y2, uint fill, float radius = 3) =>
            ImGui.GetWindowDrawList().AddRectFilled(P(x1, y1), P(x2, y2), fill, radius * scale);
        internal void Circle(float x, float y, float radius, uint fill) =>
            ImGui.GetWindowDrawList().AddCircleFilled(P(x, y), radius * scale, fill, 24);
        internal void Line(float x, float y, float x2, float y2, uint fill, float thickness = 1) =>
            ImGui.GetWindowDrawList().AddLine(P(x, y), P(x2, y2), fill, thickness * scale);
        internal void Curve(Vector2 start, Vector2 control1, Vector2 control2, Vector2 end, uint fill, float thickness = 1) =>
            ImGui.GetWindowDrawList().AddBezierCubic(P(start.X, start.Y), P(control1.X, control1.Y), P(control2.X, control2.Y), P(end.X, end.Y), fill, thickness * scale);
        internal void Fill(uint fill, Vector2 start, params (Vector2 A, Vector2 B, Vector2 End)[] curves)
        {
            var draw = ImGui.GetWindowDrawList();
            var shape = Geometry(start, curves);
            var points = shape.Points; var triangles = shape.Triangles;
            var flags = draw.Flags;
            draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
            try
            {
                foreach (var (a, b, c) in triangles)
                    draw.AddTriangleFilled(P(points[a].X, points[a].Y), P(points[b].X, points[b].Y), P(points[c].X, points[c].Y), fill);
            }
            finally { draw.Flags = flags; }
            foreach (var point in points) draw.PathLineTo(P(point.X, point.Y));
            draw.PathStroke(fill, ImDrawFlags.Closed, .7f * scale);


        }
        private sealed record Shape(Vector2 Start, (Vector2 A, Vector2 B, Vector2 End)[] Curves, List<Vector2> Points, List<(int A, int B, int C)> Triangles);
        private static readonly Dictionary<ulong, List<Shape>> geometry = new();
        private static Shape Geometry(Vector2 start, (Vector2 A, Vector2 B, Vector2 End)[] curves)
        {
            ulong key = 14695981039346656037;
            void Add(Vector2 v) { key = (key ^ (uint)BitConverter.SingleToInt32Bits(v.X)) * 1099511628211; key = (key ^ (uint)BitConverter.SingleToInt32Bits(v.Y)) * 1099511628211; }
            Add(start); foreach (var c in curves) { Add(c.A); Add(c.B); Add(c.End); }
            if (geometry.TryGetValue(key, out var bucket))
                foreach (var cached in bucket) if (cached.Start == start && cached.Curves.AsSpan().SequenceEqual(curves)) return cached;
            var initial = start;
            var points = new List<Vector2> { start };
            foreach (var (a, b, end) in curves)
            {
                for (var step = 1; step <= 8; step++)
                {
                    var t = step / 8f; var u = 1 - t;
                    points.Add(u * u * u * start + 3 * u * u * t * a + 3 * u * t * t * b + t * t * t * end);
                }
                start = end;
            }
            if (Vector2.DistanceSquared(points[0], points[^1]) < .00001f) points.RemoveAt(points.Count - 1);
            // Straight Bezier edges contain redundant collinear samples. Remove
            // them so the last ears cannot collapse into a zero-area polygon.
            for (var i = points.Count - 1; i >= 0 && points.Count > 3; i--)
            {
                var previous = points[(i + points.Count - 1) % points.Count];
                var next = points[(i + 1) % points.Count];
                if (Math.Abs(Cross(points[i] - previous, next - points[i])) <= .000001f
                    && Vector2.Dot(points[i] - previous, points[i] - next) <= .000001f)
                    points.RemoveAt(i);
            }
            var area = 0f;
            for (var i = 0; i < points.Count; i++) area += Cross(points[i], points[(i + 1) % points.Count]);
            if (area < 0) points.Reverse();
            var remaining = Enumerable.Range(0, points.Count).ToList();
            var triangles = new List<(int A, int B, int C)>();
            // Ear clipping handles the folded cap, curved horns and scalloped cape
            // correctly; a convex fill would cut across their inward curves.
            while (remaining.Count > 3)
            {
                var found = false;
                for (var i = 0; i < remaining.Count; i++)
                {
                    var a = remaining[(i + remaining.Count - 1) % remaining.Count];
                    var b = remaining[i]; var c = remaining[(i + 1) % remaining.Count];
                    if (Cross(points[b] - points[a], points[c] - points[b]) <= .000001f) continue;
                    var occupied = remaining.Any(index => index != a && index != b && index != c
                        && Cross(points[b] - points[a], points[index] - points[a]) > .000001f
                        && Cross(points[c] - points[b], points[index] - points[b]) > .000001f
                        && Cross(points[a] - points[c], points[index] - points[c]) > .000001f);
                    if (occupied) continue;
                    triangles.Add((a, b, c)); remaining.RemoveAt(i); found = true; break;
                }
                if (!found) break;
            }
            if (remaining.Count == 3) triangles.Add((remaining[0], remaining[1], remaining[2]));

            var result = new Shape(initial, curves.ToArray(), points, triangles);
            if (geometry.Count >= 512) geometry.Clear();
            if (!geometry.TryGetValue(key, out bucket)) geometry[key] = bucket = new();
            bucket.Add(result); return result;
            static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        }
        internal void Oval(float x, float y, float rx, float ry, uint stroke, float thickness)
        {
            var draw = ImGui.GetWindowDrawList();
            for (var point = 0; point < 40; point++)
            {
                var angle = point * MathF.Tau / 40;
                draw.PathLineTo(P(x + MathF.Cos(angle) * rx, y + MathF.Sin(angle) * ry));
            }
            draw.PathStroke(stroke, ImDrawFlags.Closed, thickness * scale);
        }
    }

    private void DrawBotNewHat(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.HatColour);
        switch (appearance.Hat)
        {
            case BotHat.SleepCap:
                art.Fill(art.C(.54f, .44f, .73f), new(-36, 34),
                    (new(-20, 14), new(-1, -6), new(15, -4)),
                    (new(28, -4), new(32, 16), new(29, 34)),
                    (new(12, 36), new(-14, 35), new(-36, 34)));
                art.Fill(art.C(.69f, .58f, .87f), new(-33, 31),
                    (new(-18, 14), new(-1, -3), new(14, -2)),
                    (new(24, -1), new(27, 17), new(26, 31)),
                    (new(8, 33), new(-13, 33), new(-33, 31)));
                art.Fill(art.C(.69f, .58f, .87f), new(14, -3),
                    (new(29, -2), new(39, 8), new(40, 21)),
                    (new(31, 21), new(28, 14), new(18, 8)),
                    (new(17, 5), new(15, 1), new(14, -3)));
                art.Curve(new(19, 6), new(24, 11), new(28, 17), new(29, 28), art.C(.49f, .39f, .68f), 1.4f);
                art.Rect(-41, 30, 33, 42, art.C(.49f, .39f, .68f), 6);
                art.Rect(-40, 31, 32, 40, art.C(.85f, .77f, .98f), 5);
                art.Curve(new(-35, 34), new(-11, 32), new(11, 33), new(27, 35), art.C(.96f, .90f, 1), 1.2f);
                art.Circle(41, 23, 7.5f, art.C(.48f, .38f, .66f));
                art.Circle(41, 22, 6.5f, art.C(.86f, .77f, 1));
                art.Curve(new(37, 20), new(38, 17), new(42, 17), new(44, 19), art.C(.98f, .94f, 1), 1.3f);
                break;
            case BotHat.FrogHat:
                art.Fill(art.C(.36f, .64f, .42f), new(-41, 41),
                    (new(-43, 13), new(43, 13), new(41, 41)),
                    (new(17, 37), new(-17, 37), new(-41, 41)));
                foreach (var side in new[] { -1, 1 })
                {
                    art.Circle(side * 27, 16, 12, art.C(.36f, .64f, .42f));
                    art.Circle(side * 27, 15, 10.5f, art.C(.64f, .90f, .55f));
                    art.Circle(side * 27, 14, 6.5f, art.C(.88f, 1, .83f));
                    art.Circle(side * 27 + 1, 14, 4.5f, ImGui.GetColorU32(new Vector4(.08f, .16f, .14f, 1)));
                    art.Circle(side * 27 - 1, 12.5f, 1.5f, ImGui.GetColorU32(Vector4.One));
                }
                art.Fill(art.C(.64f, .90f, .55f), new(-39, 39),
                    (new(-41, 20), new(41, 20), new(39, 39)),
                    (new(16, 35), new(-16, 35), new(-39, 39)));
                art.Curve(new(-36, 38), new(-16, 34), new(16, 34), new(36, 38), art.C(.84f, 1, .73f), 2);
                break;
            case BotHat.Halo:
                art.Oval(0, 10, 24, 5.5f, art.C(1, .83f, .43f, .12f), 9);
                art.Oval(0, 10, 24, 5.5f, art.C(.81f, .62f, .27f), 3.8f);
                art.Oval(0, 9.5f, 24, 5.5f, art.C(1, .93f, .63f), 2.3f);
                break;
        }
    }

    private void DrawBotLittleHorns(Vector2 origin, float scale, int colour)
    {
        // Draw before the head: the frame conceals both roots cleanly.
        foreach (var side in new[] { -1, 1 })
        {
            var art = new BotWardrobeCanvas(origin, scale, colour);
            Vector2 V(float x, float y) => new(side * x, y);
            var fill = art.C(.67f, .51f, .85f);
            art.Fill(art.C(.42f, .34f, .60f), V(25, 39),
                (V(44, 42), V(47, 23), V(34, 11)),
                (V(34, 22), V(32, 25), V(24, 27)),
                (V(20, 31), V(22, 36), V(25, 39)));
            art.Fill(fill, V(27, 37),
                (V(42, 39), V(44, 24), V(35, 15)),
                (V(35, 25), V(31, 28), V(25, 29)),
                (V(23, 32), V(25, 35), V(27, 37)));
            art.Curve(V(35, 16), V(42, 25), V(39, 33), V(32, 35), art.C(.89f, .77f, 1), 1.4f);
        }
    }

    private void DrawBotCapeletBack(Vector2 origin, float scale, int colour)
    {
        var art = new BotWardrobeCanvas(origin, scale, colour);
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 V(float x, float y) => new(side * x, y);
            art.Fill(art.C(.48f, .37f, .67f), V(0, 100),
                (V(15, 97), V(28, 96), V(32, 102)),
                (V(35, 107), V(38, 110), V(43, 112)),
                (V(41, 118), V(34, 119), V(30, 116)),
                (V(23, 124), V(14, 123), V(8, 116)),
                (V(4, 110), V(1, 104), V(0, 100)));
            art.Fill(art.C(.75f, .60f, .92f), V(0, 100),
                (V(14, 99), V(26, 98), V(30, 103)),
                (V(33, 108), V(36, 111), V(41, 112)),
                (V(38, 117), V(33, 117), V(29, 114)),
                (V(23, 121), V(15, 121), V(10, 115)),
                (V(5, 108), V(1, 103), V(0, 100)));
            art.Curve(V(12, 101), V(20, 100), V(27, 101), V(30, 106), art.C(.90f, .79f, 1), 1.3f);
        }
    }

    private void DrawBotNewAccessory(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.AccessoryColour);
        switch (appearance.Accessory)
        {
            case BotAccessory.Neckerchief:
                art.Fill(art.C(.68f, .33f, .34f), new(-25, 99),
                    (new(-12, 102), new(12, 102), new(25, 99)),
                    (new(17, 108), new(7, 111), new(0, 115)),
                    (new(-8, 111), new(-19, 107), new(-25, 99)));
                art.Fill(art.C(.98f, .55f, .51f), new(-24, 99),
                    (new(-11, 102), new(12, 102), new(24, 99)),
                    (new(15, 106), new(7, 109), new(0, 113)),
                    (new(-8, 109), new(-19, 105), new(-24, 99)));
                art.Curve(new(-20, 101), new(-10, 104), new(9, 104), new(20, 101), art.C(1, .75f, .68f), 1.3f);
                art.Fill(art.C(.98f, .55f, .51f), new(23, 100),
                    (new(29, 95), new(37, 98), new(37, 102)),
                    (new(33, 105), new(28, 104), new(23, 102)));
                art.Fill(art.C(.98f, .55f, .51f), new(25, 102),
                    (new(32, 102), new(35, 107), new(35, 112)),
                    (new(29, 112), new(26, 108), new(25, 102)));
                art.Circle(25, 102, 3, art.C(.80f, .38f, .39f));
                break;
            case BotAccessory.MessengerBag:
                art.Curve(new(-24, 100), new(-6, 105), new(6, 112), new(28, 116), art.C(.40f, .30f, .22f), 6);
                art.Curve(new(-24, 99), new(-6, 104), new(6, 111), new(28, 115), art.C(.85f, .66f, .43f), 4);
                art.Curve(new(-23, 98), new(-6, 103), new(6, 110), new(27, 114), art.C(1, .84f, .58f), 1);
                art.Rect(17, 106, 44, 125, art.C(.42f, .31f, .23f), 5);
                art.Rect(18, 107, 43, 124, art.C(.76f, .55f, .34f), 4);
                art.Rect(17, 105, 44, 116, art.C(.48f, .34f, .23f), 4);
                art.Rect(18, 105, 43, 114, art.C(.89f, .70f, .46f), 4);
                art.Line(21, 107, 39, 107, art.C(1, .85f, .61f));
                art.Rect(28, 111, 33, 117, art.C(.41f, .30f, .22f), 1.5f);
                art.Rect(29, 111, 32, 115, art.C(1, .88f, .59f), 1);
                break;
            case BotAccessory.HeartBadge:
            {
                // Two convex halves meet without an internal antialias seam.
                var draw = ImGui.GetWindowDrawList();
                var flags = draw.Flags; draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                try
                {
                    foreach (var side in new[] { -1, 1 })
                    {
                        art.Fill(art.C(.72f, .34f, .56f), new(0, 120),
                            (new(side * 4, 117), new(side * 12, 111), new(side * 10, 106)),
                            (new(side * 8, 101), new(side * 2, 102), new(0, 106)));
                        art.Fill(art.C(1, .62f, .82f), new(0, 118.5f),
                            (new(side * 4, 115), new(side * 10, 111), new(side * 8.5f, 107)),
                            (new(side * 7, 103), new(side * 2, 104), new(0, 108)));
                    }
                }
                finally { draw.Flags = flags; }
                art.Curve(new(-6, 108), new(-5, 105), new(-2, 105), new(-1, 107), art.C(1, .89f, .97f), 1.5f);
                break;
            }
            case BotAccessory.SafetyVest:
                foreach (var side in new[] { -1, 1 })
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(art.C(.69f, .49f, .18f), V(4, 100),
                        (V(12, 99), V(21, 100), V(24, 104)),
                        (V(29, 109), V(31, 115), V(29, 122)),
                        (V(21, 125), V(10, 124), V(4, 124)),
                        (V(4, 117), V(4, 107), V(4, 100)));
                    art.Fill(art.C(1, .81f, .28f), V(5, 100),
                        (V(12, 100), V(20, 101), V(23, 105)),
                        (V(27, 110), V(29, 115), V(27, 121)),
                        (V(21, 123), V(12, 122), V(5, 122)),
                        (V(5, 115), V(5, 106), V(5, 100)));
                    // Bright reflective strips are neutral so they stay readable with every dye.
                    var reflective = ImGui.GetColorU32(new Vector4(.88f, .96f, 1, 1));
                    art.Line(side * 6, 111, side * 26, 111, reflective, 3);
                    art.Line(side * 6, 118, side * 27, 118, reflective, 3);
                }
                break;
            case BotAccessory.Capelet:
                foreach (var side in new[] { -1, 1 })
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(art.C(.49f, .37f, .68f), V(3, 101),
                        (V(12, 100), V(22, 99), V(25, 101)),
                        (V(27, 105), V(30, 108), V(34, 111)),
                        (V(29, 116), V(21, 115), V(17, 112)),
                        (V(12, 114), V(6, 109), V(3, 101)));
                    art.Fill(art.C(.75f, .60f, .92f), V(4, 101),
                        (V(13, 101), V(21, 100), V(24, 102)),
                        (V(26, 106), V(29, 109), V(32, 111)),
                        (V(28, 114), V(21, 113), V(17, 110)),
                        (V(12, 112), V(7, 108), V(4, 101)));
                }
                art.Curve(new(-23, 100), new(-12, 104), new(12, 104), new(23, 100), art.C(.49f, .37f, .68f), 3);
                art.Curve(new(-22, 100), new(-11, 103), new(11, 103), new(22, 100), art.C(.88f, .76f, 1), 1);
                // The gold clasp remains gold when the fabric is recoloured.
                art.Circle(0, 102, 4.5f, ImGui.GetColorU32(new Vector4(.68f, .49f, .20f, 1)));
                art.Circle(0, 101.5f, 3.5f, ImGui.GetColorU32(new Vector4(1, .82f, .39f, 1)));
                art.Circle(-.8f, 100.5f, 1, ImGui.GetColorU32(new Vector4(1, .96f, .75f, 1)));
                break;
        }
    }
}
