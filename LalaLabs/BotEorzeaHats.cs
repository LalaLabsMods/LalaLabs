using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static uint WardrobeNeutral(float r, float g, float b, float alpha = 1) =>
        ImGui.GetColorU32(new Vector4(r, g, b, alpha));

    private static void WardrobeEllipse(BotWardrobeCanvas art, float x, float y, float rx, float ry, uint colour)
    {
        var draw = ImGui.GetWindowDrawList();
        for (var i = 0; i < 32; i++)
        {
            var angle = i * MathF.Tau / 32;
            draw.PathLineTo(art.P(x + MathF.Cos(angle) * rx, y + MathF.Sin(angle) * ry));
        }
        draw.PathFillConvex(colour);
    }

    private static void WardrobeGem(BotWardrobeCanvas art, float x, float y, float rx, float ry, uint light, uint dark)
    {
        var draw = ImGui.GetWindowDrawList();
        var top = art.P(x, y - ry); var bottom = art.P(x, y + ry);
        var left = art.P(x - rx, y); var right = art.P(x + rx, y);
        var flags = draw.Flags;
        draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            draw.AddTriangleFilled(top, right, bottom, light);
            draw.AddTriangleFilled(top, bottom, left, dark);
        }
        finally { draw.Flags = flags; }
        draw.AddQuad(top, right, bottom, left, WardrobeNeutral(.85f, .97f, 1), .9f * Vector2.Distance(art.P(0, 0), art.P(1, 0)));
    }

    private void DrawBotEorzeaHatBack(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.HatColour);
        var draw = ImGui.GetWindowDrawList();
        switch (appearance.Hat)
        {
            case BotHat.BlackMageHat:
            case BotHat.RedMageHat:
                DrawBotMageBrimBack(art, appearance.Hat == BotHat.RedMageHat);
                break;
            case BotHat.MooglePom:
                for (var side = -1; side <= 1; side += 2)
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(WardrobeNeutral(.94f, .94f, .97f), V(18, 41),
                        (V(19, 27), V(27, 18), V(37, 19)),
                        (V(44, 20), V(43, 34), V(39, 45)),
                        (V(30, 48), V(24, 45), V(18, 41)));
                    art.Fill(art.C(.96f, .67f, .78f), V(23, 40),
                        (V(24, 32), V(31, 25), V(36, 24)),
                        (V(39, 30), V(37, 39), V(34, 43)));
                }
                break;
            case BotHat.CarbuncleEars:
                for (var side = -1; side <= 1; side += 2)
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(art.C(.22f, .43f, .75f), V(17, 39),
                        (V(29, 10), V(59, 6), V(78, 3)),
                        (V(66, 25), V(48, 39), V(25, 43)));
                    art.Fill(art.C(.37f, .76f, .98f), V(23, 36),
                        (V(36, 16), V(58, 12), V(71, 8)),
                        (V(60, 26), V(45, 36), V(25, 39)));
                    art.Curve(V(25, 36), V(41, 24), V(57, 17), V(71, 8), art.C(.73f, .94f, 1), 1.2f);
                }
                break;
            case BotHat.WhiteMageHood:
                DrawBotWhiteMageHoodBack(art);
                break;
            case BotHat.SprigganHood:
            case BotHat.TonberryHood:
            case BotHat.MandragoraSprout:
            {
                var colour = appearance.Hat switch
                {
                    BotHat.SprigganHood => new Vector3(.27f, .23f, .36f),
                    BotHat.TonberryHood => new Vector3(.43f, .64f, .27f),
                    BotHat.MandragoraSprout => new Vector3(.94f, .85f, .63f),
                    _ => new Vector3(.94f, .94f, .96f),
                };
                // The hood is a rounded fabric shell, with its face opening drawn
                // over the chassis below instead of a square helmet-shaped border.
                WardrobeEllipse(art, 0, 61, 51, 47, art.C(colour.X * .65f, colour.Y * .65f, colour.Z * .65f));
                WardrobeEllipse(art, 0, 59, 49, 46, art.C(colour.X, colour.Y, colour.Z));
                if (appearance.Hat == BotHat.SprigganHood)
                    for (var side = -1; side <= 1; side += 2)
                    {
                        Vector2 V(float x, float y) => new(side * x, y);
                        art.Fill(art.C(.22f, .20f, .29f), V(14, 24),
                            (V(21, 3), V(29, -9), V(35, -7)),
                            (V(42, -3), V(54, 15), V(63, 26)),
                            (V(66, 32), V(58, 36), V(50, 29)),
                            (V(42, 22), V(35, 9), V(32, 5)),
                            (V(31, 12), V(29, 22), V(26, 26)));
                        art.Curve(V(33, -3), V(41, 4), V(49, 24), V(59, 29), art.C(.36f, .33f, .43f), 2);
                    }
                break;
            }
        }
    }

    private void DrawBotEorzeaHat(Vector2 origin, float scale, BotAppearance appearance)
    {
        // Keep the small perched creatures in proportion to the head, rather
        // than enlarging them into a second head above it.
        if (appearance.Hat == BotHat.GreatSerpent)
        {
            const float shrink = .82f;
            origin += new Vector2(0, 36 * (1 - shrink)) * scale;
            scale *= shrink;
        }
        var art = new BotWardrobeCanvas(origin, scale, appearance.HatColour);
        var ink = WardrobeNeutral(.18f, .21f, .27f);
        var pearl = WardrobeNeutral(.96f, .96f, .98f);
        var orange = WardrobeNeutral(.98f, .67f, .33f);
        var draw = ImGui.GetWindowDrawList();
        switch (appearance.Hat)
        {
            case BotHat.MooglePom:
                art.Curve(new(0, 36), new(4, 23), new(1, 12), new(6, 4), art.C(.56f, .39f, .47f), 2.2f);
                art.Circle(6, 0, 13, art.C(.71f, .26f, .35f));
                art.Circle(5, -1, 11.7f, art.C(.97f, .43f, .51f));
                WardrobeEllipse(art, 1, -5, 4, 2.5f, art.C(1, .73f, .77f));
                break;
            case BotHat.ChocoboChick:
                DrawBotChocoboChick(art);
                break;
            case BotHat.FatCatCap:
                for (var side = -1; side <= 1; side += 2)
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(side < 0 ? art.C(.61f, .58f, .65f) : art.C(.96f, .64f, .32f), V(18, 24),
                        (V(17, 5), V(24, -6), V(30, -2)),
                        (V(37, 5), V(40, 20), V(38, 27)));
                    draw.AddTriangleFilled(art.P(side * 22, 16), art.P(side * 26, 1), art.P(side * 34, 18), art.C(.93f, .66f, .75f));
                }
                WardrobeEllipse(art, 0, 27, 43, 18, art.C(.75f, .74f, .80f));
                WardrobeEllipse(art, 0, 25, 42, 18, art.C(.96f, .95f, .94f));
                art.Fill(art.C(.70f, .67f, .73f), new(-33, 15),
                    (new(-28, 9), new(-18, 7), new(-12, 9)),
                    (new(-19, 12), new(-22, 18), new(-29, 21)),
                    (new(-32, 21), new(-34, 18), new(-33, 15)));
                art.Fill(art.C(.98f, .69f, .35f), new(0, 8),
                    (new(17, 6), new(35, 15), new(37, 23)),
                    (new(21, 29), new(9, 20), new(0, 8)));
                art.Curve(new(-20, 24), new(-17, 27), new(-12, 27), new(-10, 24), ink, 1.3f);
                art.Curve(new(7, 24), new(10, 27), new(15, 27), new(18, 24), ink, 1.3f);
                art.Circle(-1, 29, 2, art.C(.88f, .52f, .62f));
                art.Curve(new(-1, 30), new(-3, 34), new(-6, 33), new(-7, 31), ink, 1);
                art.Curve(new(-1, 30), new(1, 34), new(4, 33), new(5, 31), ink, 1);
                for (var side = -1; side <= 1; side += 2)
                {
                    WardrobeEllipse(art, side * 31, 39, 9, 7, art.C(.94f, .91f, .92f));
                    art.Line(side * 31, 40, side * 31, 44, art.C(.72f, .67f, .72f));
                }
                break;
            case BotHat.GreatSerpent:
                WardrobeEllipse(art, 0, 18, 23, 20, art.C(.82f, .63f, .32f));
                WardrobeEllipse(art, 0, 16, 21, 19, art.C(1, .91f, .65f));
                WardrobeEllipse(art, 0, 21, 12, 9, WardrobeNeutral(.37f, .16f, .20f));
                WardrobeEllipse(art, 0, 24, 8, 4, WardrobeNeutral(.89f, .46f, .49f));
                art.Circle(-10, 9, 3, ink); art.Circle(10, 9, 3, ink);
                for (var side = -1; side <= 1; side += 2)
                {
                    WardrobeEllipse(art, side * 20, 30, 6, 8, art.C(.98f, .80f, .44f));
                    art.Circle(side * 17, 15, 2.2f, art.C(.77f, .54f, .29f));
                    art.Circle(side * 14, 2, 2.5f, art.C(.77f, .54f, .29f));
                }
                break;
            case BotHat.CarbuncleEars:
                WardrobeGem(art, 0, 31, 7, 11, WardrobeNeutral(1, .42f, .47f), WardrobeNeutral(.70f, .17f, .28f));
                break;
            case BotHat.SprigganHood:
                DrawBotHoodOpening(art, appearance.Hat);
                art.Circle(-13, 25, 5, pearl); art.Circle(13, 25, 5, pearl);
                break;
            case BotHat.TonberryHood:
                DrawBotHoodOpening(art, appearance.Hat);
                art.Circle(-15, 25, 3.8f, WardrobeNeutral(1, .84f, .34f));
                art.Circle(15, 25, 3.8f, WardrobeNeutral(1, .84f, .34f));
                art.Curve(new(-28, 24), new(-21, 17), new(-9, 15), new(0, 16), art.C(.68f, .82f, .44f), 1.5f);
                break;
            case BotHat.MandragoraSprout:
                DrawBotHoodOpening(art, appearance.Hat);
                art.Line(0, 16, 0, 0, art.C(.35f, .54f, .21f), 3);
                for (var side = -1; side <= 1; side += 2)
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(art.C(.36f, .62f, .22f), V(0, 0),
                        (V(9, -20), V(27, -17), V(38, -4)),
                        (V(23, -7), V(10, 7), V(0, 0)));
                    art.Curve(V(2, 0), V(13, -10), V(25, -11), V(35, -5), art.C(.65f, .83f, .40f), 1.3f);
                    art.Circle(side * 12, 24, 3, ink);
                }
                break;
            case BotHat.AetheryteCrown:
                DrawBotAetheryteCrown(art);
                break;
            case BotHat.WhiteMageHood:
                DrawBotWhiteMageHood(art);
                break;
            case BotHat.BlackMageHat:
            case BotHat.RedMageHat:
                DrawBotMageHat(art, appearance.Hat == BotHat.RedMageHat);
                break;
        }
    }

    private static void DrawBotHoodOpening(BotWardrobeCanvas art, BotHat hat)
    {
        var colour = hat switch
        {
            BotHat.SprigganHood => new Vector3(.27f, .25f, .34f),
            BotHat.TonberryHood => new Vector3(.43f, .64f, .27f),
            _ => new Vector3(.94f, .85f, .63f),
        };
        var main = art.C(colour.X, colour.Y, colour.Z);
        var inner = art.C(colour.X * .65f, colour.Y * .65f, colour.Z * .65f);
        // Two curved fabric panels follow a round face opening. They mask the
        // chassis's square corners, while retaining the face and inner blue rim.
        for (var side = -1; side <= 1; side += 2)
        {
            Vector2 V(float x, float y) => new(side * x, y);
            art.Fill(main, V(0, 14),
                (V(32, 9), V(51, 38), V(51, 67)),
                (V(52, 91), V(32, 105), V(0, 105)),
                (V(23, 101), V(40, 86), V(40, 67)),
                (V(40, 48), V(23, 32), V(0, 34)),
                (V(0, 28), V(0, 20), V(0, 14)));
            art.Curve(V(0, 34), V(23, 32), V(40, 48), V(40, 67), inner, 2.5f);
            art.Curve(V(40, 67), V(40, 86), V(23, 101), V(0, 101), inner, 2.5f);
        }
    }

    private static void DrawBotChocoboChick(BotWardrobeCanvas art)
    {
        var ink = WardrobeNeutral(.22f, .20f, .22f);
        var gold = art.C(1, .83f, .28f);
        // Three rounded feathers sweep back from a squat, three-quarter-view chick.
        art.Curve(new(-3, 8), new(-6, -1), new(0, -11), new(2, -6), art.C(1, .82f, .30f), 4.2f);
        art.Curve(new(1, 8), new(4, -2), new(11, -6), new(11, -1), art.C(1, .89f, .43f), 4.2f);
        art.Curve(new(5, 10), new(11, 3), new(18, 2), new(16, 7), art.C(.98f, .73f, .20f), 4);
        // Feet are separate round toes resting on the frame, not a flat orange bar.
        WardrobeEllipse(art, -10, 34, 5.2f, 3.2f, art.C(.96f, .60f, .20f));
        WardrobeEllipse(art, 10, 34, 5.2f, 3.2f, art.C(.96f, .60f, .20f));
        WardrobeEllipse(art, 1, 22, 19, 14, art.C(.84f, .55f, .16f));
        WardrobeEllipse(art, 1, 20, 18, 14, gold);
        WardrobeEllipse(art, -2, 14, 14.5f, 12.5f, gold);
        art.Curve(new(-13, 10), new(-11, 5), new(-4, 3), new(1, 5), art.C(1, .96f, .62f), 1.3f);
        WardrobeEllipse(art, 11, 25, 6.5f, 5.5f, art.C(.96f, .68f, .20f));
        art.Curve(new(8, 22), new(11, 20), new(15, 22), new(15, 24), art.C(1, .91f, .49f), 1.2f);
        art.Circle(-9, 13, 2.2f, ink); art.Circle(3, 12, 2.4f, ink);
        art.Circle(-9.6f, 12.4f, .7f, WardrobeNeutral(1, 1, 1));
        art.Circle(2.4f, 11.4f, .8f, WardrobeNeutral(1, 1, 1));
        WardrobeEllipse(art, -5, 19, 6, 3.8f, art.C(.96f, .53f, .13f));
        WardrobeEllipse(art, -6, 18, 5.5f, 2.8f, art.C(1, .71f, .25f));
        art.Curve(new(-10, 20), new(-7, 21), new(-4, 21), new(-1, 19), art.C(.72f, .39f, .12f), .8f);
    }

    private static void DrawBotWhiteMageHoodBack(BotWardrobeCanvas art)
    {
        // The loose hood drapes behind the complete head. No oval helmet shell.
        art.Fill(art.C(.65f, .57f, .63f), new(0, 5),
            (new(-27, 9), new(-43, 41), new(-57, 73)),
            (new(-62, 84), new(-43, 99), new(-27, 108)),
            (new(-14, 115), new(14, 115), new(27, 108)),
            (new(43, 99), new(62, 84), new(57, 73)),
            (new(43, 41), new(27, 9), new(0, 5)));
        art.Fill(art.C(.96f, .93f, .92f), new(0, 7),
            (new(-25, 12), new(-41, 43), new(-55, 74)),
            (new(-59, 83), new(-41, 97), new(-26, 105)),
            (new(-12, 112), new(12, 112), new(26, 105)),
            (new(41, 97), new(59, 83), new(55, 74)),
            (new(41, 43), new(25, 12), new(0, 7)));
        // A subdued rose lining is visible below and beside the jaw.
        art.Fill(art.C(.86f, .63f, .66f), new(-54, 75),
            (new(-42, 82), new(-30, 103), new(0, 109)),
            (new(30, 103), new(42, 82), new(54, 75)),
            (new(37, 78), new(-37, 78), new(-54, 75)));
    }

    private static void DrawBotWhiteMageHood(BotWardrobeCanvas art)
    {
        var red = art.C(.84f, .32f, .35f);
        var cloth = art.C(.97f, .95f, .94f);
        // Broad continuous top panel, with a smooth arch around the blue frame.
        // Keep all triangular decoration on the fabric, above the opening.
        art.Fill(cloth, new(-56, 75),
            (new(-43, 43), new(-25, 9), new(0, 7)),
            (new(25, 9), new(43, 43), new(56, 75)),
            (new(39, 57), new(23, 31), new(0, 32)),
            (new(-23, 31), new(-39, 57), new(-56, 75)));
        var draw = ImGui.GetWindowDrawList();
        draw.AddTriangleFilled(art.P(-8, 33), art.P(0, 17), art.P(8, 33), red);
        for (var side = -1; side <= 1; side += 2)
        {
            Vector2 V(float x, float y) => new(side * x, y);
            draw.AddTriangleFilled(art.P(side * 10, 33), art.P(side * 18, 23), art.P(side * 25, 43), red);
            draw.AddTriangleFilled(art.P(side * 27, 45), art.P(side * 34, 39), art.P(side * 42, 61), red);
            art.Curve(V(0, 33), V(24, 32), V(40, 59), V(55, 76), red, 2.2f);
            art.Curve(V(55, 76), V(50, 87), V(36, 98), V(27, 103), art.C(.95f, .67f, .69f), 2.2f);
            art.Curve(V(50, 75), V(49, 82), V(43, 87), V(39, 90), art.C(1, .98f, .96f), 1.2f);
        }
    }

    private static void DrawBotAetheryteCrown(BotWardrobeCanvas art)
    {
        var draw = ImGui.GetWindowDrawList();
        var gold = WardrobeNeutral(1, .82f, .39f);
        art.Oval(0, 24, 24, 6, WardrobeNeutral(.61f, .41f, .16f), 3.5f);
        // Six facets and a horizontal shoulder give this the crystal's volume,
        // rather than the flat two-triangle diamond of the first version.
        var top = art.P(0, -8); var l = art.P(-11, 8); var r = art.P(11, 8);
        var lowL = art.P(-7, 18); var lowR = art.P(7, 18); var bottom = art.P(0, 27);
        var middle = art.P(0, 9);
        var flags = draw.Flags; draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            draw.AddTriangleFilled(top, middle, l, art.C(.51f, .88f, 1));
            draw.AddTriangleFilled(top, r, middle, art.C(.75f, .95f, 1));
            draw.AddTriangleFilled(l, middle, lowL, art.C(.23f, .62f, .91f));
            draw.AddQuadFilled(middle, r, lowR, bottom, art.C(.37f, .76f, .98f));
            draw.AddTriangleFilled(middle, bottom, lowL, art.C(.28f, .68f, .94f));
        }
        finally { draw.Flags = flags; }
        art.Line(0, -8, -11, 8, art.C(.83f, .98f, 1), .9f);
        art.Line(-11, 8, 11, 8, art.C(.80f, .96f, 1), .8f);
        art.Line(0, -8, 0, 9, art.C(.92f, 1, 1), .8f);
        art.Oval(0, 26, 26, 6, gold, 2);
        WardrobeGem(art, 0, 34, 4, 5, gold, WardrobeNeutral(.72f, .49f, .19f));
    }

    private static void DrawBotMageBrimBack(BotWardrobeCanvas art, bool red)
    {
        // The red hat has a fully filled curled brim in the foreground. The old
        // elliptical underside extended beyond that curl as a stray right-hand tab.
        if (red) return;
        var draw = ImGui.GetWindowDrawList();
        const float slope = .15f;
        const float radius = 59f;
        // The complete brim is behind the head. This gives a shaded underside
        // at the sides without painting over the eyes or leaving an open gap.
        for (var i = 0; i < 48; i++)
        {
            var angle = i * MathF.Tau / 48;
            var x = MathF.Cos(angle) * radius;
            var y = 43 + slope * x + MathF.Sin(angle) * 13;
            draw.PathLineTo(art.P(x, y));
        }
        draw.PathFillConvex(art.C(.21f, .17f, .34f));
        art.Curve(new(-radius, 43 - slope * radius), new(-42, 62), new(43, 64), new(radius, 43 + slope * radius),
            art.C(.45f, .36f, .60f), 1.3f);
    }

    private static void DrawBotMageHat(BotWardrobeCanvas art, bool red)
    {
        var dark = red ? art.C(.53f, .17f, .24f) : art.C(.23f, .18f, .36f);
        var main = red ? art.C(.83f, .30f, .36f) : art.C(.37f, .29f, .55f);
        // Paint an overlapping crown, band and top surface over a closed rear
        // brim. Their shared bases are filled regions rather than thin strokes.
        if (!red)
        {
            art.Fill(dark, new(-34, 40),
                (new(-26, 16), new(-12, -12), new(2, -12)),
                (new(19, -13), new(21, 9), new(40, 7)),
                (new(30, 21), new(18, 11), new(12, 4)),
                (new(14, 19), new(30, 27), new(36, 46)),
                (new(13, 45), new(-13, 42), new(-34, 40)));
            art.Fill(main, new(-31, 38),
                (new(-23, 16), new(-10, -9), new(2, -9)),
                (new(16, -10), new(22, 12), new(35, 9)),
                (new(26, 16), new(17, 6), new(10, 1)),
                (new(11, 18), new(26, 26), new(32, 43)),
                (new(10, 42), new(-12, 40), new(-31, 38)));
            art.Curve(new(-22, 19), new(-13, 2), new(-3, -7), new(4, -6), art.C(.49f, .40f, .65f), 1.3f);
            art.Fill(WardrobeNeutral(.65f, .43f, .31f), new(-29, 28),
                (new(-9, 25), new(14, 29), new(27, 34)),
                (new(29, 36), new(30, 40), new(31, 43)),
                (new(12, 36), new(-11, 33), new(-32, 35)));
            art.Curve(new(-28, 29), new(-9, 27), new(13, 30), new(27, 35), WardrobeNeutral(.82f, .60f, .43f), 1.2f);
            art.Fill(main, new(-58, 34),
                (new(-36, 22), new(24, 33), new(58, 51)),
                (new(49, 55), new(23, 45), new(3, 40)),
                (new(-20, 35), new(-44, 42), new(-58, 39)),
                (new(-61, 38), new(-61, 35), new(-58, 34)));
            art.Curve(new(-57, 34), new(-31, 25), new(23, 35), new(57, 51), art.C(.54f, .44f, .68f), 1.3f);
            return;
        }

        // The raised brim passes below the left crown edge. Fill that joining
        // wall explicitly so the pale head frame cannot show through the hat.
        art.Fill(main, new(-33, 32),
            (new(-13, 31), new(10, 25), new(29, 24)),
            (new(29, 31), new(21, 37), new(10, 41)),
            (new(-5, 46), new(-29, 51), new(-47, 47)),
            (new(-43, 41), new(-39, 35), new(-33, 32)));
        art.Fill(dark, new(-32, 40),
            (new(-34, 27), new(-34, 9), new(-23, 11)),
            (new(-15, 12), new(-13, 20), new(-6, 19)),
            (new(7, 18), new(22, 7), new(30, 15)),
            (new(33, 23), new(32, 30), new(29, 34)),
            (new(13, 39), new(-10, 43), new(-32, 40)));
        art.Fill(main, new(-29, 38),
            (new(-31, 26), new(-31, 13), new(-23, 14)),
            (new(-15, 16), new(-13, 23), new(-5, 22)),
            (new(9, 21), new(21, 11), new(27, 17)),
            (new(30, 23), new(29, 28), new(27, 32)),
            (new(9, 37), new(-11, 40), new(-29, 38)));
        art.Fill(WardrobeNeutral(.35f, .22f, .23f), new(-30, 31),
            (new(-10, 33), new(13, 26), new(29, 23)),
            (new(30, 25), new(29, 29), new(28, 31)),
            (new(9, 35), new(-13, 40), new(-31, 37)));
        art.Fill(dark, new(-52, 44),
            (new(-34, 47), new(-9, 42), new(10, 35)),
            (new(27, 29), new(35, 15), new(48, 18)),
            (new(60, 20), new(54, 34), new(41, 41)),
            (new(19, 52), new(-28, 56), new(-49, 50)),
            (new(-53, 49), new(-55, 46), new(-52, 44)));
        art.Fill(main, new(-50, 44),
            (new(-33, 47), new(-8, 41), new(11, 34)),
            (new(29, 28), new(37, 17), new(47, 20)),
            (new(56, 22), new(51, 32), new(40, 38)),
            (new(17, 48), new(-27, 52), new(-48, 48)),
            (new(-51, 48), new(-53, 45), new(-50, 44)));
        art.Curve(new(-49, 44), new(-11, 49), new(29, 33), new(47, 20), art.C(.96f, .48f, .48f), 1.3f);
        // A broad, softly curled plume with a solid central vane and fine grooves.
        art.Fill(WardrobeNeutral(.98f, .91f, .86f), new(18, 31),
            (new(20, 7), new(32, -11), new(47, -12)),
            (new(59, -15), new(67, -7), new(69, -3)),
            (new(57, -8), new(48, -5), new(42, 0)),
            (new(57, -3), new(68, 5), new(68, 13)),
            (new(54, 5), new(40, 8), new(31, 17)),
            (new(26, 24), new(22, 29), new(18, 31)));
        art.Curve(new(19, 31), new(30, 10), new(43, -3), new(58, -7), WardrobeNeutral(.77f, .65f, .63f), 1.1f);
        art.Curve(new(32, 11), new(40, 4), new(50, 3), new(59, 6), WardrobeNeutral(.86f, .75f, .71f), .8f);
        art.Circle(19, 32, 4.2f, WardrobeNeutral(.69f, .48f, .19f));
        art.Circle(18.5f, 31, 3.2f, WardrobeNeutral(1, .84f, .43f));
    }
}
