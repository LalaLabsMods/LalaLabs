using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawPopCultureProps(IdleAction action, Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        switch (action)
        {
            case IdleAction.DefyingGravity when !compact:
                var magic = GlassEase((time - .4f) / .8f) * (1 - GlassEase((time - 5.2f) / .6f));
                for (var index = 0; index < 9; index++)
                {
                    var phase = (time * .35f + index * .137f) % 1;
                    var point = At((index % 2 == 0 ? -1 : 1) * (56 + index % 3 * 11), 110 - phase * 100);
                    var radius = (1.5f + index % 2) * scale;
                    var colour = Tint(.34f, 1, .66f, MathF.Sin(phase * MathF.PI) * magic * .7f);
                    draw.AddQuadFilled(point - new Vector2(0, radius), point + new Vector2(radius, 0), point + new Vector2(0, radius), point - new Vector2(radius, 0), colour);
                }
                break;
            case IdleAction.SortingHat:
                if (!compact) DrawPopSpeech("Hmm…", origin, scale, time, .6f, 2.6f);
                break;
            case IdleAction.IronBot:
                if (!compact) DrawPopSpeech("IRON BOT", origin, scale, time, 4.6f, 6.1f);
                break;
            case IdleAction.TheSnap:
                if (time is > .7f and < 1.2f)
                {
                    var flash = MathF.Sin((time - .7f) / .5f * MathF.PI);
                    for (var ray = 0; ray < 6; ray++)
                    {
                        var angle = ray * MathF.Tau / 6;
                        var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                        draw.AddLine(At(54, 49) + direction * (10 * scale), At(54, 49) + direction * (21 * scale), Tint(1, .91f, .57f, flash), 1.6f * scale);
                    }
                }
                if (compact)
                {
                    if (time is > 1.3f and < 2.8f)
                        PopScreenText(draw, At(0, 15), scale, "I don't feel so good", MascotScreenColour, 118);
                }
                else DrawPopSpeech("I don't feel so good", origin, scale, time, 1.25f, 2.8f);
                // A fixed, bounded dust field; deterministic trajectories avoid
                // frame-to-frame flicker and need no particle collection or timers.
                for (var mote = 0; mote < (compact ? 24 : 48); mote++)
                {
                    var row = mote / 8;
                    var age = time - (2.8f + row * .14f + mote % 8 * .04f);
                    if (age < 0 || age > 1.7f) continue;
                    var point = At(-39 + mote % 8 * 11 + age * (17 + mote % 5 * 4), 38 + row * 16 - age * (9 + mote % 4 * 5));
                    var alpha = MathF.Sin(MathF.Min(1, age / .15f) * MathF.PI / 2) * (1 - age / 1.7f);
                    var radius = (1.1f + mote % 3 * .35f) * scale;
                    draw.AddRectFilled(point - new Vector2(radius), point + new Vector2(radius), Tint(.69f, .76f, .81f, alpha), .5f * scale);
                }
                break;
            case IdleAction.MyPrecious when !compact:
                // The ring stays on the bar until contact, then shares his
                // disappearance opacity. It is never lifted onto the fin.
                if (time < PreciousTouchAt + .25f)
                    DrawPopRing(draw, At(-65, 123), scale, GlassEase(time / .35f) * PopCulturePose(action, time).Alpha);
                DrawPopSpeech("MY PRECIOUS", origin + new Vector2(PreciousSlide(time), 0) * scale, scale, time, 2.35f, PreciousTouchAt);
                if (time > PreciousTouchAt && time < PreciousTouchAt + .55f)
                {
                    var phase = (time - PreciousTouchAt) / .55f;
                    draw.AddCircle(At(PreciousSlide(time), 70), (20 + phase * 30) * scale, Tint(1, .87f, .44f, 1 - phase), 40, scale);
                }
                break;
            case IdleAction.ShallNotPass when !compact:
                DrawPopSpeech("YOU SHALL\nNOT PASS!", origin, scale, time, 1.3f, 3.8f);
                // Halt at the staff, then cheekily take a little detour in front
                // of the bar rather than passing through the barrier.
                float x, y;
                if (time < 2.5f) { x = -122 + 45 * GlassEase(time / 2.5f); y = 120; }
                else if (time < 3.8f) { x = -77; y = 120; }
                else
                {
                    var travel = GlassEase((time - 3.8f) / 3.2f);
                    x = -77 + travel * 198;
                    y = 120 + MathF.Sin(travel * MathF.PI) * 26;
                }
                y += MathF.Abs(MathF.Sin(time * 12)) * 1.5f;
                var critterFade = ActionEnvelope(time, ShallNotPassDuration, .4f);
                var dark = Tint(.41f, .33f, .56f, critterFade);
                draw.AddRectFilled(At(x - 8, y - 10), At(x + 8, y + 6), dark, 5 * scale);
                draw.AddTriangleFilled(At(x - 7, y - 5), At(x - 8, y - 16), At(x - 1, y - 8), dark);
                draw.AddTriangleFilled(At(x + 7, y - 5), At(x + 8, y - 16), At(x + 1, y - 8), dark);
                draw.AddCircleFilled(At(x - 3, y - 3), 1.5f * scale, Tint(.96f, .93f, 1, critterFade));
                draw.AddCircleFilled(At(x + 4, y - 3), 1.5f * scale, Tint(.96f, .93f, 1, critterFade));
                draw.AddLine(At(x - 4, y + 5), At(x - 5 + MathF.Sin(time * 12) * 2, y + 9), dark, 2 * scale);
                draw.AddLine(At(x + 4, y + 5), At(x + 5 - MathF.Sin(time * 12) * 2, y + 9), dark, 2 * scale);
                break;
            case IdleAction.CreeperSurprise:
                var pop = (time - 2.9f) / .85f;
                if (pop is >= 0 and <= 1)
                    for (var pixel = 0; pixel < (compact ? 8 : 14); pixel++)
                    {
                        var angle = pixel * MathF.Tau / (compact ? 8 : 14);
                        var distance = 18 + pop * (compact ? 30 : 48);
                        var point = At(MathF.Cos(angle) * distance, 67 + MathF.Sin(angle) * distance);
                        var radius = (2 + pixel % 2) * scale * (1 - pop * .6f);
                        draw.AddRectFilled(point - new Vector2(radius), point + new Vector2(radius), Tint(.60f, .84f, .52f, 1 - pop));
                    }
                break;
        }
    }

    private void DrawPopSpeech(string text, Vector2 origin, float scale, float time, float start, float end)
    {
        if (time <= start || time >= end) return;
        using var font = fonts?.Small.Push();
        var alpha = GlassEase((time - start) / .2f) * GlassEase((end - time) / .2f);
        var ratio = scale / Scale;
        var textSize = ImGui.CalcTextSize(text) * ratio;
        var center = origin + new Vector2(0, -7) * scale;
        var half = textSize / 2 + new Vector2(9, 6) * scale;
        center.Y += HomeSpeechOffset(center.Y, half.Y, scale);
        var draw = ImGui.GetWindowDrawList();
        var fill = Tint(.09f, .17f, .21f, alpha);
        var outline = Tint(.42f, .65f, .76f, alpha);
        draw.AddRectFilled(center - half, center + half, fill, 7 * scale);
        draw.AddRect(center - half, center + half, outline, 7 * scale);
        var tailLeft = center + new Vector2(-4 * scale, half.Y - scale);
        var tailRight = center + new Vector2(4 * scale, half.Y - scale);
        var tailTip = center + new Vector2(0, half.Y + 6 * scale);
        draw.AddTriangleFilled(tailLeft, tailRight, tailTip, fill);
        // Leave the tail's top edge open, continuing the bubble border down
        // both sides instead of masking the border with an unoutlined triangle.
        draw.AddLine(tailLeft, tailTip, outline, scale);
        draw.AddLine(tailTip, tailRight, outline, scale);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio, SnapToPixel(center - textSize / 2),
            ImGui.GetColorU32(MascotScreenColour with { W = alpha }), text);
    }
}
