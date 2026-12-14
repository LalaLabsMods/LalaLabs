using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static Vector2 PaperPlanePosition(float time)
    {
        if (time < .5f) return new(-145, 30);
        if (time < 3.0f)
        {
            var t = (time - .5f) / 2.5f;
            return Vector2.Lerp(new(-145, 30), new(145, 12), t) + new Vector2(0, -MathF.Sin(t * MathF.PI) * 14);
        }
        if (time < 4.2f) return new(145, 12);
        if (time < 5.65f)
        {
            var t = GlassEase((time - 4.2f) / 1.45f);
            return Vector2.Lerp(new(145, 12), new(43, 61), t);
        }
        return Vector2.Lerp(new(43, 61), new(155, 118), GlassEase((time - 5.65f) / 1.3f));
    }

    private void DrawPlayfulProps(IdleAction action, Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        switch (action)
        {
            case IdleAction.TinySneeze:
                var burst = (time - 1.7f) / .7f;
                if (burst is >= 0 and <= 1)
                    for (var i = 0; i < (compact ? 3 : 5); i++)
                    {
                        var angle = -.7f + i * .35f;
                        var distance = 25 + burst * 48;
                        var point = At(8 + MathF.Cos(angle) * distance, 77 + MathF.Sin(angle) * distance);
                        var colour = ImGui.GetColorU32(Accent with { W = (1 - burst) * .7f });
                        var radius = (1.5f + i % 2) * scale;
                        draw.AddQuadFilled(point - new Vector2(0, radius), point + new Vector2(radius, 0),
                            point + new Vector2(0, radius), point - new Vector2(radius, 0), colour);
                    }
                break;
            case IdleAction.Bubblegum:
                var pop = (time - 3.05f) / .5f;
                if (pop is >= 0 and <= 1)
                    for (var i = 0; i < 8; i++)
                    {
                        var angle = i * MathF.Tau / 8;
                        var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                        var point = At(0, 77) + direction * ((23 + pop * 17) * scale);
                        draw.AddLine(point, point + direction * (5 * (1 - pop) * scale),
                            Tint(1, .68f, .82f, 1 - pop), 1.6f * scale);
                    }
                break;
            case IdleAction.BalanceWobble:
                if (time is > .65f and < 2.8f && !compact)
                {
                    var side = WobbleAngle(time) > 0 ? 1 : -1;
                    var fade = MathF.Abs(WobbleAngle(time));
                    draw.AddBezierCubic(At(side * 64, 60), At(side * 73, 68), At(side * 72, 78), At(side * 65, 84),
                        ImGui.GetColorU32(Accent with { W = fade }), 1.5f * scale);
                }
                break;
            case IdleAction.PaperPlane when !compact:
                DrawBotPaperPlane(draw, origin, scale, time);
                break;
            case IdleAction.MagnetTrouble when !compact:
                DrawBotMagnet(draw, origin, scale, time);
                break;
            case IdleAction.BatterySnack:
                DrawBotBatterySnack(draw, origin, scale, time, compact);
                break;
        }
    }

    private void DrawBotPaperPlane(ImDrawListPtr draw, Vector2 origin, float scale, float time)
    {
        var position = PaperPlanePosition(time);
        var velocity = PaperPlanePosition(time + .02f) - PaperPlanePosition(time - .02f);
        var angle = velocity.LengthSquared() > .0001f ? MathF.Atan2(velocity.Y, velocity.X) : 0;
        var cosine = MathF.Cos(angle); var sine = MathF.Sin(angle);
        var fade = ActionEnvelope(time, PaperPlaneDuration, .35f);
        Vector2 At(float x, float y) => origin + (position + new Vector2(x * cosine - y * sine, x * sine + y * cosine)) * scale;
        // One folded silhouette with a shaded lower wing and a fine centre fold.
        var flags = draw.Flags; draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        try
        {
            draw.AddTriangleFilled(At(12, 0), At(-12, -8), At(-5, 0), Tint(.86f, .94f, 1, fade));
            draw.AddTriangleFilled(At(12, 0), At(-5, 0), At(-9, 9), Tint(.51f, .69f, .84f, fade));
            draw.AddTriangleFilled(At(-5, 0), At(-12, -8), At(-9, 9), Tint(.69f, .83f, .94f, fade));
        }
        finally { draw.Flags = flags; }
        draw.AddLine(At(-5, 0), At(12, 0), Tint(1, .99f, .94f, fade), scale);
        var impact = GlassTap(time, 5.65f, .3f);
        if (impact > 0)
            for (var i = 0; i < 3; i++)
            {
                var point = origin + new Vector2(43 + i * 4, 51 - i * 5) * scale;
                draw.AddLine(point, point + new Vector2(2, -4) * scale, Tint(1, .88f, .53f, impact), scale);
            }
    }

    private void DrawBotMagnet(ImDrawListPtr draw, Vector2 origin, float scale, float time)
    {
        var entrance = GlassEase((time - .4f) / .9f);
        var retreat = GlassEase((time - 4.4f) / .75f);
        var fade = entrance * (1 - retreat);
        if (fade <= .001f) return;
        var center = origin + new Vector2(116 - 26 * entrance + 35 * retreat, 60 + MathF.Sin(time * 1.5f) * 2) * scale;
        // A sideways horseshoe, with its two metal poles facing the fin.
        Vector2 At(float x, float y) => center + new Vector2(x, y) * scale;
        draw.AddBezierCubic(At(-8, -9), At(13, -11), At(13, 11), At(-8, 9), Tint(.50f, .20f, .27f, fade), 8 * scale);
        draw.AddBezierCubic(At(-8, -9), At(11, -10), At(11, 10), At(-8, 9), Tint(.96f, .43f, .46f, fade), 6 * scale);
        draw.AddRectFilled(At(-12, -12), At(-5, -6), Tint(.76f, .87f, .94f, fade), 1.5f * scale);
        draw.AddRectFilled(At(-12, 6), At(-5, 12), Tint(.76f, .87f, .94f, fade), 1.5f * scale);
        var pull = MagnetPull(time);
        if (pull > .05f)
            for (var i = 0; i < 3; i++)
            {
                var drift = (time * 1.8f + i / 3f) % 1;
                var x = 65 + drift * 13;
                var y = 61 + MathF.Sin(time * 5 + i * 2) * 4;
                draw.AddLine(origin + new Vector2(x, y) * scale, origin + new Vector2(x + 3, y) * scale,
                    Tint(.67f, .85f, 1, pull * .5f * MathF.Sin(drift * MathF.PI)), scale);
            }
    }

    private void DrawBotBatterySnack(ImDrawListPtr draw, Vector2 origin, float scale, float time, bool compact)
    {
        if (time is > 1 and < 3.35f)
        {
            var travel = GlassEase((time - 1.4f) / 1.8f);
            var center = origin + Vector2.Lerp(new(65, 52), new(0, 73), travel) * scale;
            center.Y += MathF.Sin(time * 4) * 2 * (1 - travel) * scale;
            var size = scale * .65f * (1 - GlassEase((travel - .8f) / .2f));
            var alpha = GlassEase((time - 1) / .4f) * (1 - GlassEase((time - 3.15f) / .2f));
            if (size > .01f) DrawBotBattery(draw, center, size, 1, true, alpha);
        }
        var energy = BatteryExcitement(time);
        if (energy < .01f) return;
        for (var spark = 0; spark < (compact ? 3 : 6); spark++)
        {
            var side = spark % 2 == 0 ? -1 : 1;
            var cycle = (time * 1.9f + spark * .31f) % 1;
            var x = side * (55 + spark % 3 * 7);
            var y = 34 + cycle * 63;
            var colour = Tint(.67f, 1, .74f, energy * MathF.Sin(cycle * MathF.PI) * .7f);
            draw.AddLine(origin + new Vector2(x, y) * scale, origin + new Vector2(x - side * 3, y + 5) * scale, colour, scale);
            draw.AddLine(origin + new Vector2(x - side * 3, y + 5) * scale,
                origin + new Vector2(x + side * 1, y + 4) * scale, colour, scale);
        }
    }
}
