using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float MothercrystalDuration = 7.6f;

    private static float MothercrystalFade(float time) =>
        Math.Clamp(MathF.Min(time / .55f, (MothercrystalDuration - .4f - time) / .55f), 0, 1);

    private void DrawMothercrystalScreen(Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        var fade = MothercrystalFade(time);
        var bob = MathF.Sin(time * 1.8f) * 1.1f;
        Vector2 At(float x, float y) => origin + new Vector2(x, y + bob) * scale;
        var pulse = .8f + .2f * MathF.Sin(time * 2.7f);
        for (var layer = 4; layer >= 1; layer--)
            draw.AddCircleFilled(At(0, 61), (7 + layer * 2) * scale,
                ImGui.GetColorU32(new Vector4(.24f, .65f, 1, .025f * fade * pulse)), 24);
        var top = At(0, 48);
        var left = At(-8, 64);
        var right = At(8, 64);
        var bottom = At(0, 73);
        var ridge = At(-1.5f + MathF.Sin(time * .8f), 62);
        draw.AddTriangleFilled(top, ridge, left, Tint(.37f, .80f, 1, fade));
        draw.AddTriangleFilled(top, right, ridge, Tint(.65f, .93f, 1, fade));
        draw.AddTriangleFilled(left, ridge, bottom, Tint(.15f, .48f, .91f, fade));
        draw.AddTriangleFilled(ridge, right, bottom, Tint(.31f, .71f, 1, fade));
        draw.AddLine(top, left, Tint(.77f, .96f, 1, fade * .9f), scale);
        draw.AddLine(top, right, Tint(.85f, .98f, 1, fade * .9f), scale);
        draw.AddLine(ridge, bottom, Tint(.72f, .94f, 1, fade * .7f), scale);

        // Each word has its own gentle entrance and exit, with no sudden flashes.
        var phraseTime = Math.Max(0, time - .55f);
        var index = Math.Min((int)(phraseTime / 2.1f), 2);
        var local = phraseTime - index * 2.1f;
        var wordFade = Math.Clamp(MathF.Min(local / .25f, (2.1f - local) / .3f), 0, 1) * fade;
        var word = index switch { 0 => "HEAR", 1 => "FEEL", _ => "THINK" };
        using var font = fonts?.Small.Push();
        var ratio = compact ? 1.1f * scale / Scale : 1f;
        var center = origin + new Vector2(0, 81) * scale;
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio,
            SnapToPixel(center - ImGui.CalcTextSize(word) * ratio / 2),
            ImGui.GetColorU32(new Vector4(.69f, .91f, 1, wordFade)), word);
    }

    private void DrawMothercrystalAura(Vector2 origin, float scale, float time, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        var fade = MothercrystalFade(time);
        var count = compact ? 4 : 10;
        for (var mote = 0; mote < count; mote++)
        {
            var rise = (time * .14f + mote * .618034f) % 1;
            var side = mote % 2 == 0 ? -1 : 1;
            var x = side * (55 + mote % 3 * 9) + MathF.Sin(time + mote) * 4;
            var point = origin + new Vector2(x, 112 - rise * 100) * scale;
            var alpha = MathF.Sin(rise * MathF.PI) * fade;
            var radius = (compact ? 1.4f : 2) * scale;
            draw.AddCircleFilled(point, radius * 3, Tint(.28f, .65f, 1, alpha * .045f), 16);
            draw.AddQuadFilled(point - new Vector2(0, radius * 1.6f), point + new Vector2(radius, 0),
                point + new Vector2(0, radius * 1.6f), point - new Vector2(radius, 0),
                Tint(.58f, .86f, 1, alpha * .7f));
        }
    }
}
