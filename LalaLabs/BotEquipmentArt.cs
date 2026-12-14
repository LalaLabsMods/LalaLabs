using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawBotEquipment(Vector2 origin, float scale, BotAppearance appearance)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 P(float x, float y) => origin + new Vector2(x, y) * scale;
        var equipmentColour = appearance.HatColour;
        uint C(float r, float g, float b, float a = 1) => ImGui.GetColorU32(BotEquipmentPalette.Tint(new Vector4(r, g, b, a), equipmentColour));
        var blue = C(.37f, .58f, .79f); var blueLight = C(.66f, .83f, .97f);
        var purple = C(.64f, .49f, .82f); var purpleLight = C(.85f, .73f, .99f);
        var gold = C(.98f, .79f, .34f); var mint = C(.46f, .88f, .70f);
        var coral = C(.99f, .57f, .52f); var dark = C(.16f, .23f, .30f);
        void Rect(float x1, float y1, float x2, float y2, uint color, float round = 3) =>
            draw.AddRectFilled(P(x1, y1), P(x2, y2), color, round * scale);
        void Circle(float x, float y, float radius, uint color) => draw.AddCircleFilled(P(x, y), radius * scale, color);
        void Line(float x1, float y1, float x2, float y2, uint color, float thickness = 1.5f) =>
            draw.AddLine(P(x1, y1), P(x2, y2), color, thickness * scale);
        void Triangle(float x1, float y1, float x2, float y2, float x3, float y3, uint color) =>
            draw.AddTriangleFilled(P(x1, y1), P(x2, y2), P(x3, y3), color);
        void RoundedShape(uint color, float radius, bool concave, params Vector2[] points)
        {
            // Round each corner inside one continuous silhouette, avoiding seams between pieces.
            var area = 0f;
            for (var i = 0; i < points.Length; i++)
            {
                var next = points[(i + 1) % points.Length];
                area += points[i].X * next.Y - next.X * points[i].Y;
            }
            if (area < 0) Array.Reverse(points); // Match ImGui's clockwise fill winding when mirroring equipment.
            var before = new Vector2[points.Length];
            var after = new Vector2[points.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var previous = points[(i + points.Length - 1) % points.Length];
                var next = points[(i + 1) % points.Length];
                var distance = Math.Min(radius, Math.Min(Vector2.Distance(previous, points[i]), Vector2.Distance(next, points[i])) * .35f);
                before[i] = points[i] + Vector2.Normalize(previous - points[i]) * distance;
                after[i] = points[i] + Vector2.Normalize(next - points[i]) * distance;
            }
            var contour = new List<Vector2>();
            for (var i = 0; i < points.Length; i++)
            {
                contour.Add(before[i]);
                for (var step = 1; step <= 5; step++)
                {
                    var t = step / 5f; var inverse = 1 - t;
                    contour.Add(inverse * inverse * inverse * before[i]
                        + 3 * inverse * t * points[i] + t * t * t * after[i]);
                }
            }
            if (concave)
            {
                // The rounded star is radial. Disable AA on interior triangle edges, then
                // stroke only its outer contour so the fill has no bright or hollow seams.
                var center = Vector2.Zero;
                foreach (var point in points) center += point;
                center /= points.Length;
                var flags = draw.Flags;
                draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                try
                {
                    for (var i = 0; i < contour.Count; i++)
                    {
                        var next = contour[(i + 1) % contour.Count];
                        Triangle(center.X, center.Y, contour[i].X, contour[i].Y, next.X, next.Y, color);
                    }
                }
                finally { draw.Flags = flags; }
                foreach (var point in contour) draw.PathLineTo(P(point.X, point.Y));
                draw.PathStroke(color, ImDrawFlags.Closed, scale);
            }
            else
            {
                foreach (var point in contour) draw.PathLineTo(P(point.X, point.Y));
                draw.PathFillConvex(color);
            }
        }
        void Ellipse(float x, float y, float rx, float ry, uint color)
        {
            for (var i = 0; i < 32; i++)
            {
                var a = i * MathF.Tau / 32;
                draw.PathLineTo(P(x + rx * MathF.Cos(a), y + ry * MathF.Sin(a)));
            }
            draw.PathFillConvex(color);
        }
        void Star(float x, float y, float radius, uint color)
        {
            var points = new Vector2[10];
            for (var i = 0; i < 10; i++)
            {
                var angle = -MathF.PI / 2 + i * MathF.PI / 5;
                var r = i % 2 == 0 ? radius : radius * .57f;
                points[i] = new(x + MathF.Cos(angle) * r, y + MathF.Sin(angle) * r);
            }
            RoundedShape(color, radius * .14f, true, points);
        }

        switch (appearance.Hat)
        {
            case BotHat.Beanie:
                // Upper half ellipse only: the cap must end at its brim, not cover the screen.
                for (var i = 0; i <= 24; i++)
                {
                    var angle = MathF.PI + i * MathF.PI / 24;
                    draw.PathLineTo(P(MathF.Cos(angle) * 36, 31 + MathF.Sin(angle) * 26));
                }
                draw.PathFillConvex(blue);
                for (var x = -20; x <= 20; x += 10) Line(x, 13 + Math.Abs(x) * .25f, x, 32, blueLight, 2);
                Rect(-40, 31, 40, 43, blueLight, 6); Rect(-38, 34, 38, 43, blue, 5);
                break;
            case BotHat.Wizard:
                Triangle(-30, 35, -1, -13, 32, 35, purple);
                Line(-1, -11, -27, 33, purpleLight);
                Ellipse(0, 36, 43, 7, purpleLight); Ellipse(0, 38, 42, 5, purple);
                Star(0, 17, 7, gold);
                break;
            case BotHat.Goggles:
                draw.AddBezierCubic(P(-40, 42), P(-31, 22), P(31, 22), P(40, 42), dark, 5 * scale);
                Rect(-9, 27, 9, 33, blueLight, 2);
                foreach (var x in new[] { -22, 22 })
                {
                    Circle(x, 29, 18, C(.27f, .43f, .55f));
                    Circle(x, 28, 17, blueLight); Circle(x, 28, 14, dark);
                    Circle(x, 28, 12, C(.22f, .42f, .52f));
                    Line(x - 7, 33, x + 6, 21, C(.61f, .83f, .91f), 4);
                    Line(x - 4, 36, x + 9, 24, C(.61f, .83f, .91f, .22f), 2);
                }
                break;
            case BotHat.Party:
                Triangle(-23, 36, 0, -10, 23, 36, coral);
                Circle(0, -10, 5, gold);
                for (var y = 6; y <= 27; y += 10) Circle(0, y, 2.5f, C(1, .91f, .73f));
                Ellipse(0, 36, 24, 3, C(1, .75f, .64f));
                break;
            case BotHat.TopHat:
                var hatShell = appearance.HatColour == 0 ? dark : ImGui.GetColorU32(
                    (BotEquipmentPalette.Choices[BotEquipmentPalette.Valid(appearance.HatColour)].Colour * .62f) with { W = 1 });
                Ellipse(0, 36, 35, 7, hatShell); Rect(-23, 0, 23, 36, hatShell, 5);
                Rect(-23, 25, 23, 33, blue); Line(-19, 3, 19, 3, C(.51f, .60f, .69f));
                break;
            case BotHat.Flowers:
                draw.AddBezierCubic(P(-43, 39), P(-25, 19), P(25, 19), P(43, 39), C(.32f, .62f, .44f), 3 * scale);
                for (var i = 0; i < 5; i++)
                {
                    var x = -40 + i * 20; var y = 25 + Math.Abs(i - 2) * 5;
                    var color = i is 0 or 4 ? C(.98f, .68f, .80f) : i is 1 or 3 ? C(1, .88f, .56f) : blueLight;
                    Ellipse(x + 6, y + 7, 6, 2.5f, mint);
                    for (var petal = 0; petal < 5; petal++)
                    { var a = petal * MathF.Tau / 5; Circle(x + MathF.Cos(a) * 5, y + MathF.Sin(a) * 5, 4, color); }
                    Circle(x, y, 2.8f, C(1, .96f, .76f));
                }
                break;
            case BotHat.CatEars:
                // Drawn behind the head by DrawMascotArt so the rounded frame hides their bases.
                break;
            case BotHat.PuppyEars:
                // Roots sit behind the head; the short folded flaps overlap its top corners.
                DrawBotPuppyEars(origin, scale, appearance.HatColour, true);
                break;
            case BotHat.Crown:
                Rect(-21, 24, 21, 36, gold);
                Triangle(-26, 16, -21, 34, -8, 29, gold);
                Triangle(-14, 29, 0, 6, 14, 29, gold);
                Triangle(26, 16, 21, 34, 8, 29, gold);
                foreach (var tip in new[] { new Vector2(-26, 16), new Vector2(0, 6), new Vector2(26, 16) }) Circle(tip.X, tip.Y, 3, gold);
                Line(-19, 33, 19, 33, C(1, .91f, .64f));
                break;
            case BotHat.Sprout:
                Line(0, 36, 0, 13, mint, 3);
                Ellipse(-10, 12, 11, 5, mint); Ellipse(10, 9, 11, 5, mint);
                break;
            case BotHat.Star:
                Line(0, 35, 0, 19, blueLight, 3);
                Star(0, 15, 12, C(.77f, .57f, .21f));
                Star(0, 13.8f, 11, C(1, .85f, .48f));
                break;
            case BotHat.Heart:
                Line(0, 35, 0, 21, blueLight, 3);
                // A continuous heart outline avoids the straight join of circles and triangle.
                var heartFlags = draw.Flags;
                draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                try
                {
                    foreach (var side in new[] { -1, 1 })
                    {
                        draw.PathLineTo(P(0, 24));
                        draw.PathBezierCubicCurveTo(P(side * 3, 21), P(side * 13, 15), P(side * 12, 9));
                        draw.PathBezierCubicCurveTo(P(side * 11, 2), P(side * 3, 2), P(0, 8));
                        draw.PathFillConvex(coral);
                    }
                }
                finally { draw.Flags = heartFlags; }
                draw.PathLineTo(P(0, 24));
                draw.PathBezierCubicCurveTo(P(-3, 21), P(-13, 15), P(-12, 9));
                draw.PathBezierCubicCurveTo(P(-11, 2), P(-3, 2), P(0, 8));
                draw.PathBezierCubicCurveTo(P(3, 2), P(11, 2), P(12, 9));
                draw.PathBezierCubicCurveTo(P(13, 15), P(3, 21), P(0, 24));
                draw.PathStroke(coral, ImDrawFlags.Closed, scale);
                break;
            case BotHat.Orb:
                Line(0, 36, 0, 18, blueLight, 3);
                for (var layer = 3; layer > 0; layer--) Circle(0, 13, 7 + layer * 4, C(.35f, .80f, .90f, .055f));
                Circle(0, 13, 8, C(.45f, .87f, .94f));
                Circle(-1, 11, 5.5f, C(.66f, .96f, .98f));
                break;
        }
        DrawBotNewHat(origin, scale, appearance);
        DrawBotSummerHat(origin, scale, appearance);
        DrawBotEorzeaHat(origin, scale, appearance);
        DrawBotChristmasHat(origin, scale, appearance);
        equipmentColour = appearance.AccessoryColour;
        blue = C(.37f, .58f, .79f); blueLight = C(.66f, .83f, .97f);
        purple = C(.64f, .49f, .82f); purpleLight = C(.85f, .73f, .99f); dark = C(.16f, .23f, .30f);
        switch (appearance.Accessory)
        {
            case BotAccessory.Headphones:
                foreach (var side in new[] { -1, 1 })
                {
                    var x = side < 0 ? -59 : 45;
                    Rect(x - 2, 49, x + 15, 83, dark, 7);
                    Rect(x - 1, 47, x + 14, 81, blueLight, 7);
                    Rect(x + 1, 49, x + 13, 79, blue, 6);
                    Line(x + 3, 53, x + 3, 73, C(.54f, .74f, .91f), 1);
                }
                break;
            case BotAccessory.BowTie:
                // Soft folded wings, raised onto the neck so the flask remains readable.
                foreach (var side in new[] { -1, 1 })
                {
                    RoundedShape(purple, 3, false, new(side * 3, 100), new(side * 19, 95), new(side * 19, 111), new(side * 3, 105));
                    RoundedShape(purpleLight, 2.5f, false, new(side * 5, 100), new(side * 17, 97), new(side * 17, 109), new(side * 5, 104));
                    Line(side * 7, 102, side * 14, 100, C(.70f, .55f, .87f), 1);
                }
                Circle(0, 103, 5.5f, purple); Circle(0, 102, 4.2f, purpleLight);
                break;
            case BotAccessory.Glasses:
                foreach (var x in new[] { -17, 17 }) draw.AddCircle(P(x, 65), 15 * scale, blueLight, 32, 2 * scale);
                draw.AddBezierCubic(P(-3, 64), P(-1, 61), P(1, 61), P(3, 64), blueLight, 2 * scale);
                Line(-36, 60, -31, 62, blueLight, 2); Line(36, 60, 31, 62, blueLight, 2);
                break;
        }
        DrawBotExtraAccessory(origin, scale, appearance);
        DrawBotNewAccessory(origin, scale, appearance);
        DrawBotSummerAccessory(origin, scale, appearance);
        DrawBotEorzeaAccessory(origin, scale, appearance);
        DrawBotChristmasAccessory(origin, scale, appearance);
    }

    private void DrawBotPuppyEars(Vector2 origin, float scale, int colour, bool flaps)
    {
        var draw = ImGui.GetWindowDrawList();
        uint C(float r, float g, float b) => ImGui.GetColorU32(
            BotEquipmentPalette.Tint(new Vector4(r, g, b, 1), colour));
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 P(float x, float y) => origin + new Vector2(side * x, y) * scale;
            void Shape(uint color, Vector2 start, params (Vector2 A, Vector2 B, Vector2 End)[] curves)
            {
                var points = new List<Vector2> { start };
                foreach (var (a, b, end) in curves)
                {
                    for (var step = 1; step <= 8; step++)
                    {
                        var t = step / 8f;
                        var u = 1 - t;
                        points.Add(u * u * u * start + 3 * u * u * t * a + 3 * u * t * t * b + t * t * t * end);
                    }
                    start = end;
                }
                // Mirrored contours still need clockwise winding for anti-aliased fills.
                if (side < 0) points.Reverse();
                foreach (var point in points) draw.PathLineTo(P(point.X, point.Y));
                draw.PathFillConvex(color);
            }
            if (!flaps)
            {
                Shape(C(.38f, .55f, .72f), new(18, 42),
                    (new(21, 31), new(26, 18), new(33, 18)),
                    (new(40, 18), new(45, 34), new(46, 44)));
                Shape(C(.77f, .65f, .90f), new(23, 39),
                    (new(25, 30), new(29, 23), new(32, 23)),
                    (new(36, 23), new(39, 32), new(41, 40)));
                continue;
            }

            // Broad rounded triangles fold outwards, rather than hanging beside the face.
            Shape(C(.36f, .52f, .69f), new(30, 19),
                (new(35, 16), new(47, 24), new(54, 29)),
                (new(60, 33), new(52, 46), new(45, 47)),
                (new(37, 49), new(34, 33), new(30, 19)));
            Shape(C(.50f, .67f, .82f), new(32, 20),
                (new(37, 19), new(47, 26), new(52, 30)),
                (new(57, 34), new(50, 44), new(45, 45)),
                (new(39, 47), new(36, 33), new(32, 20)));
            draw.AddBezierCubic(P(35, 22), P(39, 23), P(44, 26), P(47, 28),
                C(.67f, .80f, .91f), 1.6f * scale);
        }
    }

    private void DrawBotCatEars(Vector2 origin, float scale, int colour)
    {
        var draw = ImGui.GetWindowDrawList();
        uint Color(float r, float g, float b) => ImGui.GetColorU32(BotEquipmentPalette.Tint(new Vector4(r, g, b, 1), colour));
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 P(float x, float y) => origin + new Vector2(side * x, y) * scale;
            // Broad curved shells, with rounded outward tips, rather than inset triangles.
            // Trace mirrored shells in opposite directions to retain clockwise AA fill winding.
            void Shell(float inset, uint color)
            {
                if (side > 0)
                {
                    draw.PathLineTo(P(11 + inset, 43));
                    draw.PathBezierCubicCurveTo(P(17 + inset, 31), P(27, 16 + inset), P(33, 16 + inset));
                    draw.PathBezierCubicCurveTo(P(39 - inset, 14 + inset), P(41 - inset, 31), P(42 - inset, 46));
                    draw.PathLineTo(P(11 + inset, 46));
                }
                else
                {
                    draw.PathLineTo(P(11 + inset, 46));
                    draw.PathLineTo(P(42 - inset, 46));
                    draw.PathBezierCubicCurveTo(P(41 - inset, 31), P(39 - inset, 14 + inset), P(33, 16 + inset));
                    draw.PathBezierCubicCurveTo(P(27, 16 + inset), P(17 + inset, 31), P(11 + inset, 43));
                }
                draw.PathFillConvex(color);
            }
            Shell(0, Color(.39f, .59f, .78f));
            Shell(2.3f, Color(.52f, .70f, .87f));
            Shell(5, Color(.78f, .64f, .92f));
            // A soft inner highlight follows the shell instead of outlining a sharp point.
            draw.AddBezierCubic(P(22, 35), P(25, 29), P(29, 24), P(32, 24),
                Color(.88f, .77f, .97f), 1.4f * scale);
        }
    }
}
