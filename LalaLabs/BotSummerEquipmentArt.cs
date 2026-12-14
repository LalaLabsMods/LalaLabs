using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawBotSummerHatBack(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.HatColour);
        if (appearance.Hat == BotHat.StrawSunhat)
        {
            // A filled, shallow ellipse forms the underside, hidden by the head.
            art.Fill(art.C(.66f, .49f, .24f), new(-57, 42),
                (new(-57, 29), new(57, 29), new(57, 42)),
                (new(57, 55), new(-57, 55), new(-57, 42)));
            art.Fill(art.C(.94f, .76f, .44f), new(-55, 41),
                (new(-55, 30), new(55, 30), new(55, 41)),
                (new(55, 51), new(-55, 51), new(-55, 41)));
        }
        if (appearance.Hat != BotHat.PilotCap) return;
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 V(float x, float y) => new(side * x, y);
            art.Fill(art.C(.39f, .25f, .18f), V(30, 31),
                (V(48, 29), V(53, 46), V(55, 68)),
                (V(58, 86), V(60, 94), V(49, 94)),
                (V(41, 93), V(39, 77), V(37, 64)),
                (V(34, 51), V(32, 42), V(30, 31)));
            art.Fill(art.C(.67f, .44f, .29f), V(34, 34),
                (V(46, 33), V(49, 47), V(51, 68)),
                (V(55, 86), V(56, 90), V(49, 90)),
                (V(44, 90), V(43, 76), V(41, 64)),
                (V(38, 51), V(36, 42), V(34, 34)));
            art.Curve(V(52, 73), V(56, 89), V(52, 93), V(47, 90), art.C(.95f, .77f, .52f), 2);
        }
    }

    private void DrawBotSummerHat(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.HatColour);
        var draw = ImGui.GetWindowDrawList();
        switch (appearance.Hat)
        {
            case BotHat.CrabHat:
                foreach (var side in new[] { -1, 1 })
                {
                    art.Curve(new(side * 24, 32), new(side * 34, 33), new(side * 42, 24), new(side * 45, 18), art.C(.80f, .33f, .30f), 4);
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(art.C(.99f, .53f, .48f), V(45, 21),
                        (V(35, 20), V(35, 11), V(41, 6)),
                        (V(43, 8), V(45, 11), V(45, 13)),
                        (V(48, 10), V(50, 8), V(52, 6)),
                        (V(58, 14), V(55, 22), V(45, 21)));
                    art.Line(side * 13, 27, side * 13, 16, art.C(.87f, .39f, .35f), 3);
                    art.Circle(side * 13, 13, 5.5f, art.C(.99f, .62f, .56f));
                    art.Circle(side * 13, 12.5f, 4, ImGui.GetColorU32(new Vector4(.94f, .98f, 1, 1)));
                    art.Circle(side * 13 + 1, 12.5f, 2.4f, ImGui.GetColorU32(new Vector4(.08f, .15f, .20f, 1)));
                }
                art.Fill(art.C(.79f, .34f, .31f), new(-34, 37),
                    (new(-34, 16), new(34, 16), new(34, 37)),
                    (new(13, 40), new(-13, 40), new(-34, 37)));
                art.Fill(art.C(1, .54f, .48f), new(-32, 35),
                    (new(-31, 19), new(31, 19), new(32, 35)),
                    (new(12, 38), new(-12, 38), new(-32, 35)));
                art.Curve(new(-25, 31), new(-17, 23), new(17, 23), new(25, 31), art.C(1, .75f, .65f), 1);
                art.Circle(-6, 30, 1.4f, ImGui.GetColorU32(new Vector4(.43f, .20f, .22f, 1)));
                art.Circle(6, 30, 1.4f, ImGui.GetColorU32(new Vector4(.43f, .20f, .22f, 1)));
                art.Curve(new(-3, 33), new(-1, 36), new(1, 36), new(3, 33), art.C(.62f, .25f, .26f), 1);
                break;
            case BotHat.Beret:
                art.Line(-12, 16, -16, 9, art.C(.55f, .40f, .73f), 5);
                art.Line(-12, 15, -16, 8, art.C(.80f, .67f, .98f), 2);
                art.Fill(art.C(.45f, .33f, .63f), new(-41, 37),
                    (new(-47, 23), new(-5, 8), new(25, 12)),
                    (new(50, 14), new(40, 29), new(26, 33)),
                    (new(8, 34), new(-21, 39), new(-41, 37)));
                art.Fill(art.C(.70f, .55f, .88f), new(-40, 34),
                    (new(-41, 23), new(-3, 10), new(24, 14)),
                    (new(44, 15), new(37, 26), new(25, 29)),
                    (new(5, 30), new(-22, 37), new(-40, 34)));
                art.Curve(new(-36, 29), new(-22, 19), new(-8, 16), new(6, 15), art.C(.89f, .77f, 1), 1.5f);
                art.Curve(new(-36, 38), new(-12, 36), new(11, 32), new(28, 32), art.C(.49f, .37f, .69f), 4);
                break;
            case BotHat.PaperBoat:
                draw.AddTriangleFilled(art.P(-26, 27), art.P(0, 1), art.P(0, 29), art.C(1, .94f, .79f));
                draw.AddTriangleFilled(art.P(0, 1), art.P(27, 27), art.P(0, 29), art.C(.86f, .80f, .68f));
                art.Line(0, 3, 0, 27, art.C(.57f, .62f, .65f));
                art.Fill(art.C(.45f, .57f, .66f), new(-39, 20),
                    (new(-16, 28), new(16, 28), new(39, 20)),
                    (new(37, 28), new(34, 36), new(31, 40)),
                    (new(10, 40), new(-10, 40), new(-31, 40)),
                    (new(-34, 35), new(-37, 28), new(-39, 20)));
                draw.AddTriangleFilled(art.P(-37, 21), art.P(0, 29), art.P(-30, 38), art.C(1, .94f, .79f));
                draw.AddTriangleFilled(art.P(37, 21), art.P(30, 38), art.P(0, 29), art.C(.72f, .85f, .91f));
                draw.AddTriangleFilled(art.P(-30, 38), art.P(0, 29), art.P(30, 38), art.C(.85f, .91f, .92f));
                art.Line(-29, 39, 29, 39, art.C(.56f, .71f, .79f), 1.3f);
                break;
            case BotHat.StrawSunhat:
                // Split the rounded dome at its peak for smooth, symmetric shoulders.
                art.Fill(art.C(.72f, .53f, .26f), new(-35, 33),
                    (new(-35, 17), new(-19, 6), new(0, 6)),
                    (new(19, 6), new(35, 17), new(35, 33)),
                    (new(17, 36), new(-17, 36), new(-35, 33)));
                art.Fill(art.C(.99f, .82f, .50f), new(-33, 32),
                    (new(-33, 18), new(-18, 8), new(0, 8)),
                    (new(18, 8), new(33, 18), new(33, 32)),
                    (new(16, 34), new(-16, 34), new(-33, 32)));
                art.Curve(new(-23, 16), new(-15, 10), new(-4, 9), new(5, 10), art.C(1, .91f, .68f), 1.2f);
                art.Fill(art.C(.88f, .41f, .35f), new(-33, 26),
                    (new(-15, 23), new(15, 23), new(33, 26)),
                    (new(33, 28), new(34, 30), new(34, 32)),
                    (new(15, 29), new(-15, 29), new(-34, 32)),
                    (new(-34, 30), new(-33, 28), new(-33, 26)));
                art.Rect(31, 25, 44, 32, art.C(.88f, .41f, .35f), 3);
                // One continuous curved brim, without overlapping thick strokes at its tips.
                art.Fill(art.C(.70f, .52f, .25f), new(-58, 43),
                    (new(-44, 34), new(-22, 31), new(0, 31)),
                    (new(22, 31), new(44, 34), new(58, 43)),
                    (new(42, 39), new(20, 38), new(0, 38)),
                    (new(-20, 38), new(-42, 39), new(-58, 43)));
                art.Fill(art.C(1, .85f, .54f), new(-56, 41.5f),
                    (new(-42, 35), new(-21, 32), new(0, 32)),
                    (new(21, 32), new(42, 35), new(56, 41.5f)),
                    (new(40, 37), new(20, 36.5f), new(0, 36.5f)),
                    (new(-20, 36.5f), new(-40, 37), new(-56, 41.5f)));
                art.Curve(new(-49, 38), new(-27, 32), new(27, 32), new(49, 38), art.C(1, .94f, .73f), 1);
                break;
            case BotHat.PilotCap:
                art.Fill(art.C(.40f, .26f, .19f), new(-41, 43),
                    (new(-46, 2), new(46, 2), new(41, 43)),
                    (new(18, 37), new(-18, 37), new(-41, 43)));
                art.Fill(art.C(.66f, .43f, .29f), new(-39, 39),
                    (new(-41, 7), new(41, 7), new(39, 39)),
                    (new(17, 34), new(-17, 34), new(-39, 39)));
                art.Curve(new(-34, 38), new(-16, 31), new(16, 31), new(34, 38), art.C(.94f, .75f, .51f), 2);
                art.Rect(-7, 23, 7, 28, art.C(.30f, .27f, .25f), 2);
                foreach (var x in new[] { -18, 18 })
                {
                    art.Rect(x - 14, 15, x + 14, 35, art.C(.25f, .29f, .31f), 8);
                    art.Rect(x - 12, 16, x + 12, 34, art.C(.89f, .91f, .83f), 7);
                    art.Rect(x - 9, 18, x + 9, 32, art.C(.45f, .70f, .81f), 5);
                    art.Line(x - 5, 28, x + 1, 20, art.C(.87f, .97f, 1), 2);
                }
                break;
            case BotHat.HeadRibbon:
                art.Fill(art.C(.74f, .32f, .44f), new(34, 34),
                    (new(24, 28), new(20, 22), new(19, 31)),
                    (new(18, 42), new(27, 39), new(34, 36)));
                art.Fill(art.C(.99f, .58f, .70f), new(33, 34),
                    (new(25, 29), new(22, 26), new(21, 32)),
                    (new(20, 39), new(27, 37), new(33, 35)));
                art.Fill(art.C(.74f, .32f, .44f), new(35, 34),
                    (new(41, 25), new(47, 22), new(50, 26)),
                    (new(56, 38), new(44, 39), new(35, 36)));
                art.Fill(art.C(.99f, .58f, .70f), new(36, 34),
                    (new(42, 28), new(47, 25), new(48, 28)),
                    (new(52, 36), new(44, 36), new(36, 35)));
                art.Fill(art.C(.99f, .58f, .70f), new(31, 35),
                    (new(27, 39), new(27, 44), new(26, 49)),
                    (new(30, 48), new(32, 48), new(34, 50)),
                    (new(35, 43), new(35, 38), new(36, 35)));
                art.Fill(art.C(.94f, .48f, .62f), new(36, 36),
                    (new(39, 42), new(42, 44), new(46, 47)),
                    (new(46, 44), new(47, 43), new(50, 43)),
                    (new(45, 39), new(41, 36), new(36, 36)));
                art.Circle(35, 35, 4, art.C(.77f, .35f, .47f));
                art.Circle(34.5f, 34, 3, art.C(1, .72f, .81f));
                break;
        }
    }

    private sealed record LifebuoyFace(Vector2 A, Vector2 B, Vector2 C, Vector2 D, bool Front, bool Stripe, float Shade, float Depth);
    private static readonly LifebuoyFace[] lifebuoyFaces = CreateLifebuoyFaces();

    private static LifebuoyFace[] CreateLifebuoyFaces()
    {
        const int around = 64, section = 16;
        var faces = new List<LifebuoyFace>(around * section);
        // A circular tube projected into a shallow ellipse has rounded sides and a
        // thick front wall, rather than the flat washer of two concentric ellipses.
        (Vector2 Screen, float Depth) Point(float theta, float phi)
        {
            var radius = 32 + 9 * MathF.Cos(phi);
            var depth = radius * MathF.Sin(theta);
            var height = 9 * MathF.Sin(phi);
            return (new(radius * MathF.Cos(theta), 112 + depth * .24f - height), depth + height * .24f);
        }
        for (var i = 0; i < around; i++)
        for (var j = 0; j < section; j++)
        {
            var theta = i * MathF.Tau / around; var nextTheta = (i + 1) * MathF.Tau / around;
            var phi = j * MathF.Tau / section; var nextPhi = (j + 1) * MathF.Tau / section;
            var a = Point(theta, phi); var b = Point(nextTheta, phi);
            var c = Point(nextTheta, nextPhi); var d = Point(theta, nextPhi);
            var tm = (theta + nextTheta) / 2; var pm = (phi + nextPhi) / 2;
            var light = -.35f * MathF.Cos(pm) * MathF.Cos(tm) + .8f * MathF.Sin(pm) + .45f * MathF.Cos(pm) * MathF.Sin(tm);
            var shade = Math.Clamp(.77f + .23f * light, .52f, 1);
            var stripe = (int)((tm + MathF.PI / 8) / (MathF.PI / 4)) % 2 == 0;
            faces.Add(new(a.Screen, b.Screen, c.Screen, d.Screen, i < around / 2, stripe, shade,
                (a.Depth + b.Depth + c.Depth + d.Depth) / 4));
        }
        return faces.OrderBy(face => face.Depth).ToArray();
    }

    private void DrawBotLifebuoy(Vector2 origin, float scale, int colour, bool front)
    {
        var draw = ImGui.GetWindowDrawList();
        var flags = draw.Flags; draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            foreach (var face in lifebuoyFaces)
            {
                if (face.Front != front) continue;
                var fill = face.Stripe ? BotEquipmentPalette.Tint(new(.98f, .54f, .48f, 1), colour) : new Vector4(1, .94f, .80f, 1);
                fill = (fill * face.Shade) with { W = 1 };
                draw.AddQuadFilled(origin + face.A * scale, origin + face.B * scale,
                    origin + face.C * scale, origin + face.D * scale, ImGui.GetColorU32(fill));
            }
        }
        finally { draw.Flags = flags; }
    }

    private void DrawBotSummerAccessory(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.AccessoryColour);
        var draw = ImGui.GetWindowDrawList();
        switch (appearance.Accessory)
        {
            case BotAccessory.Camera:
                foreach (var side in new[] { -1, 1 })
                {
                    art.Curve(new(side * 20, 99), new(side * 18, 105), new(side * 14, 112), new(side * 8, 116), art.C(.48f, .36f, .25f), 4);
                    art.Curve(new(side * 20, 99), new(side * 18, 105), new(side * 14, 112), new(side * 8, 116), art.C(.94f, .75f, .48f), 2);
                }
                art.Rect(-16, 110, 16, 126, art.C(.17f, .25f, .32f), 4);
                art.Rect(-15, 111, 15, 125, art.C(.33f, .48f, .59f), 3);
                art.Rect(-11, 107, -3, 112, art.C(.38f, .54f, .66f), 2);
                art.Circle(1, 118, 8, art.C(.15f, .22f, .29f));
                art.Circle(1, 118, 6.7f, art.C(.76f, .91f, .97f));
                art.Circle(1, 118, 4.8f, art.C(.22f, .41f, .55f));
                art.Circle(-.5f, 116.5f, 2, art.C(.69f, .90f, 1));
                art.Rect(-12, 114, -7, 116, ImGui.GetColorU32(new Vector4(.93f, .97f, 1, 1)), 1);
                break;
            case BotAccessory.Lifebuoy:
                DrawBotLifebuoy(origin, scale, appearance.AccessoryColour, true);
                break;
            case BotAccessory.HeartGlasses:
                foreach (var x in new[] { -18, 18 })
                {
                    void Lens(uint colour, float thickness)
                    {
                        // The notch sits above the eyes, rather than crossing them.
                        // Separate rounded lobes keep the lens recognisably heart-shaped.
                        draw.PathLineTo(art.P(x, 56));
                        draw.PathBezierCubicCurveTo(art.P(x - 2, 52), art.P(x - 5, 49), art.P(x - 9, 49));
                        draw.PathBezierCubicCurveTo(art.P(x - 17, 49), art.P(x - 18, 57), art.P(x - 13, 64));
                        draw.PathBezierCubicCurveTo(art.P(x - 10, 69), art.P(x - 5, 73), art.P(x - 1, 76));
                        draw.PathBezierCubicCurveTo(art.P(x - .4f, 76.5f), art.P(x + .4f, 76.5f), art.P(x + 1, 76));
                        draw.PathBezierCubicCurveTo(art.P(x + 5, 73), art.P(x + 10, 69), art.P(x + 13, 64));
                        draw.PathBezierCubicCurveTo(art.P(x + 18, 57), art.P(x + 17, 49), art.P(x + 9, 49));
                        draw.PathBezierCubicCurveTo(art.P(x + 5, 49), art.P(x + 2, 52), art.P(x, 56));
                        draw.PathStroke(colour, ImDrawFlags.Closed, thickness * scale);
                    }
                    Lens(art.C(.46f, .27f, .39f), 4.4f);
                    Lens(art.C(1, .67f, .82f), 3.2f);
                    art.Curve(new(x - 13, 54), new(x - 12, 50), new(x - 8, 50), new(x - 5, 52), art.C(1, .88f, .96f), .9f);
                }
                art.Curve(new(-4, 61), new(-2, 58), new(2, 58), new(4, 61), art.C(1, .67f, .82f), 2.2f);
                art.Line(-40, 59, -33, 59, art.C(1, .67f, .82f), 2.2f);
                art.Line(33, 59, 40, 59, art.C(1, .67f, .82f), 2.2f);
                break;
            case BotAccessory.Apron:
                foreach (var side in new[] { -1, 1 })
                {
                    art.Line(side * 14, 99, side * 20, 114, art.C(.25f, .52f, .44f), 4);
                    art.Line(side * 14, 99, side * 20, 114, art.C(.65f, .93f, .77f), 2);
                }
                art.Fill(art.C(.28f, .54f, .47f), new(-15, 103),
                    (new(-16, 111), new(-22, 116), new(-24, 123)),
                    (new(-22, 128), new(22, 128), new(24, 123)),
                    (new(22, 116), new(16, 111), new(15, 103)),
                    (new(5, 103), new(-5, 103), new(-15, 103)));
                art.Fill(art.C(.49f, .81f, .67f), new(-14, 104),
                    (new(-15, 112), new(-20, 117), new(-22, 122)),
                    (new(-20, 126), new(20, 126), new(22, 122)),
                    (new(20, 117), new(15, 112), new(14, 104)),
                    (new(5, 104), new(-5, 104), new(-14, 104)));
                art.Rect(-8, 112, 8, 122, art.C(.72f, .96f, .83f), 2);
                art.Rect(-7, 113, 7, 121, art.C(.45f, .73f, .60f), 2);
                var emblem = ImGui.GetColorU32(new Vector4(.90f, 1, .96f, 1));
                art.Line(-1.5f, 114, -1.5f, 117, emblem, .7f);
                art.Line(1.5f, 114, 1.5f, 117, emblem, .7f);
                art.Line(-1.5f, 117, -3, 120, emblem, .7f);
                art.Line(1.5f, 117, 3, 120, emblem, .7f);
                art.Line(-3, 120, 3, 120, emblem, .7f);
                break;
            case BotAccessory.DetectiveBadge:
                art.Fill(art.C(.59f, .43f, .20f), new(8, 104),
                    (new(13, 106), new(22, 106), new(27, 104)),
                    (new(28, 116), new(23, 122), new(17.5f, 125)),
                    (new(12, 122), new(7, 116), new(8, 104)));
                art.Fill(art.C(1, .80f, .37f), new(9.5f, 106),
                    (new(14, 108), new(21, 108), new(25.5f, 106)),
                    (new(26, 115), new(22, 120), new(17.5f, 123)),
                    (new(13, 120), new(9, 115), new(9.5f, 106)));
                var points = new Vector2[10];
                for (var i = 0; i < 10; i++)
                {
                    var angle = -MathF.PI / 2 + i * MathF.PI / 5;
                    var radius = i % 2 == 0 ? 5.2f : 2.8f;
                    points[i] = art.P(17.5f + MathF.Cos(angle) * radius, 114 + MathF.Sin(angle) * radius);
                }
                var flags = draw.Flags;
                draw.Flags = (flags & ~ImDrawListFlags.AntiAliasedFill) | ImDrawListFlags.AntiAliasedLines;
                try
                {
                    var starColour = art.C(.52f, .37f, .18f);
                    // Fill the interior without seams, then antialias only the outer
                    // boundary so subpixel bobbing doesn't make the tiny tips shimmer.
                    for (var i = 0; i < 10; i++) draw.AddTriangleFilled(art.P(17.5f, 114), points[i], points[(i + 1) % 10], starColour);
                    foreach (var point in points) draw.PathLineTo(point);
                    draw.PathStroke(starColour, ImDrawFlags.Closed, Math.Max(.8f, .7f * scale));
                }
                finally { draw.Flags = flags; }
                break;
            case BotAccessory.FlowerLei:
                art.Curve(new(-27, 99), new(-15, 111), new(15, 111), new(27, 99), art.C(.34f, .64f, .44f), 3);
                for (var i = 0; i < 5; i++)
                {
                    var x = -26 + i * 13; var y = 108 - Math.Abs(i - 2) * 2.5f;
                    var petal = i is 0 or 2 ? art.C(.98f, .59f, .76f) : i is 1 or 3 ? art.C(1, .82f, .43f) : art.C(.76f, .62f, .96f);
                    for (var k = 0; k < 5; k++)
                    {
                        var angle = k * MathF.Tau / 5;
                        art.Circle(x + MathF.Cos(angle) * 3.5f, y + MathF.Sin(angle) * 3.5f, 2.7f, petal);
                    }
                    art.Circle(x, y, 2, ImGui.GetColorU32(new Vector4(1, .96f, .73f, 1)));
                }
                break;
            case BotAccessory.ChestDisplay:
                art.Rect(-20, 104, 20, 122, art.C(.19f, .28f, .35f), 5);
                art.Rect(-19, 105, 19, 121, art.C(.52f, .72f, .80f), 4);
                art.Rect(-17, 107, 17, 119, ImGui.GetColorU32(new Vector4(.035f, .09f, .13f, 1)), 2);
                for (var i = 0; i < 4; i++)
                {
                    var x = -13 + i * 7;
                    art.Rect(x, 109, x + 5, 117, art.C(.41f, .93f, .91f), 1);
                    art.Line(x + 1, 110, x + 1, 115, art.C(.76f, 1, 1), .7f);
                }
                break;
        }
    }
}
