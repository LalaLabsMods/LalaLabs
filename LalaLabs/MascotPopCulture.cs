using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float PortalCakeDuration = 6.8f, DefyingGravityDuration = 7.2f, SortingHatDuration = 7,
        IronBotDuration = 6.6f, TheSnapDuration = 8, MyPreciousDuration = 8,
        ShallNotPassDuration = 7.8f, CreeperSurpriseDuration = 5.8f, ButterflyVisitorDuration = 8;

    private static bool IsPopCultureAction(IdleAction action) => action is >= IdleAction.PortalCake and <= IdleAction.ButterflyVisitor;
    private static bool IsFullSizePopCulture(IdleAction action) => action is IdleAction.DefyingGravity
        or IdleAction.MyPrecious or IdleAction.ShallNotPass or IdleAction.ButterflyVisitor;
    private const float PreciousTouchAt = 3.05f;
    private static float PreciousSlide(float time) => (-26 * GlassEase((time - .9f) / 1.4f)
        - 6 * GlassEase((time - 2.6f) / .4f)) * (1 - GlassEase((time - 6.2f) / .8f));

    private static (Vector2 Offset, float Angle, float Alpha) PopCulturePose(IdleAction action, float time)
    {
        var offset = Vector2.Zero;
        var angle = 0f;
        var alpha = 1f;
        switch (action)
        {
            case IdleAction.DefyingGravity:
                var lift = GlassEase((time - .8f) / 2.2f) * (1 - GlassEase((time - 4.7f) / .65f));
                offset = new(MathF.Sin(time * 1.7f) * 3 * lift, -23 * lift);
                angle = -.12f * lift;
                break;
            case IdleAction.IronBot:
                var hover = GlassEase((time - 1.2f) / 1.1f) * (1 - GlassEase((time - 4.2f) / .7f));
                offset = new(MathF.Sin(time * 12) * 2 * hover, -13 * hover);
                angle = .065f * MathF.Sin(time * 7) * hover;
                break;
            case IdleAction.TheSnap:
                alpha = 1 - GlassEase((time - 2.8f) / 1.4f) + GlassEase((time - 5.8f) / 1.3f);
                break;
            case IdleAction.MyPrecious:
                offset.X = PreciousSlide(time);
                angle = -.055f * GlassEase(time / .8f) * (1 - GlassEase((time - 3) / .3f));
                alpha = 1 - GlassEase((time - PreciousTouchAt) / .25f) + GlassEase((time - 6.5f) / .6f);
                break;
            case IdleAction.CreeperSurprise:
                offset.Y = -5 * GlassTap(time, 3.1f, .4f);
                angle = .09f * MathF.Sin(time * 28) * GlassTap(time, 3.1f, .7f);
                break;
        }
        return (offset, angle, Math.Clamp(alpha, 0, 1));
    }

    private static void DrawPopCultureMotion(ImDrawListPtr draw, int start, Vector2 origin, float scale, float hover, IdleAction action, float time)
    {
        var pose = PopCulturePose(action, time);
        var pivot = origin + new Vector2(0, 111 + hover) * scale;
        var cosine = MathF.Cos(pose.Angle); var sine = MathF.Sin(pose.Angle);
        for (var index = start; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var local = vertex.Pos - pivot;
            vertex.Pos = pivot + pose.Offset * scale + new Vector2(local.X * cosine - local.Y * sine, local.X * sine + local.Y * cosine);
            vertex.Col = (vertex.Col & 0x00FFFFFFu) | ((uint)((vertex.Col >> 24) * pose.Alpha) << 24);
            draw.VtxBuffer[index] = vertex;
        }
    }

    private static void DrawPopCultureFinMotion(ImDrawListPtr draw, int start, Vector2 hinge, IdleAction action, float time, int side)
    {
        var angle = action switch
        {
            IdleAction.PortalCake => side * .25f * GlassEase((time - 2.7f) / .35f) * (1 - GlassEase((time - 5.9f) / .4f)),
            IdleAction.DefyingGravity => -side * .4f * GlassEase((time - .7f) / .7f) * (1 - GlassEase((time - 5.2f) / .4f)),
            IdleAction.SortingHat => -side * .23f * GlassEase((time - 4.7f) / .4f) * (1 - GlassEase((time - 6.3f) / .4f)),
            IdleAction.IronBot => -side * .32f * ActionEnvelope(time, IronBotDuration, .7f),
            IdleAction.TheSnap => side > 0 ? -.65f * GlassEase((time - .2f) / .5f) * (1 - GlassEase((time - 1.3f) / .3f)) : 0,
            IdleAction.MyPrecious => side < 0 ? .10f * GlassEase((time - 2.4f) / .5f) * (1 - GlassEase((time - 6.9f) / .3f)) : 0,
            IdleAction.ShallNotPass => -side * .38f * GlassEase((time - 1.2f) / .4f) * (1 - GlassEase((time - 5.8f) / .5f)),
            IdleAction.CreeperSurprise => -side * .5f * GlassTap(time, 2.8f, 1),
            _ => 0,
        };
        if (angle != 0) RotateBotFin(draw, start, hinge, angle);
    }

    private void PopScreenText(ImDrawListPtr draw, Vector2 center, float scale, string text, Vector4 colour, float width = 64)
    {
        using var font = fonts?.Small.Push();
        var measured = ImGui.CalcTextSize(text);
        var ratio = MathF.Min(scale / Scale, width * scale / Math.Max(1, measured.X));
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio, SnapToPixel(center - measured * ratio / 2), ImGui.GetColorU32(colour), text);
    }

    private void DrawPopCultureFace(IdleAction action, Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var light = action == IdleAction.DefyingGravity && time < 5.6f
            ? Tint(.43f, 1, .69f) : ImGui.GetColorU32(MascotScreenColour);
        void Eyes(float x = 0, float y = 0)
        {
            draw.AddCircleFilled(At(-14.5f + x, 64 + y), 5.5f * scale, light);
            draw.AddCircleFilled(At(14.5f + x, 64 + y), 5.5f * scale, light);
        }
        void Smile(float bend = 5) => draw.AddBezierCubic(At(-5, 76), At(-2, 76 + bend), At(2, 76 + bend), At(5, 76), light, 1.8f * scale);
        void Happy()
        {
            foreach (var side in new ReadOnlySpan<int>([-1, 1]))
                draw.AddBezierCubic(At(side * 14.5f - 6, 65), At(side * 14.5f - 3, 58), At(side * 14.5f + 3, 58), At(side * 14.5f + 6, 65), light, 2 * scale);
            Smile();
        }
        switch (action)
        {
            case IdleAction.PortalCake:
                if (time < 2.5f)
                {
                    // A chocolate slice, cream topping, candle and cherry.
                    draw.AddRectFilled(At(-17, 64), At(17, 81), Tint(.40f, .23f, .18f), 2 * scale);
                    draw.AddRectFilled(At(-17, 68), At(17, 72), Tint(.94f, .83f, .65f), scale);
                    draw.AddRectFilled(At(-18, 61), At(18, 65), Tint(.96f, .93f, .85f), 2 * scale);
                    draw.AddCircleFilled(At(8, 59), 3 * scale, Tint(.95f, .28f, .35f));
                    draw.AddLine(At(-5, 61), At(-5, 53), light, 2 * scale);
                    draw.AddTriangleFilled(At(-7, 52), At(-3, 52), At(-5, 47 + MathF.Sin(time * 15)), Tint(1, .79f, .32f));
                }
                else if (time < 5.3f)
                {
                    PopScreenText(draw, At(0, 59), scale, "THE CAKE", MascotScreenColour);
                    PopScreenText(draw, At(0, 75), scale, "IS A LIE", MascotScreenColour);
                    if (time < 2.9f)
                        for (var line = 0; line < 4; line++)
                            draw.AddLine(At(-29 + line * 4, 50 + line * 10), At(23, 50 + line * 10), light, scale);
                }
                else { Eyes(); Smile(-5); }
                break;
            case IdleAction.SortingHat:
                if (time < 3.4f)
                {
                    Eyes(MathF.Sin(time * 3) * 4); Smile();
                    var colours = new ReadOnlySpan<Vector4>([new(.95f, .35f, .35f, 1), new(.35f, .83f, .5f, 1), new(.95f, .80f, .27f, 1), new(.40f, .67f, 1, 1)]);
                    for (var index = 0; index < 4; index++)
                        draw.AddCircleFilled(At(-18 + index * 12, 84), (index == (int)(time * 3) % 4 ? 3 : 1.5f) * scale, ImGui.GetColorU32(colours[index]));
                }
                else if (time < 5.4f) PopScreenText(draw, At(0, 68), scale, "HUFFLEBOT", MascotScreenColour);
                else Happy();
                break;
            case IdleAction.CreeperSurprise:
                if (time < 2.7f)
                {
                    var growth = GlassEase(time / 2.4f);
                    var half = 9 + growth * 18;
                    draw.AddRectFilled(At(-half, 66 - half * .7f), At(half, 66 + half * .7f), Tint(.37f, .76f, .31f), scale);
                    var dark = Tint(.06f, .15f, .08f);
                    var p = half / 4;
                    draw.AddRectFilled(At(-p * 2.5f, 66 - p), At(-p * .5f, 66 + p), dark);
                    draw.AddRectFilled(At(p * .5f, 66 - p), At(p * 2.5f, 66 + p), dark);
                    draw.AddRectFilled(At(-p, 66 + p), At(p, 66 + p * 2), dark);
                    draw.AddRectFilled(At(-p * 2, 66 + p * 2), At(p * 2, 66 + p * 3), dark);
                }
                else if (time < 3.6f)
                {
                    Eyes(); draw.AddCircle(At(0, 78), 4 * scale, light, 16, 2 * scale);
                }
                else if (time < 4.6f)
                {
                    draw.AddRectFilled(At(-20, 60), At(-10, 65), light, scale);
                    draw.AddRectFilled(At(10, 64), At(20, 69), light, scale);
                    draw.AddLine(At(-6, 78), At(-1, 75), light, 2 * scale);
                    draw.AddLine(At(-1, 75), At(5, 79), light, 2 * scale);
                }
                else Happy();
                break;
            case IdleAction.TheSnap:
                Eyes(0, time > 1.3f ? 3 : 0);
                if (time is > 1.3f and < 5.8f) Smile(-4); else Smile();
                break;
            case IdleAction.MyPrecious:
                Eyes(time < 2.6f ? -7 : 0, time < 2.6f ? 4 : 0); Smile();
                break;
            case IdleAction.ButterflyVisitor:
                var look = time < 2.4f ? new Vector2(6, -2) : time < 5.5f ? new Vector2(2, 8) : new Vector2(7, -3);
                Eyes(look.X, look.Y); Smile(time > 6.3f ? -3 : 4);
                break;
            case IdleAction.ShallNotPass:
                Eyes(time < 5 ? -5 : 6, 3); Smile(time < 5 ? -2 : -4);
                break;
            case IdleAction.DefyingGravity:
                if (time is > 4.4f and < 5.3f) { Eyes(0, 4); draw.AddCircle(At(0, 78), 4 * scale, light, 16, 2 * scale); }
                else Happy();
                break;
            default:
                Eyes(); Smile();
                // Iron Bot's little targeting HUD stays inside his screen.
                if (action == IdleAction.IronBot && time < 4.6f)
                {
                    draw.AddRect(At(-28, 49), At(28, 85), ImGui.GetColorU32(MascotScreenColour with { W = .45f }), 3 * scale);
                    draw.AddLine(At(-29, 72), At(-22, 72), light, scale);
                    draw.AddLine(At(22, 72), At(29, 72), light, scale);
                }
                break;
        }
    }
}
