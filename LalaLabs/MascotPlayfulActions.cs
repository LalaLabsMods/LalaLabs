using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float TinySneezeDuration = 3.8f;
    private const float BubblegumDuration = 5.6f;
    private const float BalanceWobbleDuration = 4.8f;
    private const float PaperPlaneDuration = 7.4f;
    private const float MagnetTroubleDuration = 6.8f;
    private const float BatterySnackDuration = 6.6f;

    private static bool IsPlayfulAction(IdleAction action) => action is IdleAction.TinySneeze or IdleAction.Bubblegum
        or IdleAction.BalanceWobble or IdleAction.PaperPlane or IdleAction.MagnetTrouble or IdleAction.BatterySnack;

    private static float ActionEnvelope(float time, float duration, float fade = .4f) =>
        GlassEase(time / fade) * GlassEase((duration - time) / fade);

    private static float SneezeBurst(float time) => GlassEase((time - 1.65f) / .09f) * (1 - GlassEase((time - 1.8f) / .35f));

    private static float WobbleAngle(float time) => .34f * MathF.Sin(time * 4.3f)
        * MathF.Exp(-Math.Max(0, time - 2.1f) * 1.35f) * ActionEnvelope(time, BalanceWobbleDuration);

    private static float MagnetPull(float time) => GlassEase((time - 1.25f) / 1.5f) * (1 - GlassEase((time - 4.4f) / .28f));

    private static float BatteryExcitement(float time) => GlassEase((time - 3.2f) / .3f)
        * (1 - GlassEase((time - 4.75f) / .9f));

    private static void DrawPlayfulFinMotion(ImDrawListPtr draw, int vertexStart, Vector2 hinge, IdleAction action, float time, int side)
    {
        var angle = action switch
        {
            IdleAction.TinySneeze => -side * .25f * GlassEase(time / 1.6f) * (1 - GlassEase((time - 2.05f) / .5f))
                + side * .31f * SneezeBurst(time),
            IdleAction.BalanceWobble => -WobbleAngle(time) * 1.3f
                + side * .10f * MathF.Sin(time * 13) * ActionEnvelope(time, BalanceWobbleDuration),
            IdleAction.MagnetTrouble => -side * (side > 0 ? .48f : .13f) * MagnetPull(time)
                + side * .20f * MathF.Sin(Math.Max(0, time - 4.4f) * 22) * GlassEase((time - 4.4f) / .05f)
                    * MathF.Exp(-Math.Max(0, time - 4.4f) * 6),
            IdleAction.BatterySnack => side * (.15f * MathF.Sin(time * 17) - .19f) * BatteryExcitement(time),
            _ => 0,
        };
        if (MathF.Abs(angle) > .0001f) RotateBotFin(draw, vertexStart, hinge, angle);
    }

    private static void DrawPlayfulMotion(ImDrawListPtr draw, int vertexStart, Vector2 origin, float scale, float hover,
        IdleAction action, float time, bool compact)
    {
        var angle = 0f;
        var offset = Vector2.Zero;
        switch (action)
        {
            case IdleAction.TinySneeze:
                var inhale = GlassEase(time / 1.6f) * (1 - GlassEase((time - 1.65f) / .15f));
                var sneeze = SneezeBurst(time);
                angle = -.06f * inhale + .15f * sneeze;
                offset = new(-3 * sneeze, -2 * inhale + 4 * sneeze);
                break;
            case IdleAction.Bubblegum:
                angle = -.035f * GlassEase(time / 2.8f) * (1 - GlassEase((time - 3.1f) / .3f));
                offset.Y = 2 * GlassTap(time, 3.05f, .35f);
                break;
            case IdleAction.BalanceWobble:
                angle = WobbleAngle(time) * (compact ? .65f : 1);
                offset = new(-angle * 10, MathF.Abs(angle) * 6);
                break;
            case IdleAction.PaperPlane:
                angle = .09f * GlassTap(time, 5.5f, .4f);
                break;
            case IdleAction.MagnetTrouble:
                var pull = MagnetPull(time);
                var released = Math.Max(0, time - 4.4f);
                var spring = MathF.Sin(released * 15) * MathF.Exp(-released * 5) * GlassEase(released / .05f);
                offset.X = 13 * pull - 9 * spring;
                angle = -.13f * pull + .1f * spring;
                break;
            case IdleAction.BatterySnack:
                offset.Y = 2 * (1 - GlassEase((time - 2.8f) / .4f)) * GlassEase(time / .5f)
                    - MathF.Abs(MathF.Sin(time * 12)) * 4 * BatteryExcitement(time);
                angle = .035f * MathF.Sin(time * 17) * BatteryExcitement(time);
                break;
        }
        if (angle == 0 && offset == Vector2.Zero) return;
        var pivot = origin + new Vector2(0, 111 + hover) * scale;
        var cosine = MathF.Cos(angle); var sine = MathF.Sin(angle);
        for (var index = vertexStart; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var local = vertex.Pos - pivot;
            vertex.Pos = pivot + new Vector2(local.X * cosine - local.Y * sine, local.X * sine + local.Y * cosine) + offset * scale;
            draw.VtxBuffer[index] = vertex;
        }
    }

    private void DrawPlayfulFace(IdleAction action, Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        var mint = ImGui.GetColorU32(MascotScreenColour);
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        void Eye(float x, float y, float radius = 5.5f) => draw.AddCircleFilled(At(x, y), radius * scale, mint, 24);
        void Arc(float x, float y, float bend, float width = 5) => draw.AddBezierCubic(At(x - width, y), At(x - width * .5f, y + bend),
            At(x + width * .5f, y + bend), At(x + width, y), mint, 1.7f * scale);
        void Happy() { Arc(-14.5f, 65, -6); Arc(14.5f, 65, -6); Arc(0, 76, 4); }
        switch (action)
        {
            case IdleAction.TinySneeze:
                if (time < 1.65f)
                {
                    var squint = GlassEase(time / 1.5f);
                    for (var side = -1; side <= 1; side += 2)
                        draw.AddRectFilled(At(side * 14.5f - 5.5f, 60 + squint * 4), At(side * 14.5f + 5.5f, 69), mint, 3 * scale);
                    draw.AddCircle(At(0, 78), (2 + squint) * scale, mint, 16, 1.4f * scale);
                }
                else if (time < 2.1f)
                {
                    for (var side = -1; side <= 1; side += 2)
                    {
                        draw.AddLine(At(side * 20, 60), At(side * 10, 65), mint, 2 * scale);
                        draw.AddLine(At(side * 10, 65), At(side * 20, 70), mint, 2 * scale);
                    }
                    draw.AddCircleFilled(At(0, 79), 4 * scale, mint, 20);
                }
                else
                {
                    if (time < 2.7f) { Eye(-14.5f, 64, 6); Eye(14.5f, 64, 6); }
                    else { Arc(-14.5f, 65, -5); Arc(14.5f, 65, -5); }
                    Arc(0, 77, 3);
                }
                break;
            case IdleAction.Bubblegum:
                Eye(-14.5f, 64, time is > 3.05f and < 3.5f ? 7 : 5.5f);
                Eye(14.5f, 64, time is > 3.05f and < 3.5f ? 7 : 5.5f);
                if (time > 3.6f) Arc(0, 77, 4);
                else draw.AddCircle(At(0, 78), 2 * scale, mint, 12, 1.4f * scale);
                if (time < 3.05f)
                {
                    var size = 3 + 21 * GlassEase((time - .35f) / 2.7f);
                    for (var layer = 3; layer > 0; layer--)
                        draw.AddCircleFilled(At(0, 77), (size + layer * 2) * scale, Tint(1, .45f, .72f, .035f), 32);
                    draw.AddCircleFilled(At(0, 77), size * scale, Tint(.91f, .44f, .65f), 40);
                    draw.AddCircleFilled(At(-size * .08f, 77 - size * .08f), size * .9f * scale, Tint(1, .65f, .79f), 40);
                    draw.AddBezierCubic(At(-size * .6f, 77 - size * .1f), At(-size * .7f, 77 - size * .55f),
                        At(-size * .25f, 77 - size * .75f), At(size * .05f, 77 - size * .55f), Tint(1, .90f, .96f), 1.6f * scale);
                }
                else if (time < 4.4f)
                {
                    var fade = 1 - GlassEase((time - 3.6f) / .8f);
                    draw.AddCircleFilled(At(-24, 75), 3 * scale, Tint(1, .63f, .79f, fade), 16);
                    draw.AddCircleFilled(At(24, 73), 2.5f * scale, Tint(1, .63f, .79f, fade), 16);
                }
                break;
            case IdleAction.BalanceWobble:
                if (time < 3.3f)
                {
                    var look = -WobbleAngle(time) * 16;
                    Eye(-14.5f + look, 63); Eye(14.5f + look, 63);
                    draw.AddCircle(At(0, 77), 3 * scale, mint, 16, 1.5f * scale);
                }
                else Happy();
                break;
            case IdleAction.PaperPlane:
                var plane = PaperPlanePosition(time);
                var glance = Math.Clamp(plane.X / 15, -7, 7) * (1 - GlassEase((time - 6.1f) / .5f));
                var glanceY = Math.Clamp((plane.Y - 64) / 15, -4, 3);
                if (time is > 3.1f and < 4.5f) { glance = 0; glanceY = 0; }
                Eye(-14.5f + glance, 64 + glanceY); Eye(14.5f + glance, 64 + glanceY);
                if (time is > 5.55f and < 6.15f) draw.AddCircle(At(0, 77), 3 * scale, mint, 12, 1.5f * scale);
                else Arc(0, 77, 4);
                break;
            case IdleAction.MagnetTrouble:
                var pull = MagnetPull(time);
                Eye(-14.5f + pull * 7, 64, 5.5f + pull); Eye(14.5f + pull * 7, 64, 5.5f + pull);
                if (time < 4.8f) draw.AddLine(At(-4, 78), At(4, 77), mint, 1.7f * scale);
                else Arc(0, 77, 4);
                break;
            case IdleAction.BatterySnack:
                if (time < 3.2f)
                {
                    draw.AddRectFilled(At(-19, 62), At(-9, 65), mint, 1.5f * scale);
                    draw.AddRectFilled(At(9, 62), At(19, 65), mint, 1.5f * scale);
                    DrawBotBattery(draw, At(0, 77), scale * .65f, .12f, false, 1);
                }
                else if (time < 4.1f)
                    DrawBotBattery(draw, At(0, 68), scale, Math.Clamp((time - 3.2f) / .65f, 0, 1), true, 1);
                else
                {
                    var excitement = BatteryExcitement(time);
                    Eye(-14.5f, 64, 5.5f + excitement * 1.5f); Eye(14.5f, 64, 5.5f + excitement * 1.5f);
                    Arc(0, 76, 5);
                }
                break;
        }
    }

    private static void DrawBotBattery(ImDrawListPtr draw, Vector2 center, float scale, float charge, bool charged, float alpha)
    {
        var frame = ImGui.GetColorU32(new Vector4(.72f, .86f, .94f, alpha));
        var fill = charged ? new Vector4(.47f, .95f, .66f, alpha) : new Vector4(1, .40f, .35f, alpha);
        draw.AddRectFilled(center - new Vector2(13, 7) * scale, center + new Vector2(13, 7) * scale, frame, 2 * scale);
        draw.AddRectFilled(center - new Vector2(11, 5) * scale, center + new Vector2(11, 5) * scale,
            ImGui.GetColorU32(new Vector4(.08f, .15f, .20f, alpha)), scale);
        draw.AddRectFilled(center + new Vector2(13, -3) * scale, center + new Vector2(16, 3) * scale, frame, scale);
        var width = Math.Max(1, 20 * charge);
        draw.AddRectFilled(center + new Vector2(-10, -4) * scale, center + new Vector2(-10 + width, 4) * scale,
            ImGui.GetColorU32(fill), scale);
    }
}
