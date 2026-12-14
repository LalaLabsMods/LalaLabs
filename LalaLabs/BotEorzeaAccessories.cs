using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static void DrawBotMoogleWings(Vector2 origin, float scale, int colour)
    {
        var art = new BotWardrobeCanvas(origin, scale, colour);
        for (var side = -1; side <= 1; side += 2)
        {
            Vector2 V(float x, float y) => new(side * x, y);
            art.Fill(art.C(.75f, .64f, .80f), V(22, 107),
                (V(32, 101), V(43, 95), V(53, 100)),
                (V(61, 105), V(53, 112), V(43, 110)),
                (V(52, 118), V(43, 121), V(36, 115)),
                (V(41, 124), V(29, 123), V(22, 115)));
            art.Fill(art.C(.98f, .91f, .99f), V(23, 107),
                (V(34, 102), V(44, 98), V(52, 101)),
                (V(57, 105), V(50, 109), V(40, 107)),
                (V(49, 115), V(43, 118), V(34, 112)),
                (V(39, 121), V(29, 120), V(23, 114)));
            art.Curve(V(28, 108), V(35, 103), V(43, 101), V(48, 103), art.C(1, .98f, 1), 1.2f);
        }
    }

    private void DrawBotEorzeaAccessory(Vector2 origin, float scale, BotAppearance appearance)
    {
        var art = new BotWardrobeCanvas(origin, scale, appearance.AccessoryColour);
        var draw = ImGui.GetWindowDrawList();
        var ink = WardrobeNeutral(.22f, .25f, .30f);
        var gold = WardrobeNeutral(1, .80f, .34f);
        var goldDark = WardrobeNeutral(.63f, .43f, .16f);
        var white = WardrobeNeutral(1, .97f, .90f);
        switch (appearance.Accessory)
        {
            case BotAccessory.NamazuBell:
                art.Curve(new(-25, 99), new(-15, 109), new(15, 109), new(25, 99), art.C(.53f, .20f, .20f), 5);
                art.Curve(new(-24, 99), new(-13, 107), new(13, 107), new(24, 99), art.C(.92f, .38f, .25f), 3);
                art.Circle(0, 108, 3.7f, goldDark);
                art.Circle(0, 108, 2.4f, gold);
                WardrobeEllipse(art, 0, 119, 13, 11, art.C(.67f, .45f, .15f));
                WardrobeEllipse(art, 0, 118, 12, 10, art.C(1, .80f, .30f));
                art.Curve(new(-10, 116), new(-5, 112), new(5, 112), new(10, 116), art.C(1, .94f, .64f), 2);
                art.Line(-11, 119, 11, 119, art.C(.73f, .51f, .18f), 1.4f);
                art.Circle(0, 122, 2.2f, ink);
                art.Line(0, 122, 0, 127, ink, 1.5f);
                break;
            case BotAccessory.PostmoogleSatchel:
                art.Curve(new(-24, 100), new(-10, 104), new(9, 113), new(29, 118), art.C(.43f, .18f, .21f), 6);
                art.Curve(new(-24, 99), new(-10, 103), new(9, 112), new(29, 117), art.C(.83f, .36f, .36f), 4);
                art.Rect(-8, 104, 0, 110, goldDark, 2);
                art.Rect(-6, 105, -2, 109, gold, 1);
                art.Rect(15, 107, 44, 130, art.C(.43f, .18f, .23f), 5);
                art.Rect(16, 108, 43, 129, art.C(.80f, .32f, .35f), 4);
                art.Rect(19, 101, 40, 112, white, 1);
                art.Line(19, 102, 29.5f, 108, WardrobeNeutral(.68f, .58f, .58f));
                art.Line(40, 102, 29.5f, 108, WardrobeNeutral(.68f, .58f, .58f));
                art.Circle(29.5f, 108, 1.6f, art.C(.80f, .32f, .35f));
                art.Rect(15, 111, 44, 120, art.C(.95f, .47f, .46f), 3);
                art.Rect(28, 117, 33, 123, goldDark, 2);
                art.Circle(30.5f, 119, 1.7f, gold);
                break;
            case BotAccessory.TonberryLantern:
                art.Curve(new(-24, 100), new(-9, 105), new(8, 105), new(28, 100), art.C(.48f, .33f, .21f), 3);
                art.Rect(-3, 102, 3, 107, goldDark, 1);
                art.Rect(-1, 103, 1, 106, gold, 1);
                art.Curve(new(28, 101), new(33, 101), new(33, 105), new(36, 105), goldDark, 2);
                art.Oval(38, 106, 4, 5, art.C(.95f, .73f, .34f), 1.5f);
                for (var layer = 3; layer >= 1; layer--)
                    art.Circle(38, 122, 9 + layer * 3, WardrobeNeutral(1, .65f, .20f, .025f));
                art.Rect(27, 112, 49, 132, art.C(.42f, .29f, .17f), 2);
                art.Rect(29, 114, 47, 130, art.C(1, .77f, .32f), 1);
                art.Rect(32, 116, 44, 128, art.C(1, .92f, .64f), 1);
                art.Line(38, 113, 38, 131, art.C(.57f, .39f, .19f), 2);
                draw.AddTriangleFilled(art.P(25, 113), art.P(38, 106), art.P(51, 113), art.C(.75f, .52f, .25f));
                art.Line(28, 131, 48, 131, goldDark, 2);
                break;
            case BotAccessory.AdventurerPlate:
                art.Rect(-21, 103, 21, 123, art.C(.46f, .33f, .21f), 4);
                art.Rect(-20, 104, 20, 122, art.C(.88f, .68f, .38f), 3);
                art.Rect(-17, 107, 17, 119, WardrobeNeutral(.26f, .35f, .42f), 2);
                art.Rect(-15, 109, 15, 117, art.C(.78f, .70f, .51f), 1);
                art.Line(-11, 111, 10, 111, art.C(.47f, .38f, .24f));
                art.Line(-11, 114, 5, 114, art.C(.47f, .38f, .24f));
                art.Circle(-18, 106, 1, gold); art.Circle(18, 120, 1, gold);
                break;
            case BotAccessory.JobStone:
                art.Curve(new(-19, 99), new(-15, 106), new(-8, 109), new(0, 113), WardrobeNeutral(.42f, .32f, .26f), 2);
                art.Curve(new(19, 99), new(15, 106), new(8, 109), new(0, 113), WardrobeNeutral(.42f, .32f, .26f), 2);
                WardrobeGem(art, 0, 117, 10, 12, art.C(1, .53f, .47f), art.C(.71f, .22f, .29f));
                art.Curve(new(-3, 113), new(-1, 110), new(3, 111), new(4, 115), art.C(1, .83f, .70f), 1);
                break;
            case BotAccessory.MeteorBadge:
                // A dark metal edge and three separate swept flame tips retain
                // the meteor silhouette instead of reading as an orange button.
                art.Fill(art.C(.30f, .15f, .20f), new(5, 108),
                    (new(12, 101), new(26, 100), new(34, 94)),
                    (new(30, 103), new(23, 108), new(19, 110)),
                    (new(26, 107), new(31, 106), new(35, 103)),
                    (new(31, 110), new(25, 114), new(21, 116)),
                    (new(26, 115), new(28, 114), new(31, 113)),
                    (new(25, 122), new(14, 124), new(5, 121)));
                art.Fill(art.C(.90f, .27f, .21f), new(8, 109),
                    (new(15, 104), new(25, 102), new(30, 98)),
                    (new(25, 106), new(19, 109), new(16, 113)),
                    (new(24, 111), new(28, 109), new(30, 107)),
                    (new(26, 113), new(20, 116), new(17, 118)),
                    (new(22, 118), new(25, 117), new(27, 116)),
                    (new(22, 121), new(15, 122), new(8, 120)));
                art.Curve(new(13, 107), new(18, 104), new(25, 103), new(30, 98), art.C(1, .55f, .31f), 1);
                art.Circle(5, 114, 10.5f, art.C(.30f, .15f, .20f));
                art.Circle(5, 113.5f, 8.7f, art.C(.96f, .34f, .26f));
                art.Circle(6, 114.5f, 6.6f, art.C(.68f, .13f, .16f));
                art.Curve(new(-1, 115), new(-3, 108), new(4, 105), new(9, 109), art.C(1, .58f, .36f), 1.3f);
                break;
            case BotAccessory.DalamudPendant:
                art.Curve(new(-17, 100), new(-10, 105), new(-6, 108), new(0, 109), WardrobeNeutral(.37f, .33f, .35f), 2);
                art.Curve(new(17, 100), new(10, 105), new(6, 108), new(0, 109), WardrobeNeutral(.37f, .33f, .35f), 2);
                art.Circle(0, 108, 3, WardrobeNeutral(.64f, .55f, .48f));
                art.Circle(0, 118, 11, WardrobeNeutral(.22f, .26f, .32f));
                art.Circle(0, 118, 9, art.C(.94f, .39f, .39f));
                art.Circle(-2, 115, 4, art.C(.67f, .22f, .28f));
                art.Circle(4, 121, 2.5f, art.C(.64f, .20f, .25f));
                art.Circle(-4, 121, 1.5f, art.C(.72f, .24f, .28f));
                art.Oval(0, 118, 11, 11, WardrobeNeutral(.63f, .57f, .58f), 1.5f);
                break;
            case BotAccessory.CarbuncleJewel:
                WardrobeGem(art, 0, 43, 7, 10, art.C(1, .45f, .48f), art.C(.72f, .17f, .29f));
                break;
            case BotAccessory.FatCatScarf:
                art.Fill(art.C(.73f, .60f, .52f), new(-28, 98),
                    (new(-14, 102), new(14, 102), new(29, 98)),
                    (new(32, 101), new(32, 108), new(27, 113)),
                    (new(11, 119), new(-13, 118), new(-28, 112)),
                    (new(-31, 108), new(-31, 102), new(-28, 98)));
                art.Fill(art.C(1, .91f, .79f), new(-27, 99),
                    (new(-13, 104), new(13, 104), new(28, 99)),
                    (new(30, 102), new(30, 107), new(26, 111)),
                    (new(10, 116), new(-12, 115), new(-27, 110)),
                    (new(-29, 107), new(-29, 102), new(-27, 99)));
                art.Fill(art.C(.95f, .62f, .32f), new(-27, 99),
                    (new(-22, 101), new(-18, 102), new(-15, 102)),
                    (new(-18, 110), new(-23, 111), new(-28, 108)),
                    (new(-29, 104), new(-29, 101), new(-27, 99)));
                art.Curve(new(-15, 105), new(-5, 107), new(9, 107), new(16, 104), art.C(1, .97f, .88f), 1.3f);
                art.Fill(art.C(.76f, .61f, .54f), new(17, 100),
                    (new(31, 98), new(38, 110), new(39, 124)),
                    (new(40, 135), new(22, 137), new(20, 128)),
                    (new(18, 118), new(20, 108), new(17, 100)));
                art.Fill(art.C(1, .93f, .83f), new(19, 101),
                    (new(30, 100), new(36, 112), new(37, 124)),
                    (new(38, 132), new(24, 134), new(22, 127)),
                    (new(20, 116), new(22, 108), new(19, 101)));
                art.Fill(art.C(.98f, .67f, .36f), new(19, 101),
                    (new(27, 99), new(32, 104), new(34, 112)),
                    (new(28, 114), new(24, 110), new(22, 107)),
                    (new(21, 105), new(20, 103), new(19, 101)));
                var pink = art.C(.92f, .54f, .62f);
                WardrobeEllipse(art, 29, 126, 4.4f, 3.7f, pink);
                WardrobeEllipse(art, 23.7f, 121.7f, 1.8f, 2.2f, pink);
                WardrobeEllipse(art, 28.6f, 119.5f, 1.8f, 2.2f, pink);
                WardrobeEllipse(art, 33.5f, 121.2f, 1.8f, 2.2f, pink);
                break;
            case BotAccessory.QuestBadge:
                art.Fill(art.C(.39f, .29f, .17f), new(18, 98),
                    (new(33, 98), new(35, 113), new(26, 119)),
                    (new(22, 122), new(20, 124), new(18, 127)),
                    (new(16, 124), new(14, 122), new(10, 119)),
                    (new(1, 113), new(3, 98), new(18, 98)));
                WardrobeEllipse(art, 18, 110, 11.6f, 12, art.C(1, .89f, .53f));
                WardrobeEllipse(art, 18, 110, 9.8f, 10.3f, art.C(.91f, .61f, .18f));
                WardrobeEllipse(art, 17, 108.5f, 8.2f, 8.5f, art.C(.99f, .76f, .29f));
                art.Curve(new(10, 110), new(8, 102), new(21, 97), new(26, 106), art.C(1, .97f, .75f), 1.3f);
                // A tiny slanted AA stroke changes coverage on every bobbing
                // frame. Use a pixel-aligned filled glyph with fixed dimensions,
                // without a competing shadow stroke or internal AA fringe.
                var stemWidth = Math.Max(2, MathF.Round(3 * scale));
                var stemHeight = Math.Max(4, MathF.Round(8 * scale));
                var stem = SnapToPixel(art.P(18, 103) - new Vector2(stemWidth / 2, 0));
                var glyphFlags = draw.Flags;
                draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
                try
                {
                    draw.AddRectFilled(stem, stem + new Vector2(stemWidth, stemHeight), white);
                    var dotSize = Math.Max(2, MathF.Round(3 * scale));
                    var dot = SnapToPixel(new Vector2(stem.X + (stemWidth - dotSize) / 2,
                        stem.Y + stemHeight + Math.Max(1, MathF.Round(2 * scale))));
                    draw.AddRectFilled(dot, dot + new Vector2(dotSize), white);
                }
                finally { draw.Flags = glyphFlags; }
                break;
            case BotAccessory.LimitBreakDisplay:
                art.Rect(-22, 104, 22, 121, WardrobeNeutral(.21f, .29f, .36f), 4);
                art.Rect(-21, 105, 21, 120, WardrobeNeutral(.43f, .57f, .62f), 3);
                art.Rect(-19, 107, 19, 118, WardrobeNeutral(.10f, .17f, .22f), 2);
                var cycle = (float)(ImGui.GetTime() % 4.5 / 4.5);
                for (var bar = 0; bar < 3; bar++)
                {
                    var x = -17 + bar * 12;
                    art.Rect(x, 110, x + 10, 115, art.C(.43f, .33f, .17f), 1.5f);
                    var fill = Math.Clamp(cycle * 3 - bar, 0, 1);
                    if (fill < .02f) continue;
                    art.Rect(x, 110, x + 10 * fill, 115, art.C(1, .79f, .28f), 1.5f);
                    art.Line(x + .5f, 111, x + Math.Max(.5f, 9 * fill), 111, art.C(1, .96f, .65f), .8f);
                }
                break;
        }
    }
}
