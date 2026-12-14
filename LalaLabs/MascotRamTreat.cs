using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float RamFeedDuration = 4;
    private bool ramDragging;
    private bool ramBoxHovered;
    private double? ramFeedStarted;
    private Vector2 ramDropPosition;
    private Vector2 ramGaze;
    private float RamFeedTime => ramFeedStarted is { } started ? (float)(ImGui.GetTime() - started) : -1;
    private bool RamMouthNearby(Vector2 origin, float scale) =>
        Vector2.Distance(ImGui.GetMousePos(), origin + new Vector2(0, 76) * scale) <= 38 * scale;

    private void ResetRamTreat()
    {
        ramDragging = ramBoxHovered = false;
        ramFeedStarted = null;
        ramGaze = Vector2.Zero;
    }

    private void UpdateRamTreat(Vector2 origin, float scale)
    {
        if (PromptOpen) { ResetRamTreat(); return; }
        if (RamFeedTime >= RamFeedDuration)
        {
            ramFeedStarted = null;
            idleMouseGaze = Vector2.Zero;
            idleGazeUpdatedAt = ImGui.GetTime();
            welcomeIdleCheckAt = ImGui.GetTime() + WelcomeIdleCheckInterval;
        }
        var cursor = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(origin + new Vector2(53, 92) * scale);
        var blocked = welcomeAction?.Action is IdleAction.Reboot or IdleAction.Zoomies or IdleAction.BotHub or IdleAction.GlassNudge or IdleAction.TheSnap or IdleAction.MyPrecious;
        ImGui.BeginDisabled(blocked || ramFeedStarted is not null);
        ImGui.InvisibleButton("##ram-treat-box", new Vector2(34, 40) * scale);
        ramBoxHovered = ImGui.IsItemHovered();
        if (ImGui.IsItemActivated())
        {
            ramDragging = true;
            welcomeAction = null;
            ramGaze = idleMouseGaze;
        }
        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(cursor);
        if (!ramDragging) return;
        if (!ImGui.IsMousePosValid() || ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            ResetRamTreat();
            return;
        }
        var delta = (ImGui.GetMousePos() - origin) / scale - new Vector2(0, 65);
        var target = new Vector2(Math.Clamp(delta.X / 6, -8, 8), Math.Clamp(delta.Y / 7, -5, 5));
        ramGaze = Vector2.Lerp(ramGaze, target, 1 - MathF.Exp(-12 * Math.Clamp(ImGui.GetIO().DeltaTime, 0, .1f)));
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        ramDragging = false;
        welcomeIdleCheckAt = ImGui.GetTime() + WelcomeIdleCheckInterval;
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.IsWindowHovered() && RamMouthNearby(origin, scale))
        {
            ramDropPosition = (ImGui.GetMousePos() - origin) / scale;
            ramFeedStarted = ImGui.GetTime();
        }
        else
        {
            idleMouseGaze = ramGaze;
            idleGazeUpdatedAt = ImGui.GetTime();
        }
    }

    private void DrawRamTreatBox(Vector2 origin, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => SnapToPixel(origin + new Vector2(x, y) * scale);
        if (ramBoxHovered || ramDragging)
            for (var layer = 3; layer >= 1; layer--)
                draw.AddRect(At(53 - layer, 102 - layer), At(87 + layer, 132 + layer),
                    ImGui.GetColorU32(Accent with { W = .06f }), 5 * scale, ImDrawFlags.None, 2 * scale);
        // Open lid and dark interior; the front panel masks the spare sticks.
        draw.AddQuadFilled(At(58, 103), At(62, 94), At(85, 96), At(83, 106), Tint(.11f, .20f, .27f));
        draw.AddLine(At(58, 103), At(62, 94), ImGui.GetColorU32(Accent with { W = .8f }), 1.5f * scale);
        draw.AddLine(At(62, 94), At(85, 96), ImGui.GetColorU32(Accent with { W = .8f }), 1.5f * scale);
        draw.AddQuadFilled(At(54, 108), At(81, 108), At(87, 103), At(60, 103), Tint(.055f, .11f, .16f));
        DrawRamStick(draw, At(64, 105), scale * .52f, -1.25f);
        DrawRamStick(draw, At(77, 106), scale * .52f, -1.15f);
        draw.AddQuadFilled(At(81, 109), At(87, 104), At(87, 128), At(81, 132), Tint(.12f, .22f, .30f));
        draw.AddRectFilled(At(54, 108), At(82, 132), Tint(.18f, .30f, .39f), 3 * scale);
        draw.AddRect(At(54, 108), At(82, 132), ImGui.GetColorU32(Accent with { W = .7f }), 3 * scale);
        draw.AddLine(At(55, 109), At(81, 109), ImGui.GetColorU32(Accent), 1.6f * scale);
        using (fonts?.Small.Push())
        {
            const string label = "RAM";
            var ratio = .83f * scale / Scale;
            var textSize = ImGui.CalcTextSize(label) * ratio;
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio, SnapToPixel(At(68, 120) - textSize / 2),
                Tint(.91f, .97f, 1), label);
        }
        if (ramBoxHovered && !ramDragging) ShowTooltip("Drag a RAM treat to your bot");
        if (ramDragging)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            DrawRamStick(ImGui.GetForegroundDrawList(), ImGui.GetMousePos(), scale, -.22f);
        }
    }

    private static void DrawRamStick(ImDrawListPtr draw, Vector2 center, float scale, float angle, float remaining = 1)
    {
        var cosine = MathF.Cos(angle);
        var sine = MathF.Sin(angle);
        Vector2 At(float x, float y) => center + new Vector2(x * cosine - y * sine, x * sine + y * cosine) * scale;
        // A single PCB silhouette, readable chips and gold contacts at home-screen size.
        var left = -17 + (1 - remaining) * 34;
        draw.AddQuadFilled(At(left, -6), At(17, -6), At(17, 6), At(left, 6), 0xFF78B86Fu);
        draw.AddLine(At(left, -6), At(17, -6), 0xFFA5D9A0u, scale);
        for (var chip = 0; chip < 3; chip++)
        {
            var x = -13 + chip * 10;
            if (x < left) continue;
            draw.AddQuadFilled(At(x, -4), At(x + 7, -4), At(x + 7, 3), At(x, 3), 0xFF29352Bu);
        }
        for (var pin = 0; pin < 12; pin++)
        {
            var x = -15 + pin * 2.6f;
            if (x < left) continue;
            draw.AddQuadFilled(At(x, 4), At(x + 1.5f, 4), At(x + 1.5f, 7), At(x, 7), 0xFF83DDF3u);
        }
    }

    private void DrawRamTreatFace(Vector2 origin, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var time = RamFeedTime;
        var happy = time >= 1.35f;
        var fade = happy ? Math.Clamp((RamFeedDuration - time) / .35f, 0, 1) : 1;
        var colour = ImGui.GetColorU32(MascotScreenColour);
        for (var side = -1; side <= 1; side += 2)
        {
            var x = side * 14.5f;
            if (happy)
            {
                draw.AddBezierCubic(At(x - 6, 64), At(x - 4, 64 - 9 * fade), At(x + 4, 64 - 9 * fade), At(x + 6, 64), colour, 2.2f * scale);
                if (fade < 1) draw.AddCircleFilled(At(x, 64), 5.5f * scale, ImGui.GetColorU32(MascotScreenColour with { W = 1 - fade }));
            }
            else draw.AddCircleFilled(At(x + ramGaze.X, 64 + ramGaze.Y), 5.5f * scale, colour);
        }
        if (happy)
            draw.AddBezierCubic(At(-6, 76), At(-3, 82), At(3, 82), At(6, 76), colour, 2 * scale);
        else
        {
            var eager = ramDragging && RamMouthNearby(origin, scale);
            var chew = time >= 0 ? 3 + 2 * MathF.Abs(MathF.Sin(time * 14)) : eager ? 6 : 2;
            draw.AddRectFilled(At(-5, 76 - chew / 2), At(5, 76 + chew / 2), colour, 4 * scale);
        }
    }

    private void DrawRamNibble(Vector2 origin, float scale)
    {
        var time = RamFeedTime;
        if (time < 0 || time >= 1.35f) return;
        var draw = ImGui.GetWindowDrawList();
        var travel = Math.Clamp(time / .38f, 0, 1);
        travel = travel * travel * (3 - 2 * travel);
        var point = Vector2.Lerp(ramDropPosition, new Vector2(10, 78), travel);
        // Draw each remaining bite inward, rather than leaving the shortened
        // stick floating beside his mouth before it disappears.
        point.X -= Math.Clamp((time - .55f) / .8f, 0, 1) * 16;
        var remaining = time < .55f ? 1 : time < .92f ? .66f : .33f;
        DrawRamStick(draw, origin + point * scale, scale * (1 - .2f * travel), -.22f, remaining);
        for (var crumb = 0; crumb < 4; crumb++)
        {
            var age = time - (.55f + crumb * .16f);
            if (age < 0 || age > .4f) continue;
            var center = origin + new Vector2(-4 + crumb * 4, 80 + age * 28) * scale;
            draw.AddCircleFilled(center, 1.5f * scale, ImGui.GetColorU32(MascotScreenColour with { W = 1 - age / .4f }), 8);
        }
    }

    private float RamDanceEnergy()
    {
        var time = RamFeedTime;
        return time < 1.35f ? 0 : Math.Clamp(MathF.Min((time - 1.35f) / .3f, (RamFeedDuration - time) / .45f), 0, 1);
    }

    private void DrawRamFinMotion(ImDrawListPtr draw, int start, Vector2 hinge, int side)
    {
        var energy = RamDanceEnergy();
        RotateBotFin(draw, start, hinge, -side * (.2f + .15f * MathF.Sin(RamFeedTime * 18)) * energy);
    }

    private void DrawRamTreatMotion(ImDrawListPtr draw, int start, Vector2 origin, float scale, float hover)
    {
        var time = RamFeedTime;
        var dance = RamDanceEnergy();
        var lean = ramDragging ? Math.Clamp(ramGaze.X / 8, -1, 1) : time < 1.35f ? .65f : 0;
        var angle = lean * .045f + MathF.Sin(time * 12) * .09f * dance;
        var lift = new Vector2(lean * 3 + MathF.Sin(time * 12) * 3 * dance, -MathF.Abs(MathF.Sin(time * 12)) * 4 * dance) * scale;
        var pivot = origin + new Vector2(0, 112 + hover) * scale;
        var cosine = MathF.Cos(angle);
        var sine = MathF.Sin(angle);
        for (var index = start; index < draw.VtxBuffer.Size; index++)
        {
            var vertex = draw.VtxBuffer[index];
            var offset = vertex.Pos - pivot;
            vertex.Pos = pivot + lift + new Vector2(offset.X * cosine - offset.Y * sine, offset.X * sine + offset.Y * cosine);
            draw.VtxBuffer[index] = vertex;
        }
    }
}
