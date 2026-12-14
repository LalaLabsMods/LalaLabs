using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawDefyingGravityGlow(Vector2 origin, float scale, float hover, float time)
    {
        var strength = GlassEase((time - .45f) / 1.1f) * (1 - GlassEase((time - 4.8f) / .9f));
        if (strength <= .001f) return;
        var pose = PopCulturePose(IdleAction.DefyingGravity, time);
        var cosine = MathF.Cos(pose.Angle); var sine = MathF.Sin(pose.Angle);
        // Match the chassis's pivot and lift, drawing behind it rather than
        // tinting the face, equipment or the stationary workbench.
        var center = origin + (pose.Offset + new Vector2(47 * sine, 111 + hover - 47 * cosine)) * scale;
        var pulse = .94f + .06f * MathF.Sin(time * 3.4f);
        var draw = ImGui.GetWindowDrawList();
        for (var layer = 12; layer >= 1; layer--)
        {
            var radiusX = (43 + layer * 3.2f) * scale;
            var radiusY = (58 + layer * 3.2f) * scale;
            for (var point = 0; point < 40; point++)
            {
                var angle = point * MathF.Tau / 40;
                var x = MathF.Cos(angle) * radiusX;
                var y = MathF.Sin(angle) * radiusY;
                draw.PathLineTo(center + new Vector2(x * cosine - y * sine, x * sine + y * cosine));
            }
            draw.PathFillConvex(ImGui.GetColorU32(new Vector4(.12f, 1, .43f, .022f * strength * pulse)));
        }
    }

    private void DrawPopCultureOnBot(IdleAction action, Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        void Ellipse(float x, float y, float rx, float ry, uint colour)
        {
            for (var index = 0; index < 32; index++)
            {
                var angle = index * MathF.Tau / 32;
                draw.PathLineTo(At(x + MathF.Cos(angle) * rx, y + MathF.Sin(angle) * ry));
            }
            draw.PathFillConvex(colour);
        }
        switch (action)
        {
            case IdleAction.SortingHat:
                var brown = Tint(.37f, .24f, .17f);
                var lit = Tint(.56f, .38f, .25f);
                var hatBob = time < 3.4f ? MathF.Sin(time * 5) * 1.5f : 0;
                Ellipse(0, 32 + hatBob, 36, 6, brown);
                // One filled silhouette avoids an anti-aliased seam where the
                // separate crown triangle previously met the lower hat panel.
                draw.AddQuadFilled(At(-25, 30 + hatBob), At(-7, -13 + hatBob), At(14, 5 + hatBob), At(24, 30 + hatBob), lit);
                draw.AddTriangleFilled(At(-7, -13 + hatBob), At(10, -9 + hatBob), At(0, -4 + hatBob), brown);
                draw.AddLine(At(-12, 15 + hatBob), At(-3, 18 + hatBob), brown, 2 * scale);
                draw.AddLine(At(12, 14 + hatBob), At(4, 18 + hatBob), brown, 2 * scale);
                draw.AddBezierCubic(At(-8, 25 + hatBob), At(-3, 21 + hatBob), At(3, 28 + hatBob), At(8, 24 + hatBob), brown, 2 * scale);
                break;
            case IdleAction.DefyingGravity:
                Ellipse(0, 32, 36, 5, Tint(.08f, .11f, .13f));
                draw.AddTriangleFilled(At(-23, 30), At(-7, -12), At(21, 30), Tint(.11f, .16f, .16f));
                draw.AddTriangleFilled(At(-7, -12), At(7, -8), At(4, 4), Tint(.08f, .11f, .13f));
                draw.AddQuadFilled(At(-20, 23), At(17, 23), At(20, 29), At(-22, 29), Tint(.20f, .64f, .42f));
                draw.AddRect(At(-3, 23), At(5, 29), Tint(.90f, .74f, .39f), scale, ImDrawFlags.None, scale);
                break;
            case IdleAction.IronBot:
                var reactor = ActionEnvelope(time, IronBotDuration, .55f);
                for (var layer = 4; layer > 0; layer--)
                    draw.AddCircleFilled(At(0, 111), (6 + layer * 2) * scale, Tint(.32f, .80f, 1, .055f * reactor));
                draw.AddCircleFilled(At(0, 111), 8 * scale, Tint(.67f, .29f, .22f, reactor));
                draw.AddCircleFilled(At(0, 111), 6 * scale, Tint(.92f, .74f, .34f, reactor));
                draw.AddCircleFilled(At(0, 111), 4 * scale, Tint(.72f, .96f, 1, reactor));
                draw.AddBezierCubic(At(-35, 49), At(-26, 37), At(26, 37), At(35, 49), Tint(.92f, .72f, .29f, reactor), 3 * scale);
                var thrust = GlassEase((time - 1.2f) / 1.1f) * (1 - GlassEase((time - 4.2f) / .7f));
                for (var side = -1; side <= 1; side += 2)
                {
                    draw.AddTriangleFilled(At(side * 16 - 4, 123), At(side * 16 + 4, 123), At(side * 16, 125 + (8 + MathF.Sin(time * 35) * 3) * thrust), Tint(.40f, .85f, 1, thrust));
                    draw.AddTriangleFilled(At(side * 16 - 2, 123), At(side * 16 + 2, 123), At(side * 16, 125 + 5 * thrust), Tint(.91f, .98f, 1, thrust));
                }
                break;
            case IdleAction.TheSnap:
                if (time < 1.5f)
                {
                    var gold = Tint(.92f, .69f, .25f, 1 - GlassEase((time - 1.2f) / .3f));
                    draw.AddRectFilled(At(45, 46), At(61, 64), gold, 4 * scale);
                    var gems = new ReadOnlySpan<Vector4>([new(.5f, .7f, 1, 1), new(1, .3f, .3f, 1), new(.8f, .4f, 1, 1),
                        new(1, .8f, .2f, 1), new(.3f, 1, .5f, 1), new(1, .55f, .25f, 1)]);
                    for (var gem = 0; gem < 6; gem++)
                        draw.AddCircleFilled(At(49 + gem % 3 * 4, 51 + gem / 3 * 5), 1.5f * scale, ImGui.GetColorU32(gems[gem]));
                }
                break;
            case IdleAction.ShallNotPass when !compact:
                var staffFade = GlassEase(time / .4f) * (1 - GlassEase((time - 6.5f) / .5f));
                draw.AddLine(At(-58, 129), At(-58, 38), Tint(.50f, .36f, .23f, staffFade), 3 * scale);
                draw.AddBezierCubic(At(-58, 40), At(-68, 30), At(-50, 28), At(-57, 21), Tint(.65f, .49f, .31f, staffFade), 3 * scale);
                for (var layer = 3; layer >= 1; layer--)
                    draw.AddCircleFilled(At(-57, 24), (3 + layer * 3) * scale, Tint(.78f, .93f, 1, .08f * staffFade));
                draw.AddCircleFilled(At(-57, 24), 3 * scale, Tint(.88f, .97f, 1, staffFade));
                break;
            case IdleAction.ButterflyVisitor when !compact:
                Vector2 butterfly;
                if (time < 2.5f)
                {
                    var landing = GlassEase(time / 2.5f);
                    butterfly = Vector2.Lerp(new(115, 25), new(12, 94), landing)
                        + new Vector2(MathF.Sin(time * 5) * 10, MathF.Sin(time * 3) * 8) * (1 - landing);
                }
                else if (time < 5.3f) butterfly = new(12, 94);
                else butterfly = Vector2.Lerp(new(12, 94), new(125, -12), GlassEase((time - 5.3f) / 2));
                var perched = time is >= 2.5f and < 5.3f;
                var wing = .35f + .65f * MathF.Abs(MathF.Sin(time * (perched ? 4 : 16)));
                var butterflyFade = ActionEnvelope(time, ButterflyVisitorDuration, .4f);
                var point = origin + butterfly * scale;
                for (var side = -1; side <= 1; side += 2)
                {
                    draw.AddTriangleFilled(point + new Vector2(side, -1) * scale, point + new Vector2(side * 9 * wing, -10) * scale,
                        point + new Vector2(side * 7 * wing, 0) * scale, Tint(.65f, .63f, 1, butterflyFade));
                    draw.AddTriangleFilled(point + new Vector2(side, -1) * scale, point + new Vector2(side * 7 * wing, 0) * scale,
                        point + new Vector2(side * 4 * wing, 4) * scale, Tint(.94f, .64f, .85f, butterflyFade));
                    draw.AddLine(point + new Vector2(0, -4) * scale, point + new Vector2(side * 3, -7) * scale, Tint(.94f, .86f, .67f, butterflyFade), scale);
                }
                draw.AddLine(point + new Vector2(0, -4) * scale, point + new Vector2(0, 3) * scale, Tint(.97f, .88f, .65f, butterflyFade), 2 * scale);
                break;
        }
    }

    private void DrawPopRing(ImDrawListPtr draw, Vector2 center, float scale, float alpha)
    {
        draw.AddCircle(center, 7 * scale, Tint(.64f, .39f, .10f, alpha), 28, 3 * scale);
        draw.AddCircle(center - new Vector2(0, .7f * scale), 6 * scale, Tint(1, .84f, .37f, alpha), 28, 2 * scale);
        draw.AddBezierCubic(center + new Vector2(-4, -3) * scale, center + new Vector2(-3, -6) * scale,
            center + new Vector2(2, -6) * scale, center + new Vector2(4, -3) * scale, Tint(1, .97f, .77f, alpha), scale);
    }
}
