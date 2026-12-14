using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private Vector2 idleMouseGaze;
    private double idleGazeUpdatedAt = -1;
    private bool idleGazeCompact;

    private void UpdateIdleMouseGaze(Vector2 origin, float scale, bool compact)
    {
        var now = ImGui.GetTime();
        if (idleGazeUpdatedAt < 0 || now - idleGazeUpdatedAt > .5 || idleGazeCompact != compact)
            idleMouseGaze = Vector2.Zero;
        var delta = idleGazeUpdatedAt < 0 ? 0 : (float)Math.Clamp(now - idleGazeUpdatedAt, 0, .1);
        idleGazeUpdatedAt = now;
        idleGazeCompact = compact;
        var target = Vector2.Zero;
        // Tracking is local to the mascot, rather than dependent on hovering its
        // window: in mini mode the pointer can be just outside the dock's edge.
        if (welcomeAction is null && !PromptOpen && ImGui.IsMousePosValid() && !dockDragging && !chromeDragging)
        {
            var offset = ImGui.GetMousePos() - (origin + new Vector2(0, 65) * scale);
            var radius = Math.Max(110 * scale, (compact ? 85 : 150) * Scale);
            var distance = offset.Length();
            var proximity = Math.Clamp((radius - distance) / (radius * .4f), 0, 1);
            proximity *= proximity * (3 - 2 * proximity);
            target = new Vector2(Math.Clamp(offset.X / (55 * scale), -1, 1) * 5,
                Math.Clamp(offset.Y / (45 * scale), -1, 1) * 3) * proximity;
        }
        idleMouseGaze = Vector2.Lerp(idleMouseGaze, target, 1 - MathF.Exp(-9 * delta));
    }

    private float WelcomeFaceBlend()
    {
        if (welcomeAction is not { } action) return 0;
        if (action.Action == IdleAction.Reboot) return 1;
        var elapsed = (float)((ImGui.GetTime() - action.Started) * WelcomeReelSpeed);
        var fade = Math.Clamp(MathF.Min(elapsed / .22f, ((float)action.Seconds - elapsed) / .25f), 0, 1);
        return fade * fade * (3 - 2 * fade);
    }

    private void DrawIdleMouseFace(Vector2 origin, float scale, float alpha)
    {
        var draw = ImGui.GetWindowDrawList();
        var blink = ImGui.GetTime() % 4.3 > 4.13;
        var colour = ImGui.GetColorU32(MascotScreenColour with { W = alpha });
        Vector2 At(float x, float y) => origin + (new Vector2(x, y) + idleMouseGaze) * scale;
        for (var side = -1; side <= 1; side += 2)
        {
            var center = At(side * 14.5f, 64);
            if (blink)
                draw.AddRectFilled(center - new Vector2(5.5f, 1) * scale, center + new Vector2(5.5f, 1) * scale,
                    colour, scale);
            else
            {
                for (var layer = 3; layer >= 1; layer--)
                    draw.AddCircleFilled(center, (5.5f + layer * 1.7f) * scale,
                        ImGui.GetColorU32(MascotScreenColour with { W = .042f * alpha }));
                draw.AddCircleFilled(center, 5.5f * scale, colour);
            }
        }
        // Only the eyes follow the pointer; the little smile stays anchored.
        draw.AddBezierCubic(origin + new Vector2(-5, 76) * scale, origin + new Vector2(-2, 80) * scale,
            origin + new Vector2(2, 80) * scale, origin + new Vector2(5, 76) * scale, colour, 1.8f * scale);
    }
}
