using System.Numerics;

namespace LalaLabs;

public sealed partial class Plugin
{
    // Cloth follows the equipment dye; cream trim, foliage and metal retain their accents.
    private static uint ChristmasCream => WardrobeNeutral(1, .91f, .73f);
    private static uint ChristmasGold => WardrobeNeutral(.98f, .76f, .28f);
    private static uint ChristmasGreen => WardrobeNeutral(.24f, .62f, .37f);
    private static uint ChristmasRed => WardrobeNeutral(.88f, .26f, .33f);

    private static void DrawChristmasBell(BotWardrobeCanvas art, float x, float y, float radius)
    {
        art.Circle(x, y, radius, WardrobeNeutral(.65f, .43f, .16f));
        art.Circle(x, y - .7f, radius - .6f, ChristmasGold);
        art.Circle(x - radius * .28f, y - radius * .35f, radius * .24f, ChristmasCream);
        art.Line(x, y + 1, x, y + radius * .65f, WardrobeNeutral(.40f, .28f, .16f), 1);
        art.Circle(x, y + .8f, 1, WardrobeNeutral(.40f, .28f, .16f));
    }

    private static void DrawChristmasBow(BotWardrobeCanvas art, float x, float y, float size, uint colour, bool tails)
    {
        var fold = art.C(.65f, .22f, .28f);
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 V(float px, float py) => new(x + side * px * size, y + py * size);
            if (tails)
            {
                art.Fill(colour, V(2, 3), (V(6, 5), V(10, 12), V(15, 17)),
                    (V(11, 16), V(9, 15), V(6, 20)), (V(3, 16), V(0, 8), V(2, 3)));
                art.Curve(V(4, 6), V(6, 10), V(8, 13), V(10, 15), fold, .7f * size);
            }
            // Full, softly squared loops, with one fold rather than several sharp creases.
            art.Fill(fold, V(3, -3), (V(9, -5), V(23, -12), V(24, -7)),
                (V(25, -3), V(25, 5), V(22, 7)), (V(18, 10), V(8, 5), V(3, 4)),
                (V(2, 2), V(2, -1), V(3, -3)));
            art.Fill(colour, V(3, -4), (V(10, -5), V(22, -11), V(23, -7)),
                (V(24, -3), V(24, 3), V(21, 5)), (V(17, 7), V(8, 3), V(3, 3)),
                (V(2, 1), V(2, -2), V(3, -4)));
            art.Curve(V(6, 0), V(11, -1), V(16, -1), V(20, -3), fold, .8f * size);
        }
        art.Rect(x - 5 * size, y - 5 * size, x + 5 * size, y + 5 * size, fold, 3 * size);
        art.Rect(x - 4 * size, y - 4 * size, x + 4 * size, y + 4 * size, colour, 3 * size);
        art.Line(x - 2 * size, y - 2 * size, x - 2 * size, y + size, art.C(1, .59f, .58f), .8f * size);
    }

    private static void DrawChristmasHolly(BotWardrobeCanvas art, float x, float y, float size)
    {
        foreach (var side in new[] { -1, 1 })
        {
            Vector2 V(float px, float py) => new(x + side * px * size, y + py * size);
            art.Fill(ChristmasGreen, V(0, 1), (V(2, -3), V(3, -7), V(4, -10)),
                (V(8, -7), V(11, -8), V(15, -12)),
                (V(14, -7), V(14, -4), V(19, -2)),
                (V(14, 0), V(12, 3), V(13, 8)),
                (V(8, 5), V(5, 7), V(2, 9)), (V(3, 5), V(1, 3), V(0, 1)));
            art.Curve(V(2, 1), V(5, -1), V(10, -4), V(14, -7),
                WardrobeNeutral(.45f, .75f, .43f), .8f * size);
        }
        foreach (var offset in new[] { new Vector2(-3, 1), new Vector2(3, 1), new Vector2(0, -3) })
        {
            art.Circle(x + offset.X * size, y + offset.Y * size, 3.8f * size, ChristmasRed);
            art.Circle(x + (offset.X - .8f) * size, y + (offset.Y - 1) * size, .9f * size,
                WardrobeNeutral(1, .64f, .60f));
        }
    }

    private void DrawBotChristmasHat(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.HatColour);
        var red = art.C(.88f, .26f, .33f);
        var shadow = art.C(.64f, .19f, .27f);
        switch (appearance.Hat)
        {
            case BotHat.SantaHat:
                art.Fill(red, new(-39, 33), (new(-28, 9), new(-8, -5), new(11, -4)),
                    (new(30, -4), new(43, 9), new(45, 24)),
                    (new(44, 29), new(37, 27), new(35, 21)),
                    (new(32, 17), new(28, 15), new(24, 15)),
                    (new(25, 22), new(27, 29), new(28, 35)),
                    (new(7, 36), new(-20, 38), new(-39, 33)));
                art.Fill(art.C(.92f, .30f, .37f), new(-37, 31), (new(-27, 9), new(-7, -2), new(10, -2)),
                    (new(27, -2), new(39, 9), new(42, 22)),
                    (new(39, 22), new(36, 16), new(32, 14)),
                    (new(29, 12), new(25, 10), new(21, 10)),
                    (new(22, 17), new(24, 26), new(25, 32)),
                    (new(5, 33), new(-18, 35), new(-37, 31)));
                art.Fill(shadow, new(23, 12), (new(30, 13), new(36, 18), new(40, 24)),
                    (new(36, 23), new(33, 20), new(29, 19)),
                    (new(26, 17), new(24, 14), new(23, 12)));
                // A padded curved brim wraps the casing instead of a thin straight bar.
                art.Fill(WardrobeNeutral(.83f, .73f, .59f), new(-44, 30),
                    (new(-22, 22), new(10, 24), new(34, 29)),
                    (new(40, 30), new(40, 42), new(34, 43)),
                    (new(9, 37), new(-21, 36), new(-43, 42)),
                    (new(-47, 42), new(-48, 33), new(-44, 30)));
                art.Fill(ChristmasCream, new(-43, 29), (new(-22, 23), new(10, 24), new(34, 29)),
                    (new(38, 30), new(38, 39), new(34, 40)),
                    (new(9, 35), new(-21, 34), new(-43, 40)),
                    (new(-46, 39), new(-46, 32), new(-43, 29)));
                art.Circle(44, 25, 10.5f, WardrobeNeutral(.83f, .73f, .59f));
                art.Circle(44, 24, 9.5f, ChristmasCream);
                art.Curve(new(38, 21), new(39, 16), new(45, 15), new(49, 20), WardrobeNeutral(1, .98f, .89f), 1.2f);
                break;
            case BotHat.ReindeerAntlers:
                foreach (var side in new[] { -1, 1 })
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    var brown = art.C(.66f, .44f, .28f);
                    art.Fill(brown, V(27, 36), (V(37, 22), V(44, 22), V(44, 28)),
                        (V(43, 37), V(35, 41), V(27, 36)));
                    art.Curve(V(32, 34), V(36, 28), V(39, 28), V(40, 29), ChristmasCream, 3);
                    art.Curve(V(20, 29), V(22, 15), V(29, 3), V(30, -9), brown, 7);
                    art.Curve(V(26, 9), V(20, 5), V(18, 2), V(16, -2), brown, 6);
                    art.Curve(V(29, 1), V(34, 0), V(38, -3), V(40, -6), brown, 6);
                    art.Circle(side * 30, -9, 3.5f, brown);
                    art.Circle(side * 16, -2, 3, brown);
                    art.Circle(side * 40, -6, 3, brown);
                    art.Curve(V(20, 26), V(23, 13), V(28, 4), V(30, -7), art.C(.86f, .64f, .40f), 1.3f);
                }
                art.Curve(new(-32, 37), new(-20, 26), new(20, 26), new(32, 37), art.C(.45f, .29f, .20f), 5);
                art.Curve(new(-31, 36), new(-20, 27), new(20, 27), new(31, 36), art.C(.77f, .54f, .32f), 3);
                break;
            case BotHat.ElfHat:
                art.Fill(art.C(.20f, .47f, .31f), new(-37, 33),
                    (new(-23, 7), new(1, -9), new(20, -7)),
                    (new(38, -7), new(49, 7), new(50, 21)),
                    (new(46, 23), new(42, 20), new(40, 16)),
                    (new(35, 10), new(29, 9), new(23, 9)),
                    (new(26, 17), new(29, 27), new(30, 35)),
                    (new(8, 37), new(-17, 35), new(-37, 33)));
                art.Fill(art.C(.31f, .69f, .42f), new(-34, 31),
                    (new(-21, 8), new(3, -6), new(20, -5)),
                    (new(35, -5), new(44, 7), new(47, 18)),
                    (new(43, 16), new(41, 12), new(37, 10)),
                    (new(32, 7), new(25, 5), new(19, 6)),
                    (new(23, 15), new(26, 25), new(27, 32)),
                    (new(7, 34), new(-15, 33), new(-34, 31)));
                art.Fill(red, new(-40, 40), (new(-41, 34), new(-44, 20), new(-38, 23)),
                    (new(-33, 25), new(-31, 34), new(-26, 29)),
                    (new(-20, 19), new(-17, 17), new(-11, 25)),
                    (new(-6, 32), new(-3, 32), new(2, 25)),
                    (new(8, 18), new(12, 19), new(17, 27)),
                    (new(22, 34), new(26, 31), new(31, 28)),
                    (new(35, 27), new(36, 35), new(35, 41)),
                    (new(10, 36), new(-17, 37), new(-40, 40)));
                DrawChristmasBell(art, 49, 23, 6.5f);
                break;
            case BotHat.HollyCrown:
                art.Curve(new(-38, 37), new(-24, 24), new(24, 24), new(38, 37), ChristmasGreen, 7);
                DrawChristmasHolly(art, -29, 31, .95f);
                DrawChristmasHolly(art, 29, 31, .95f);
                DrawChristmasBow(art, 0, 20, .9f, red, true);
                break;
            case BotHat.PuddingHat:
                art.Fill(art.C(.40f, .26f, .21f), new(-37, 34),
                    (new(-40, -2), new(40, -2), new(37, 34)),
                    (new(18, 39), new(-18, 39), new(-37, 34)));
                art.Fill(art.C(.52f, .35f, .26f), new(-35, 32),
                    (new(-36, 1), new(36, 1), new(35, 32)),
                    (new(18, 35), new(-18, 35), new(-35, 32)));
                art.Fill(ChristmasCream, new(-37, 17), (new(-30, -3), new(30, -3), new(37, 17)),
                    (new(38, 24), new(31, 24), new(28, 17)),
                    (new(24, 11), new(22, 14), new(20, 19)),
                    (new(17, 26), new(10, 24), new(9, 18)),
                    (new(8, 11), new(3, 11), new(1, 18)),
                    (new(0, 26), new(-8, 25), new(-10, 18)),
                    (new(-12, 12), new(-17, 14), new(-20, 18)),
                    (new(-26, 25), new(-29, 16), new(-33, 19)),
                    (new(-36, 22), new(-39, 22), new(-37, 17)));
                DrawChristmasHolly(art, 0, 3, 1);
                break;
            case BotHat.ChristmasTreeHat:
                for (var tier = 2; tier >= 0; tier--)
                {
                    var y = 2 + tier * 11;
                    var width = 18 + tier * 10;
                    art.Fill(art.C(.18f, .46f, .29f), new(0, y - 8),
                        (new(9, y - 2), new(width + 1, y + 3), new(width, y + 8)),
                        (new(width, y + 16), new(-width, y + 16), new(-width, y + 8)),
                        (new(-width - 1, y + 3), new(-9, y - 2), new(0, y - 8)));
                    art.Fill(art.C(.29f, .63f, .37f), new(0, y - 8),
                        (new(9, y - 2), new(width, y + 3), new(width - 1, y + 7)),
                        (new(width - 4, y + 12), new(-width + 4, y + 12), new(-width + 1, y + 7)),
                        (new(-width, y + 3), new(-9, y - 2), new(0, y - 8)));
                }
                // A small five-point star remains clear at picker size.
                var points = new Vector2[10];
                for (var i = 0; i < points.Length; i++)
                {
                    var angle = -MathF.PI / 2 + i * MathF.PI / 5;
                    var radius = i % 2 == 0 ? 9 : 4.5f;
                    points[i] = new(MathF.Cos(angle) * radius, -4 + MathF.Sin(angle) * radius);
                }
                art.Fill(ChristmasGold, points[0], points.Skip(1).Append(points[0]).Select(p => (p, p, p)).ToArray());
                foreach (var bauble in new[] { (-14f, 14f, WardrobeNeutral(.35f, .75f, .94f)), (12f, 20f, ChristmasGold),
                    (-20f, 33f, ChristmasRed), (20f, 35f, WardrobeNeutral(.35f, .75f, .94f)) })
                {
                    art.Circle(bauble.Item1, bauble.Item2 + .7f, 6, WardrobeNeutral(.18f, .37f, .25f));
                    art.Circle(bauble.Item1, bauble.Item2, 5.6f, bauble.Item3);
                    art.Circle(bauble.Item1 - 1.5f, bauble.Item2 - 1.5f, 1.4f, ChristmasCream);
                }
                break;
        }
    }

    private void DrawBotChristmasAccessory(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.AccessoryColour);
        var red = art.C(.88f, .26f, .33f);
        var shadow = art.C(.64f, .19f, .27f);
        switch (appearance.Accessory)
        {
            case BotAccessory.WinterScarf:
                art.Fill(shadow, new(17, 106), (new(24, 104), new(30, 108), new(32, 115)),
                    (new(34, 123), new(38, 129), new(41, 133)),
                    (new(35, 138), new(29, 140), new(23, 138)),
                    (new(20, 129), new(18, 116), new(17, 106)));
                art.Fill(red, new(19, 107), (new(25, 106), new(28, 110), new(30, 116)),
                    (new(32, 124), new(36, 130), new(38, 132)),
                    (new(34, 135), new(29, 137), new(25, 135)),
                    (new(22, 127), new(21, 116), new(19, 107)));
                art.Fill(ChristmasCream, new(22, 118), (new(25, 118), new(29, 117), new(31, 115)),
                    (new(32, 118), new(33, 121), new(34, 123)),
                    (new(31, 126), new(27, 128), new(24, 128)),
                    (new(23, 125), new(22, 121), new(22, 118)));
                for (var i = 0; i < 4; i++)
                    art.Line(25 + i * 4, 136 - i, 27 + i * 4, 142 - i, red, 2);
                // Filled fabric stripes follow both edges of the broad padded collar.
                art.Fill(WardrobeNeutral(.80f, .69f, .56f), new(-33, 98),
                    (new(-15, 102), new(15, 102), new(33, 98)),
                    (new(36, 103), new(36, 112), new(31, 115)),
                    (new(14, 121), new(-14, 121), new(-31, 115)),
                    (new(-36, 112), new(-36, 103), new(-33, 98)));
                art.Fill(ChristmasCream, new(-32, 98), (new(-14, 102), new(14, 102), new(32, 98)),
                    (new(35, 103), new(34, 110), new(30, 112)),
                    (new(14, 118), new(-14, 118), new(-30, 112)),
                    (new(-34, 110), new(-35, 103), new(-32, 98)));
                foreach (var x in new[] { -27, -11, 5, 21 })
                {
                    var top = 101 - MathF.Pow(x / 33f, 2) * 3;
                    var bottom = 117 - MathF.Pow(x / 33f, 2) * 5;
                    art.Fill(red, new(x - 3, top), (new(x - 1, top + 1), new(x + 2, top + 1), new(x + 4, top)),
                        (new(x + 3, top + 5), new(x + 3, bottom - 3), new(x + 4, bottom)),
                        (new(x + 1, bottom + 1), new(x - 2, bottom), new(x - 4, bottom - 1)),
                        (new(x - 4, bottom - 4), new(x - 4, top + 3), new(x - 3, top)));
                }
                break;
            case BotAccessory.JingleBellCollar:
                art.Curve(new(-25, 100), new(-12, 106), new(12, 106), new(25, 100), shadow, 7);
                art.Curve(new(-25, 99), new(-12, 105), new(12, 105), new(25, 99), red, 5);
                foreach (var x in new[] { -19, 0, 19 }) DrawChristmasBell(art, x, x == 0 ? 112 : 109, 5.5f);
                break;
            case BotAccessory.PresentBow:
                DrawChristmasBow(art, 0, 109, 1.35f, red, true);
                break;
            case BotAccessory.SantaCapelet:
                foreach (var side in new[] { -1, 1 })
                {
                    Vector2 V(float x, float y) => new(side * x, y);
                    art.Fill(shadow, V(2, 100), (V(16, 99), V(24, 97), V(28, 104)),
                        (V(31, 110), V(36, 114), V(39, 115)),
                        (V(34, 125), V(12, 123), V(2, 100)));
                    art.Fill(red, V(3, 100), (V(17, 100), V(23, 99), V(26, 105)),
                        (V(28, 109), V(32, 113), V(35, 115)),
                        (V(28, 121), V(12, 119), V(3, 100)));
                    art.Curve(V(5, 107), V(13, 118), V(28, 124), V(37, 115), ChristmasCream, 5);
                }
                DrawChristmasBell(art, 0, 101, 5);
                break;
            case BotAccessory.CandyCanePin:
                // Broad stripes keep the hook readable at mini-bot scale.
                art.Curve(new(16, 124), new(20, 117), new(23, 110), new(25, 104), shadow, 7);
                art.Curve(new(16, 124), new(20, 117), new(23, 110), new(25, 104), ChristmasCream, 5);
                art.Curve(new(25, 104), new(31, 91), new(12, 91), new(14, 104), ChristmasCream, 5);
                art.Line(17, 122, 18.5f, 119, red, 5);
                art.Line(21, 114, 22.5f, 111, red, 5);
                art.Curve(new(25, 103), new(27, 99), new(25, 97), new(23, 96), red, 5);
                art.Curve(new(16, 97), new(14, 98), new(14, 100), new(14, 102), red, 5);
                DrawChristmasBow(art, 22, 111, .45f, ChristmasGreen, true);
                break;
            case BotAccessory.StockingSatchel:
                art.Curve(new(-25, 99), new(-11, 111), new(9, 119), new(32, 112), WardrobeNeutral(.40f, .28f, .21f), 6);
                art.Curve(new(-25, 98), new(-11, 110), new(9, 117), new(32, 111), WardrobeNeutral(.70f, .51f, .34f), 4);
                art.Fill(shadow, new(23, 114), (new(28, 113), new(39, 111), new(44, 113)),
                    (new(43, 120), new(43, 124), new(48, 127)),
                    (new(57, 133), new(49, 140), new(39, 138)),
                    (new(28, 140), new(26, 135), new(25, 127)),
                    (new(24, 122), new(24, 117), new(23, 114)));
                art.Fill(red, new(25, 115), (new(30, 114), new(38, 113), new(42, 114)),
                    (new(41, 121), new(42, 126), new(47, 129)),
                    (new(52, 133), new(47, 137), new(39, 136)),
                    (new(30, 138), new(29, 133), new(27, 126)),
                    (new(26, 121), new(26, 118), new(25, 115)));
                art.Fill(WardrobeNeutral(.82f, .72f, .59f), new(21, 108),
                    (new(27, 106), new(38, 104), new(46, 106)),
                    (new(48, 108), new(49, 115), new(46, 117)),
                    (new(36, 119), new(29, 120), new(22, 119)),
                    (new(19, 117), new(18, 111), new(21, 108)));
                art.Fill(ChristmasCream, new(22, 108), (new(29, 107), new(38, 105), new(45, 107)),
                    (new(47, 109), new(47, 113), new(45, 115)),
                    (new(36, 117), new(29, 118), new(23, 117)),
                    (new(20, 116), new(20, 110), new(22, 108)));
                break;
            case BotAccessory.GingerbreadBadge:
                // One biscuit silhouette and a complete icing border, rather than stick limbs.
                void Biscuit(float size, uint colour)
                {
                    Vector2 V(float x, float y) => new(18 + x * size, 114 + y * size);
                    art.Fill(colour, V(0, -18), (V(9, -18), V(10, -8), V(5, -6)),
                        (V(7, -5), V(10, -6), V(13, -5)),
                        (V(20, -2), V(17, 4), V(12, 3)),
                        (V(9, 2), V(8, 1), V(7, 3)),
                        (V(8, 7), V(12, 10), V(12, 14)),
                        (V(12, 21), V(4, 21), V(2, 14)),
                        (V(0, 8), V(0, 8), V(-2, 14)),
                        (V(-4, 21), V(-12, 21), V(-12, 14)),
                        (V(-12, 10), V(-8, 7), V(-7, 3)),
                        (V(-8, 1), V(-9, 2), V(-12, 3)),
                        (V(-17, 4), V(-20, -2), V(-13, -5)),
                        (V(-10, -6), V(-7, -5), V(-5, -6)),
                        (V(-10, -8), V(-9, -18), V(0, -18)));
                }
                Biscuit(1, art.C(.48f, .30f, .19f));
                Biscuit(.92f, ChristmasCream);
                Biscuit(.80f, art.C(.73f, .48f, .28f));
                art.Circle(15.7f, 104, .9f, ChristmasCream); art.Circle(20.3f, 104, .9f, ChristmasCream);
                art.Curve(new(16, 107), new(17, 109), new(19, 109), new(20, 107), ChristmasCream, .9f);
                art.Circle(18, 114, 1.8f, ChristmasRed); art.Circle(18, 120, 1.8f, ChristmasGreen);
                break;
            case BotAccessory.FestiveLights:
                art.Curve(new(-35, 98), new(-20, 110), new(20, 110), new(35, 98), WardrobeNeutral(.13f, .25f, .25f), 2.2f);
                var colours = new[] { ChristmasRed, ChristmasGold, ChristmasGreen, WardrobeNeutral(.34f, .75f, .96f), ChristmasRed };
                for (var i = 0; i < 5; i++)
                {
                    var x = -32 + i * 16;
                    var y = i is 0 or 4 ? 100 : i == 2 ? 107 : 105;
                    art.Rect(x - 2.5f, y - 1, x + 2.5f, y + 4, WardrobeNeutral(.20f, .32f, .30f), 1.5f);
                    WardrobeEllipse(art, x, y + 8.5f, 6.1f, 7.5f, WardrobeNeutral(.18f, .29f, .29f));
                    WardrobeEllipse(art, x, y + 8, 5.5f, 7, colours[i]);
                    art.Curve(new(x - 2, y + 5), new(x - 3, y + 6), new(x - 3, y + 8), new(x - 2, y + 9), ChristmasCream, 1.1f);
                }
                break;
        }
    }
}
