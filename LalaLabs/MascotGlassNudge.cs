using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float GlassNudgeDuration = 8.2f;
    private Vector2 glassNudgeWindowStart, glassNudgeWindowEnd;
    private (Vector2 Origin,float Scale,float Time)? glassNudgeProps;
    private static float GlassEase(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    private static Vector2 GlassNudgeGaze(float time)
    {
        // Glass, user, glass again; after the fall he innocently looks forward.
        var attention = GlassEase((time - .25f) / .45f)
            * (1 - GlassEase((time - 1.2f) / .4f))
            + GlassEase((time - 1.95f) / .4f) * (1 - GlassEase((time - 6.6f) / .55f));
        return new Vector2(-7, 4) * attention;
    }

    private static float GlassTap(float time, float start, float duration) =>
        MathF.Sin(Math.Clamp((time - start) / duration, 0, 1) * MathF.PI);

    private static float GlassNudgeBump(float time) => Math.Max(
        Math.Max(GlassTap(time, 2.5f, .6f), GlassTap(time, 3.35f, .6f)),
        Math.Max(GlassTap(time, 4.2f, .6f), GlassTap(time, 5.1f, .75f)));

    private static float GlassPositionX(float time) => -61
        - 4 * GlassEase((time - 2.8f) / .22f)
        - 5 * GlassEase((time - 3.65f) / .22f)
        - 5 * GlassEase((time - 4.5f) / .22f)
        - 25 * GlassEase((time - 5.475f) / .32f);

    private static void DrawGlassNudgeMotion(ImDrawListPtr draw, int vertexStart, Vector2 origin, float scale, float hover, float time)
    {
        var bump = GlassNudgeBump(time);
        var sliding = GlassEase((time - 2.15f) / .35f) * (1 - GlassEase((time - 5.9f) / .8f));
        // The chassis's left edge meets the glass at each bump. Follow the
        // glass's accumulated movement, then retreat a few pixels between taps.
        var slideX = (-20 + GlassPositionX(time) + 61) * sliding - 4 * bump;
        var angle = -.025f * bump;
        var pivot = origin + new Vector2(0, 112 + hover) * scale;
        var cosine = MathF.Cos(angle); var sine = MathF.Sin(angle);
        for (var index = vertexStart; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var offset = vertex.Pos - pivot;
            vertex.Pos = pivot + new Vector2(offset.X * cosine - offset.Y * sine, offset.X * sine + offset.Y * cosine)
                + new Vector2(slideX, (8 - hover) * sliding) * scale;
            draw.VtxBuffer[index] = vertex;
        }
    }

    private void DrawGlassNudgeProps(Vector2 origin, float scale, float time)
    {
        glassNudgeProps=(origin,scale,time);
    }

    private void DrawGlassNudgeOverlay()
    {
        if(glassNudgeProps is not { } props)return;
        glassNudgeProps=null;
        var cursor=ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(glassNudgeWindowStart+Vector2.One);
        // A later sibling child sits above our controls and footer, but retains
        // LalaLabs' normal ordering beneath other plugins and our own dialogs.
        var opened=ImGui.BeginChild("mascot-glass-overlay",glassNudgeWindowEnd-glassNudgeWindowStart-new Vector2(2),false,
            ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
        try {if(opened)DrawGlassNudgeArtwork(props.Origin,props.Scale,props.Time);}
        finally {ImGui.EndChild();ImGui.SetCursorScreenPos(cursor);}
    }

    private void DrawGlassNudgeArtwork(Vector2 origin,float scale,float time)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(glassNudgeWindowStart + Vector2.One, glassNudgeWindowEnd - Vector2.One, true);
        try
        {
            var x = GlassPositionX(time);
            const float dropAt = 5.72f;
            var falling = Math.Max(0, time - dropAt);
            var fallDistance = Math.Max(100 * scale, glassNudgeWindowEnd.Y - (origin.Y + 120 * scale) + 50 * scale);
            var fall = fallDistance * falling * falling / (1.15f * 1.15f);
            var center = origin + new Vector2(x, 120) * scale + new Vector2(-falling * 16 * scale, fall);
            if (center.Y > glassNudgeWindowEnd.Y + 45 * scale) return;
            var angle = falling > 0 ? -.22f - falling * 3.2f : -.16f * GlassEase((time - 5.5f) / .22f);
            var cosine = MathF.Cos(angle); var sine = MathF.Sin(angle);
            Vector2 At(float px, float py) => center + new Vector2(px * cosine - py * sine, px * sine + py * cosine) * scale;
            var alpha = GlassEase(time / .35f);
            // A small clear tumbler, with a cool drink, oval rim and reflected edge.
            draw.AddQuadFilled(At(-9, -14), At(9, -14), At(7, 12), At(-7, 12), Tint(.65f, .87f, 1, .18f * alpha));
            draw.AddQuadFilled(At(-8, -1), At(8, -1), At(6.5f, 10), At(-6.5f, 10), Tint(.38f, .72f, .94f, .65f * alpha));
            for (var point = 0; point < 24; point++)
            {
                var a = point * MathF.Tau / 24;
                draw.PathLineTo(At(MathF.Cos(a) * 9, -14 + MathF.Sin(a) * 2.3f));
            }
            draw.PathStroke(Tint(.77f, .93f, 1, .9f * alpha), ImDrawFlags.Closed, 1.2f * scale);
            draw.AddLine(At(-9, -13), At(-7, 12), Tint(.72f, .91f, 1, .8f * alpha), 1.1f * scale);
            draw.AddLine(At(9, -13), At(7, 12), Tint(.72f, .91f, 1, .8f * alpha), 1.1f * scale);
            draw.AddLine(At(-7, 12), At(7, 12), Tint(.79f, .95f, 1, alpha), 1.4f * scale);
            draw.AddLine(At(-5, -10), At(-4, -3), Tint(.92f, .98f, 1, .85f * alpha), 1.5f * scale);
            if (falling > .08f)
                for (var drop = 0; drop < 3; drop++)
                {
                    var droplet = center + new Vector2(11 + drop * 6, -10 - falling * (15 + drop * 5)) * scale;
                    draw.AddCircleFilled(droplet, (1.6f - drop * .3f) * scale, Tint(.55f, .84f, 1, .6f * alpha), 12);
                }
        }
        finally { draw.PopClipRect(); }
    }
}
