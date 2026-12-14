using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float BotHubDuration = 7.2f;

    private static float BotHubSink(float time)
    {
        if (time < 3.8f) return 0;
        if (time < 4.65f)
        {
            var travel = Math.Clamp((time - 3.8f) / .85f, 0, 1);
            return 180 * travel * travel;
        }
        if (time < 5.8f) return 180;
        var rise = Math.Clamp((time - 5.8f) / .75f, 0, 1);
        return 180 * (1 - rise) * (1 - rise) * (1 - rise);
    }

    private void DrawBotHubScreen(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        if (time < 2.3f)
        {
            draw.AddRectFilled(At(-34, 47), At(34, 88), Tint(.005f, .008f, .01f), 12 * scale);
            using var font = fonts?.Action.Push();
            var orange = Tint(1, .60f, .07f);
            if (time < .85f)
            {
                var fontSize = 12 * scale;
                var textSize = ImGui.CalcTextSize("REC") * (fontSize / ImGui.GetFontSize());
                var left = -(textSize.X / scale + 12) / 2;
                draw.AddCircleFilled(At(left + 3, 67), 3 * scale, orange, 16);
                draw.AddText(ImGui.GetFont(), fontSize, At(left + 12, 67) - new Vector2(0, textSize.Y / 2), orange, "REC");
            }
            else
            {
                // Measure both words together so the wordmark fits the small face display.
                var ratio = 58 * scale / (ImGui.CalcTextSize("Bot").X + ImGui.CalcTextSize("Hub").X + ImGui.GetFontSize() * .5f);
                var fontSize = ImGui.GetFontSize() * ratio;
                var bot = ImGui.CalcTextSize("Bot") * ratio;
                var hub = ImGui.CalcTextSize("Hub") * ratio;
                var padding = fontSize * .25f;
                var left = At(0, 67) - new Vector2((bot.X + hub.X + padding * 2) / 2, bot.Y / 2);
                draw.AddText(ImGui.GetFont(), fontSize, left, Tint(1, 1, 1), "Bot");
                var box = left + new Vector2(bot.X + padding * .3f, -padding * .25f);
                draw.AddRectFilled(box, box + new Vector2(hub.X + padding * 1.7f, hub.Y + padding * .5f), orange, 2.5f * scale);
                draw.AddText(ImGui.GetFont(), fontSize, box + new Vector2(padding * .85f, padding * .25f), Tint(.01f, .01f, .01f), "Hub");
            }
            return;
        }

        var light = ImGui.GetColorU32(MascotScreenColour);
        var recovering = Math.Clamp((time - 6.35f) / .55f, 0, 1);
        var glance = 4 * (1 - recovering) * MathF.Sin((time - 2.3f) * 3.5f);
        for (var side = -1; side <= 1; side += 2)
        {
            draw.AddCircleFilled(At(side * 14.5f + glance, 64), 5 * scale, light, 20);
            var blush = Math.Clamp((time - 2.3f) / .25f, 0, 1) * (1 - recovering);
            for (var mark = -1; mark <= 1; mark++)
                draw.AddLine(At(side * 23 + mark * 3, 72), At(side * 23 + mark * 3 - 1.5f, 76),
                    Tint(1, .48f, .60f, blush), 1.5f * scale);
        }
        // A small sheepish smile relaxes as he returns to his spot.
        draw.AddBezierCubic(At(-4, 78), At(-1, 78 + recovering * 3), At(2, 81), At(5, 77), light, 1.6f * scale);
    }
}
