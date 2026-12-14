using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static void DrawSleepyFinMotion(ImDrawListPtr draw, int vertexStart, Vector2 hinge, float time, int side)
    {
        float angle;
        if (time < SleepyWakeTime)
        {
            var droop = Math.Clamp(time / 1.5f, 0, 1);
            droop = droop * droop * (3 - 2 * droop);
            angle = side * .32f * droop;
        }
        else
        {
            // Continue from the drooped position, spring upright on waking,
            // then settle before the sleepy action ends.
            var elapsed = time - SleepyWakeTime;
            var settle = Math.Clamp(1 - elapsed / .75f, 0, 1);
            settle = settle * settle * (3 - 2 * settle);
            angle = side * .32f * MathF.Cos(elapsed * 15) * MathF.Exp(-elapsed * 3) * settle;
        }
        RotateBotFin(draw, vertexStart, hinge, angle);
    }
}
