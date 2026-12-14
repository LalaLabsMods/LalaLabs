using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawBotExtraAccessory(Vector2 origin, float scale, BotAppearance appearance)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 P(float x, float y) => origin + new Vector2(x, y) * scale;
        uint C(float r, float g, float b) => ImGui.GetColorU32(
            BotEquipmentPalette.Tint(new Vector4(r, g, b, 1), appearance.AccessoryColour));
        var edge = C(.21f, .31f, .40f);
        var pink = C(.94f, .51f, .66f);
        var lightPink = C(1, .73f, .81f);
        var pale = C(.76f, .91f, 1);
        var blue = C(.47f, .75f, .92f);
        var gold = C(1, .79f, .36f);
        void Circle(float x, float y, float radius, uint colour) => draw.AddCircleFilled(P(x, y), radius * scale, colour);
        void Line(float x, float y, float x2, float y2, uint colour, float thickness = 1.4f) =>
            draw.AddLine(P(x, y), P(x2, y2), colour, thickness * scale);
        void Shape(uint colour, params Vector2[] points)
        {
            var area = 0f;
            for (var i = 0; i < points.Length; i++)
            {
                var next = points[(i + 1) % points.Length];
                area += points[i].X * next.Y - next.X * points[i].Y;
            }
            if (area < 0) Array.Reverse(points);
            foreach (var p in points) draw.PathLineTo(P(p.X, p.Y));
            draw.PathFillConvex(colour);
        }
        void Heart(float x, float y)
        {
            Circle(x - 2.3f, y, 3.3f, pink);
            Circle(x + 2.3f, y, 3.3f, pink);
            Shape(pink, new(x - 5.2f, y + 1), new(x + 5.2f, y + 1), new(x, y + 6));
        }
        void Oval(float x, float y, float rx, float ry, uint colour)
        {
            var points = new Vector2[32];
            for (var i = 0; i < points.Length; i++)
            {
                var a = i * MathF.Tau / points.Length;
                points[i] = new(x + MathF.Cos(a) * rx, y + MathF.Sin(a) * ry);
            }
            Shape(colour, points);
        }
        switch (appearance.Accessory)
        {
            case BotAccessory.CheekPlaster:
            {
                // Draw a rounded strip with a raised pad, then tilt the whole piece
                // together so its details stay crisp at preview and mini-bot sizes.
                var firstVertex = draw.VtxBuffer.Size;
                draw.AddRectFilled(P(14, 74.5f), P(32, 81.5f), C(.85f, .58f, .35f), 3.5f * scale);
                draw.AddRectFilled(P(14, 74.5f), P(32, 80.8f), C(1, .79f, .56f), 3.2f * scale);
                draw.AddRectFilled(P(19.5f, 75.2f), P(26.5f, 80.8f), C(.95f, .70f, .45f), 1.2f * scale);
                draw.AddRectFilled(P(19.7f, 75.2f), P(26.3f, 80), C(1, .88f, .70f), scale);
                foreach (var x in new[] { 17f, 29f })
                foreach (var y in new[] { 76.8f, 79f })
                    Circle(x, y, .55f, C(.88f, .57f, .32f));
                var pivot = P(23, 78);
                const float angle = -25 * MathF.PI / 180;
                var cosine = MathF.Cos(angle);
                var sine = MathF.Sin(angle);
                for (var i = firstVertex; i < draw.VtxBuffer.Size; i++)
                {
                    var vertex = draw.VtxBuffer[i];
                    var offset = vertex.Pos - pivot;
                    vertex.Pos = pivot + new Vector2(offset.X * cosine - offset.Y * sine, offset.X * sine + offset.Y * cosine);
                    draw.VtxBuffer[i] = vertex;
                }
                break;
            }
            case BotAccessory.Necktie:
                Shape(edge, new(-5, 99), new(5, 99), new(3, 106), new(-3, 106));
                Shape(pink, new(-4, 100), new(4, 100), new(2, 105), new(-2, 105));
                Shape(edge, new(-2, 105), new(2, 105), new(7, 117), new(0, 123), new(-7, 117));
                Shape(pink, new(-1.5f, 106), new(1.5f, 106), new(5.5f, 117), new(0, 121), new(-5.5f, 117));
                Line(-1, 108, -3, 116, lightPink);
                break;
            case BotAccessory.Bandana:
                // A broad folded fabric panel instead of a narrow collar-like stroke.
                draw.AddBezierCubic(P(-26, 100), P(-14, 106), P(13, 106), P(26, 100), edge, 9 * scale);
                draw.AddBezierCubic(P(-25, 100), P(-14, 105), P(13, 105), P(25, 100), C(.49f, .86f, .70f), 8 * scale);
                draw.AddBezierCubic(P(-24, 98), P(-12, 101), P(12, 101), P(24, 98), C(.76f, 1, .84f), 2 * scale);
                draw.AddBezierCubic(P(-19, 104), P(-7, 107), P(10, 107), P(20, 103), C(.36f, .70f, .56f), scale);
                Oval(34, 102, 7.5f, 3.2f, C(.49f, .86f, .70f));
                draw.AddBezierCubic(P(29, 105), P(31, 110), P(36, 111), P(36, 114), C(.49f, .86f, .70f), 5 * scale);
                Line(31, 102, 38, 101, C(.76f, 1, .84f), 1);
                Circle(27, 103, 3, C(.36f, .70f, .56f));
                Circle(26.5f, 102.5f, 2, C(.76f, 1, .84f));
                break;
            case BotAccessory.LabCoat:
                foreach (var side in new[] { -1, 1 })
                {
                    // Rounded side panels wrap the existing chassis; the centre stays open.
                    Oval(side * 21, 112, 10, 11.5f, edge);
                    Oval(side * 21, 112, 8.8f, 10.5f, pale);
                    Shape(pale, new(side * 10, 101), new(side * 21, 102), new(side * 22, 122), new(side * 13, 122));
                    Shape(C(.91f, .97f, 1), new(side * 11, 101), new(side * 18, 103), new(side * 14, 108));
                    Line(side * 11, 102, side * 17, 107, blue, 1);
                    Line(side * 17, 107, side * 14, 110, blue, 1);
                    Line(side * 14, 110, side * 21, 121, blue, 1);
                }
                break;
            case BotAccessory.Medal:
                Line(-21, 99, 0, 109, edge, 6); Line(21, 99, 0, 109, edge, 6);
                Line(-20, 99, 0, 108, pink, 4); Line(20, 99, 0, 108, pink, 4);
                Line(0, 109, 0, 114, gold, 2);
                var medalPoints = new Vector2[10];
                for (var i = 0; i < medalPoints.Length; i++)
                {
                    var angle = -MathF.PI / 2 + i * MathF.PI / 5;
                    var radius = i % 2 == 0 ? 8.5f : 4.2f;
                    medalPoints[i] = P(MathF.Cos(angle) * radius, 120 + MathF.Sin(angle) * radius);
                }
                // One star contour with a seamless fill, suspended below the ribbon.
                var starFlags = draw.Flags;
                draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                try
                {
                    for (var i = 0; i < medalPoints.Length; i++)
                        draw.AddTriangleFilled(P(0, 120), medalPoints[i], medalPoints[(i + 1) % medalPoints.Length], gold);
                }
                finally { draw.Flags = starFlags; }
                foreach (var point in medalPoints) draw.PathLineTo(point);
                draw.PathStroke(C(.78f, .57f, .23f), ImDrawFlags.Closed, .8f * scale);
                Line(-2, 119, 0, 115, C(1, .94f, .69f));
                break;
            case BotAccessory.PocketFlower:
                Line(19, 111, 16, 120, C(.49f, .81f, .61f), 2);
                Shape(C(.49f, .81f, .61f), new(18, 117), new(26, 114), new(23, 120));
                for (var i = 0; i < 5; i++)
                {
                    var a = i * MathF.Tau / 5;
                    Circle(22 + MathF.Cos(a) * 5, 108 + MathF.Sin(a) * 5, 4, pink);
                }
                Circle(22, 108, 3, gold);
                break;
            case BotAccessory.HeartCheeks:
                Heart(-25, 79); Heart(25, 79);
                break;
            case BotAccessory.Freckles:
                foreach (var side in new[] { -1, 1 })
                {
                    Circle(side * 20, 79, 1.5f, gold);
                    Circle(side * 26, 77, 1.5f, gold);
                    Circle(side * 29, 81, 1.5f, gold);
                }
                break;
            case BotAccessory.Moustache:
                foreach (var side in new[] { -1, 1 })
                {
                    // Filled rounded lobes and curled tips, rather than a thin zigzag line.
                    Oval(side * 7, 82, 7, 3.8f, blue);
                    draw.AddBezierCubic(P(side * 5, 82), P(side * 12, 88), P(side * 20, 85), P(side * 17, 79), blue, 4 * scale);
                    draw.AddBezierCubic(P(side * 3, 80), P(side * 7, 78), P(side * 12, 85), P(side * 17, 81), pale, 1.7f * scale);
                }
                break;
            case BotAccessory.Monocle:
                draw.AddCircle(P(17, 65), 14 * scale, edge, 32, 4 * scale);
                draw.AddCircle(P(17, 65), 13.5f * scale, gold, 32, 2 * scale);
                Line(10, 68, 19, 57, pale, 1.5f);
                Line(14, 71, 23, 60, blue, 1);
                // Larger, separated links hang alongside the frame and below the lens.
                draw.AddBezierCubic(P(29, 67), P(39, 69), P(36, 81), P(37, 84), gold, 1.5f * scale);
                for (var i = 0; i < 7; i++)
                    draw.AddCircle(P(37 + MathF.Sin(i * .34f) * 1.5f, 83 + i * 3.6f), 2 * scale, gold, 12, 1.1f * scale);
                Circle(38, 108, 2.5f, gold);
                break;
            case BotAccessory.DogCollar:
                draw.AddBezierCubic(P(-25, 99), P(-13, 104), P(13, 104), P(25, 99), edge, 9 * scale);
                draw.AddBezierCubic(P(-24, 99), P(-13, 103), P(13, 103), P(24, 99), pink, 6 * scale);
                draw.AddBezierCubic(P(-22, 98), P(-12, 101), P(12, 101), P(22, 98), lightPink, scale);
                draw.AddRect(P(15, 97), P(22, 104), gold, 2 * scale, ImDrawFlags.None, scale);
                draw.AddCircle(P(0, 105), 3 * scale, gold, 20, 1.5f * scale);
                Circle(0, 113, 6, edge); Circle(0, 112.5f, 5, gold);
                Circle(-1.4f, 111, 1.3f, C(1, .94f, .69f));
                break;
            case BotAccessory.Sunglasses:
                foreach (var x in new[] { -17, 17 })
                {
                    draw.AddRectFilled(P(x - 14, 54), P(x + 14, 75), edge, 9 * scale);
                    draw.AddRectFilled(P(x - 12, 55), P(x + 12, 73), C(.15f, .23f, .31f), 8 * scale);
                    Line(x - 7, 69, x + 3, 57, blue, 2.5f);
                    Line(x - 1, 70, x + 8, 59, pale, 1.3f);
                }
                Line(-4, 61, 4, 61, edge, 3);
                Line(-35, 59, -30, 61, edge, 3); Line(35, 59, 30, 61, edge, 3);
                break;
            case BotAccessory.FaceMask:
                foreach (var side in new[] { -1, 1 })
                    draw.AddBezierCubic(P(side * 20, 78), P(side * 32, 79), P(side * 36, 74), P(side * 39, 73), pale, 1.5f * scale);
                draw.AddRectFilled(P(-23, 75), P(23, 94), edge, 8 * scale);
                draw.AddRectFilled(P(-22, 76), P(22, 93), pale, 7 * scale);
                for (var y = 81; y <= 89; y += 4) Line(-15, y, 15, y, blue, 1);
                break;
        }
    }

    private void DrawBotWings(Vector2 origin, float scale, int colour)
    {
        var draw = ImGui.GetWindowDrawList();
        uint C(float r, float g, float b) => ImGui.GetColorU32(BotEquipmentPalette.Tint(new Vector4(r, g, b, 1), colour));
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 P(float x, float y) => origin + new Vector2(side * x, y) * scale;
            // Round-ended feathers form three visible scallops, rather than sharp wing tips.
            for (var feather = 0; feather < 3; feather++)
            {
                var center = new Vector2(39 - feather * 3, 106 + feather * 7);
                var angle = -.40f + feather * .18f;
                var axis = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                var across = new Vector2(-axis.Y, axis.X);
                var radius = 19 - feather * 4;
                var contour = new List<Vector2>(32);
                for (var i = 0; i < 32; i++)
                {
                    var a = i * MathF.Tau / 32;
                    var point = center + axis * (MathF.Cos(a) * radius) + across * (MathF.Sin(a) * (5.5f - feather * .7f));
                    contour.Add(P(point.X, point.Y));
                }
                if (side < 0) contour.Reverse();
                foreach (var point in contour) draw.PathLineTo(point);
                draw.PathFillConvex(C(.81f, .71f, .96f));
                var from = center - axis * (radius * .5f) + across * 3;
                var to = center + axis * (radius * .55f) + across * 3;
                draw.AddLine(P(from.X, from.Y), P(to.X, to.Y), C(.67f, .55f, .85f), .8f * scale);
            }
        }
    }
}
