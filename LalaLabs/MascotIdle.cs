using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private enum IdleAction { Sleepy, Shy, Surprise, Dance, Pong, Flask, Screensaver, Wah, Hi, Heart, Zz, Scrunch, Cookie, Laser, Reboot, Tetris, Aquarium, WindowCleaning, PixelPet, Zoomies, MusicDance, Pet, ChristmasTree, Mothercrystal, GlassNudge, SpaceCrawl, TinySneeze, Bubblegum, BalanceWobble, PaperPlane, MagnetTrouble, BatterySnack, BotHub, RamPlease, PortalCake, DefyingGravity, SortingHat, IronBot, TheSnap, MyPrecious, ShallNotPass, CreeperSurprise, ButterflyVisitor }

    private const double WelcomeIdleCheckInterval = 3;
    private const double DockIdleCheckInterval = 30;
    private const double WelcomeIdlePlayChance = .70;
    private const double WelcomeReelSpeed = .88;
    private const float SleepyWakeTime = 2.15f * 1.30f;
    private const double GreetingDuration = 2.3;
    private const double ScrunchDuration = .85;
    private const double RebootSinkAt = .7;
    private const double RebootHiddenAt = 1.6;
    private const double RebootRiseAt = RebootHiddenAt + 2;
    private const double RebootDuration = 4.5;
    private readonly Queue<double> welcomeClicks = new();
    private static readonly (IdleAction Action, double Seconds)[] RandomIdleActions =
    [
        (IdleAction.Sleepy, SleepyWakeTime + .85),
        (IdleAction.Shy, 2.7),
        (IdleAction.Surprise, 2.4),
        (IdleAction.Dance, 4.6),
        (IdleAction.Pong, 3.35),
        (IdleAction.Flask, 4.2),
        (IdleAction.Screensaver, 9.1),
        (IdleAction.Wah, 2.0),
        (IdleAction.Heart, 3.7),
        (IdleAction.Zz, 4.0),
        (IdleAction.Cookie, 3.4),
        (IdleAction.Laser, 7.6),
        (IdleAction.Tetris, BotTetris.Duration),
        (IdleAction.Aquarium, 7.5),
        (IdleAction.WindowCleaning, 4.4),
        (IdleAction.PixelPet, 7.3),
        (IdleAction.Zoomies, 4.0),
        (IdleAction.MusicDance, MusicDanceDuration),
        (IdleAction.ChristmasTree, ChristmasTreeDuration),
        (IdleAction.Mothercrystal, MothercrystalDuration),
        (IdleAction.TinySneeze, TinySneezeDuration),
        (IdleAction.Bubblegum, BubblegumDuration),
        (IdleAction.BalanceWobble, BalanceWobbleDuration),
        (IdleAction.BatterySnack, BatterySnackDuration),
        (IdleAction.BotHub, BotHubDuration),
        (IdleAction.PortalCake, PortalCakeDuration),
        (IdleAction.SortingHat, SortingHatDuration),
        (IdleAction.IronBot, IronBotDuration),
        (IdleAction.TheSnap, TheSnapDuration),
        (IdleAction.CreeperSurprise, CreeperSurpriseDuration),
    ];
    private static readonly (IdleAction Action, double Seconds)[] FullSizeIdleActions =
        [.. RandomIdleActions, (IdleAction.GlassNudge, GlassNudgeDuration), (IdleAction.SpaceCrawl, SpaceCrawlDuration),
            (IdleAction.PaperPlane, PaperPlaneDuration), (IdleAction.MagnetTrouble, MagnetTroubleDuration),
            (IdleAction.RamPlease, RamPleaseDuration), (IdleAction.DefyingGravity, DefyingGravityDuration),
            (IdleAction.MyPrecious, MyPreciousDuration),
            (IdleAction.ShallNotPass, ShallNotPassDuration), (IdleAction.ButterflyVisitor, ButterflyVisitorDuration)];
    private static readonly (IdleAction Action, double Seconds)[] MiniIdleActions =
        [.. RandomIdleActions, (IdleAction.Hi, GreetingDuration)];
    private static readonly (float Time, Vector2 Position)[] LaserStops =
    [
        (0, new(58, 47)), (1.35f, new(64, 77)), (2.25f, new(48, 99)),
        (2.39f, new(-58, 42)), (3.85f, new(-65, 77)),
        (3.99f, new(58, 39)), (5.3f, new(60, 83)),
        (5.44f, new(-53, 104)), (6.7f, new(-64, 65)), (7.6f, new(-53, 39)),
    ];

    private static Vector2 LaserPosition(float time)
    {
        time = Math.Clamp(time, 0, LaserStops[^1].Time);
        for (var index = 1; index < LaserStops.Length; index++)
        {
            var from = LaserStops[index - 1];
            var to = LaserStops[index];
            if (time > to.Time) continue;
            var travel = (time - from.Time) / (to.Time - from.Time);
            var ease = travel * travel * (3 - 2 * travel);
            var position = Vector2.Lerp(from.Position, to.Position, ease);
            // A little curved drift between pauses; short segments make the sudden darts.
            return position + new Vector2(MathF.Sin(time * 2.4f) * 1.8f, MathF.Cos(time * 2) * 1.4f) * MathF.Sin(travel * MathF.PI);
        }
        return LaserStops[^1].Position;
    }
    private (IdleAction Action, double Seconds, double Started)? welcomeAction;
    private double? welcomeIdleCheckAt;
    private bool welcomeMascotHovered;
    private bool welcomeIdleCompact;
    private IdleAction? lastRandomIdleAction;

    private void ResetWelcomeIdle()
    {
        ResetRamTreat();
        welcomeAction = null;
        welcomeIdleCheckAt = null;
        welcomeMascotHovered = false;
        welcomeClicks.Clear();
        idleMouseGaze = Vector2.Zero;
        idleGazeUpdatedAt = -1;
    }

    private void UpdateWelcomeIdle(bool hovered, bool clicked, bool compact, bool petHovered)
    {
        var now = ImGui.GetTime();
        var checkInterval = compact ? DockIdleCheckInterval : WelcomeIdleCheckInterval;
        if (welcomeIdleCheckAt is null || welcomeIdleCompact != compact)
        {
            welcomeIdleCompact = compact;
            welcomeIdleCheckAt = now + checkInterval;
        }
        // A full-size prop action must also stop if the window is minimised
        // midway through it, not merely be absent from the mini random pool.
        if (compact && (welcomeAction?.Action is IdleAction.GlassNudge or IdleAction.SpaceCrawl or IdleAction.PaperPlane or IdleAction.MagnetTrouble or IdleAction.RamPlease
            || welcomeAction is { } fullSize && IsFullSizePopCulture(fullSize.Action)))
            welcomeAction = null;

        if (welcomeAction is { } active && (now - active.Started) * (active.Action == IdleAction.Reboot ? 1 : WelcomeReelSpeed) >= active.Seconds)
        {
            welcomeAction = null;
            welcomeIdleCheckAt = now + checkInterval;
        }

        if (welcomeAction?.Action is IdleAction.Reboot or IdleAction.Pet or IdleAction.BotHub or IdleAction.TheSnap or IdleAction.MyPrecious)
        {
            welcomeMascotHovered = hovered;
            return;
        }
        while (welcomeClicks.TryPeek(out var first) && now - first >= 60) welcomeClicks.Dequeue();
        if (clicked && petHovered)
        {
            welcomeAction = (IdleAction.Pet, PetDuration, now);
            welcomeMascotHovered = hovered;
            return;
        }
        if (clicked)
        {
            welcomeClicks.Enqueue(now);
            if (welcomeClicks.Count >= 6)
            {
                welcomeClicks.Clear();
                welcomeAction = (IdleAction.Reboot, RebootDuration, now);
            }
            else welcomeAction = (IdleAction.Scrunch, ScrunchDuration, now);
        }
        else if (!compact && hovered && !welcomeMascotHovered && welcomeAction is null)
            welcomeAction = (IdleAction.Hi, GreetingDuration, now);
        welcomeMascotHovered = hovered;

        if (welcomeAction is null && !petHovered && now >= welcomeIdleCheckAt.Value)
        {
            welcomeIdleCheckAt = now + checkInterval;
            if (Random.Shared.NextDouble() < WelcomeIdlePlayChance)
            {
                var choices = compact ? MiniIdleActions : FullSizeIdleActions;
                var lastIndex = -1;
                for (var i = 0; i < choices.Length; i++)
                    if (choices[i].Action == lastRandomIdleAction) { lastIndex = i; break; }
                var index = Random.Shared.Next(choices.Length - (lastIndex >= 0 ? 1 : 0));
                if (lastIndex >= 0 && index >= lastIndex) index++;
                var (action, seconds) = choices[index];
                lastRandomIdleAction = action;
                welcomeAction = (action, seconds, now);
            }
        }
    }

    private bool DrawWelcomeIdle(Vector2 origin, float scale, bool hovered, bool clicked, bool compact, out Action? speechOverlay, float alpha = 1)
    {
        speechOverlay = null;
        if (welcomeAction is not { } clip) return false;
        var speed = clip.Action == IdleAction.Reboot ? 1 : WelcomeReelSpeed;
        var draw = ImGui.GetWindowDrawList();
        var vertexStart = draw.VtxBuffer.Size;
        speechOverlay = DrawIdleAction(clip.Action, (float)((ImGui.GetTime() - clip.Started) * speed), (float)clip.Seconds, origin, scale, compact);
        if (alpha < 1)
            for (var index = vertexStart; index < draw.VtxBuffer.Size; index++)
            {
                var vertex = draw.VtxBuffer[index];
                vertex.Col = (vertex.Col & 0x00FFFFFFu) | ((uint)((vertex.Col >> 24) * alpha) << 24);
                draw.VtxBuffer[index] = vertex;
            }
        return true;
    }

    private static float RebootSink(double time)
    {
        if (time < RebootSinkAt) return 0;
        if (time < RebootHiddenAt)
        {
            var travel = (float)((time - RebootSinkAt) / (RebootHiddenAt - RebootSinkAt));
            return 180 * travel * travel;
        }
        if (time < RebootRiseAt) return 180;
        var rise = Math.Clamp((float)((time - RebootRiseAt) / .65), 0, 1);
        return 180 * (1 - rise) * (1 - rise) * (1 - rise);
    }

    private Action? DrawIdleAction(IdleAction action, float time, float duration, Vector2 origin, float scale, bool compact)
    {
        var draw = ImGui.GetWindowDrawList();
        var mint = ImGui.GetColorU32(MascotScreenColour);
        var blush = Tint(.98f, .56f, .63f);
        var blushGlow = Tint(1, .33f, .47f, .095f);
        string? speech = null;
        var speechStart = 0f;
        var speechEnd = duration;
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        void Line(Vector2 a, Vector2 b, uint color, float width = 1.4f) =>
            draw.AddLine(origin + a * scale, origin + b * scale, color, width * scale);
        void Dot(float x, float y, float radius, uint color) => draw.AddCircleFilled(At(x, y), radius * scale, color);
        void Eyes(float offset = 0, float radius = 5.5f)
        {
            Dot(-14.5f + offset, 64, radius, mint);
            Dot(14.5f + offset, 64, radius, mint);
        }
        void Arc(float x, float y, bool cheerful) =>
            draw.AddBezierCubic(At(x - 5, y), At(x - 3, y + (cheerful ? -5 : 5)),
                At(x + 3, y + (cheerful ? -5 : 5)), At(x + 5, y), mint, 1.6f * scale);
        void Grin()
        {
            Arc(-14.5f, 64, true);
            Arc(14.5f, 64, true);
            Arc(0, 75, false);
        }
        void Startled()
        {
            Eyes(radius: 7);
            draw.AddCircle(At(0, 77), 3.2f * scale, mint, 12, 1.5f * scale);
        }
        void DrawLabel(string text, Vector2 center, uint color, float ratio)
        {
            using var font = fonts?.Small.Push();
            var pos = SnapToPixel(center - ImGui.CalcTextSize(text) * ratio / 2);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio, pos, color, text);
        }
        void Label(string text, float x, float y, uint color) => DrawLabel(text, At(x, y), color, compact ? scale / Scale : 1f);
        void Spark(float x, float y, float radius) =>
            draw.AddQuadFilled(At(x, y - radius), At(x + radius, y), At(x, y + radius), At(x - radius, y), mint);
        void Heart(Vector2 center, float size, float alpha)
        {
            var beat = (1 + .08f * MathF.Sin(time * 5)) * size;
            var pink = Tint(1, .61f, .69f, alpha);
            draw.AddCircleFilled(center + new Vector2(-3.2f, -1.5f) * beat, 3.9f * beat, pink);
            draw.AddCircleFilled(center + new Vector2(3.2f, -1.5f) * beat, 3.9f * beat, pink);
            draw.AddTriangleFilled(center + new Vector2(-7 * beat, 0), center + new Vector2(7 * beat, 0),
                center + new Vector2(0, 7 * beat), pink);
        }
        void Dance(float beat, float stumble = 0)
        {
            var sway = MathF.Sin(beat);
            var x = 6 * sway;
            var hip = new Vector2(x, 72);
            var shoulders = new Vector2(x + 2 * sway - 9 * stumble, 63);
            Dot(shoulders.X, 57, 3.6f, mint);
            Line(shoulders, hip, mint, 2);
            Line(shoulders, shoulders + new Vector2(-10, 5 - 9 * sway), mint, 2);
            Line(shoulders, shoulders + new Vector2(10, 5 + 9 * sway), mint, 2);
            Line(hip, hip + new Vector2(-6 - 3 * sway, 9), mint, 2);
            Line(hip, hip + new Vector2(6 - 3 * sway, 9 + 2 * sway), mint, 2);
        }

        // These actions move the completed chassis vertices, including the face. Its clip
        // must remain the outer window/dock clip rather than the stationary face box.
        var movingChassis = action is IdleAction.Zoomies or IdleAction.MusicDance or IdleAction.Pet or IdleAction.GlassNudge
            || IsPopCultureAction(action)
            || IsPlayfulAction(action);
        draw.PushClipRect(movingChassis ? draw.GetClipRectMin() : At(-34, 47),
            movingChassis ? draw.GetClipRectMax() : At(34, 88), true);
        try
        {
            if (compact)
            {
                var screenText = action switch
                {
                    IdleAction.Hi => "HI!",
                    IdleAction.Wah => "WAH!",
                    IdleAction.Surprise when time is >= .55f and < 1.7f => "WAH!",
                    IdleAction.Cookie when time >= duration * .55f => "cookie?",
                    _ => null,
                };
                if (screenText is not null)
                {
                    DrawLabel(screenText, At(0, 67), mint, 1.35f * scale / Scale);
                    return null;
                }
                if (action == IdleAction.Heart)
                {
                    Heart(At(0, 64), 1.8f * scale, 1);
                    return null;
                }
            }

            switch (action)
            {
                case IdleAction.PortalCake:
                case IdleAction.DefyingGravity:
                case IdleAction.SortingHat:
                case IdleAction.IronBot:
                case IdleAction.TheSnap:
                case IdleAction.MyPrecious:
                case IdleAction.ShallNotPass:
                case IdleAction.CreeperSurprise:
                case IdleAction.ButterflyVisitor:
                    DrawPopCultureFace(action, origin, scale, time);
                    break;
                case IdleAction.RamPlease:
                    DrawRamPleaseFace(origin, scale, time);
                    speech = "RAM pls";
                    speechStart = 1.25f;
                    speechEnd = RamPleaseDuration - .45f;
                    break;
                case IdleAction.BotHub:
                    DrawBotHubScreen(origin, scale, time);
                    break;
                case IdleAction.TinySneeze:
                case IdleAction.Bubblegum:
                case IdleAction.BalanceWobble:
                case IdleAction.PaperPlane:
                case IdleAction.MagnetTrouble:
                case IdleAction.BatterySnack:
                    DrawPlayfulFace(action, origin, scale, time);
                    break;
                case IdleAction.SpaceCrawl:
                    if (time > SpaceCrawlDuration - .4f) Grin();
                    else DrawSpaceCrawl(origin, scale, time);
                    break;
                case IdleAction.GlassNudge:
                    var glassGaze = GlassNudgeGaze(time);
                    Dot(-14.5f + glassGaze.X, 64 + glassGaze.Y, 5.5f, mint);
                    Dot(14.5f + glassGaze.X, 64 + glassGaze.Y, 5.5f, mint);
                    Arc(0, 76, false);
                    break;
                case IdleAction.Mothercrystal:
                    if (time > MothercrystalDuration - .4f) Grin();
                    else DrawMothercrystalScreen(origin, scale, time, compact);
                    break;
                case IdleAction.ChristmasTree:
                    if (time > ChristmasTreeDuration - .4f) Grin();
                    else DrawChristmasTree(origin, scale, time);
                    break;
                case IdleAction.Pet:
                    Grin();
                    break;
                case IdleAction.MusicDance:
                    if (time > MusicDanceDuration - .35f) Grin();
                    else DrawMusicVisualiser(origin, scale, time);
                    break;
                case IdleAction.Zoomies:
                    Eyes(time < 3.45f ? 4 : 0);
                    Arc(0, 76, false);
                    break;
                case IdleAction.Aquarium:
                    DrawTinyAquarium(origin, scale, time);
                    break;
                case IdleAction.WindowCleaning:
                    DrawWindowCleaning(origin, scale, time);
                    break;
                case IdleAction.PixelPet:
                    DrawPixelPet(origin, scale, time);
                    break;
                case IdleAction.Tetris:
                    DrawBotTetris(origin, scale, time);
                    break;
                case IdleAction.Reboot:
                    if (time < RebootRiseAt)
                    {
                        var white = Tint(.93f, .97f, 1);
                        draw.AddRectFilled(At(-34, 47), At(34, 88), Tint(.035f, .20f, .69f), 10 * scale);
                        DrawLabel(":(", At(-17, 60), white, 1.4f * scale / Scale);
                        Line(new(-26, 71), new(22, 71), white, .8f);
                        Line(new(-26, 74), new(8, 74), Tint(.70f, .83f, 1), .7f);
                        DrawLabel("REBOOT…", At(0, 83), white, .6f * scale / Scale);
                    }
                    else { Eyes(); Arc(0, 76, false); }
                    break;
                case IdleAction.Laser:
                    var target = LaserPosition(time - .09f) - new Vector2(0, 64);
                    var attention = Math.Clamp(MathF.Min(time / .3f, (duration - time) / .4f), 0, 1);
                    var gaze = new Vector2(Math.Clamp(target.X / 64, -1, 1) * 8,
                        Math.Clamp(target.Y / 40, -1, 1) * 6) * attention;
                    Dot(-14.5f + gaze.X, 64 + gaze.Y, 6, mint);
                    Dot(14.5f + gaze.X, 64 + gaze.Y, 6, mint);
                    Arc(0, 77, false);
                    break;
                case IdleAction.Sleepy:
                    if (time < SleepyWakeTime)
                    {
                        var lid = Math.Clamp(1 - time * 1.6f, .15f, 1);
                        draw.AddRectFilled(At(-18, 64 - 4 * lid), At(-8, 65 + 4 * lid), mint, 2.5f * scale);
                        draw.AddRectFilled(At(4, 64 - 4 * lid), At(14, 65 + 4 * lid), mint, 2.5f * scale);
                        Dot(-2, 77, 2, mint);
                        if (time > .7f)
                            Label("z", 23, 68 - 15 * (time - .7f) / (SleepyWakeTime - .7f), mint);
                    }
                    else Startled();
                    break;
                case IdleAction.Shy:
                    Eyes(5 * MathF.Sin(time * 1.8f));
                    for (var side = -1; side <= 1; side += 2)
                    {
                        var cheek = side * 22;
                        for (var slash = -1; slash <= 1; slash++)
                        {
                            var x = cheek + slash * 3.5f;
                            var bottom = new Vector2(x - 1.2f, 75);
                            var top = new Vector2(x + 1.2f, 71);
                            Line(bottom, top, blushGlow, 6);
                            Line(bottom, top, blush, 1.15f);
                        }
                    }
                    Arc(0, 76, false);
                    break;
                case IdleAction.Surprise:
                    if (time < 1.7f) Startled();
                    else Grin();
                    speech = "WAH!";
                    speechStart = .55f;
                    speechEnd = 1.7f;
                    break;
                case IdleAction.Dance:
                    if (time < 3.6f)
                    {
                        var stumble = MathF.Sin(MathF.PI * Math.Clamp((time - 1.25f) / .6f, 0, 1));
                        Dance(time * 7, stumble);
                        if (stumble > .4f) Label("!", 24, 61, mint);
                        if (time > 2.75f) Spark(-24, 58, 3);
                    }
                    else Grin();
                    break;
                case IdleAction.Pong:
                    {
                        var rally = time / .86f;
                        var leg = (int)rally;
                        var travel = rally - leg;
                        var x = -26 + 52 * (leg % 2 == 0 ? travel : 1 - travel);
                        if (time > 3.1f) x -= (time - 3.1f) * 80;
                        var y = 66 + 9 * MathF.Sin(time * 3);
                        var miss = Math.Clamp((time - 2.7f) / .35f, 0, 1);
                        var leftY = y + (55 - y) * (miss * miss * (3 - 2 * miss));
                        for (var mark = 54; mark <= 82; mark += 7)
                            Line(new Vector2(0, mark), new Vector2(0, mark + 3), Tint(.35f, .61f, .54f, .55f));
                        Line(new Vector2(-28, leftY - 5), new Vector2(-28, leftY + 5), mint, 2);
                        Line(new Vector2(28, y - 5), new Vector2(28, y + 5), mint, 2);
                        Dot(x, y, 2.2f, mint);
                    }
                    break;
                case IdleAction.Flask:
                    if (time < 2.5f)
                    {
                        draw.PathLineTo(At(-3, 58));
                        draw.PathLineTo(At(-3, 66));
                        draw.PathLineTo(At(-11, 79));
                        draw.PathLineTo(At(-9, 82));
                        draw.PathLineTo(At(9, 82));
                        draw.PathLineTo(At(11, 79));
                        draw.PathLineTo(At(3, 66));
                        draw.PathLineTo(At(3, 58));
                        draw.PathStroke(mint, ImDrawFlags.None, 1.6f * scale);
                        Line(new Vector2(-5, 58), new Vector2(5, 58), mint);
                        Line(new Vector2(-8, 77), new Vector2(8, 77), mint, 2);
                        for (var bubble = 0; bubble < 3; bubble++)
                        {
                            var lift = (time * 1.4f + bubble / 3f) % 1;
                            var rise = 15 + 13 * Math.Clamp((time - 1.45f) / .55f, 0, 1);
                            Dot((bubble - 1) * (1 + lift * 3), 77 - lift * rise, 1.1f + .65f * lift, mint);
                        }
                    }
                    else
                    {
                        if (time > 3.15f) Eyes(radius: time < 3.35f ? 3.2f : 5.5f);
                        if (time > 3.6f) Arc(0, 76, false);
                        var fog = .63f * Math.Clamp((3.85f - time) / 1.35f, 0, 1);
                        for (var cloud = -2; cloud <= 2; cloud++)
                            Dot(cloud * (7 + (time - 2.5f) * 12), 70 - (time - 2.5f) * 10 + 3 * (cloud % 2),
                                13, Tint(.57f, .79f, .71f, fog));
                    }
                    break;
                case IdleAction.Screensaver:
                    if (time < 7.7f)
                    {
                        // Both axes meet their outer edge at the same time for the corner hit.
                        var travelTime = MathF.Min(time * .37f, 2.84f);
                        var xWave = 1 - MathF.Abs((travelTime + .68f) / 1.76f % 2 - 1);
                        var yWave = 1 - MathF.Abs((travelTime + .92f) / .94f % 2 - 1);
                        Spark(-28 + 56 * xWave, 52 + 30 * yWave, 3);
                    }
                    else Grin();
                    break;
                case IdleAction.Wah:
                    Startled();
                    speech = "WAH!";
                    speechStart = .35f;
                    break;
                case IdleAction.Hi:
                    Dot(-14.5f, 64, 5.5f, mint);
                    Arc(14.5f, 65, true);
                    Arc(0, 76, false);
                    speech = "HI!";
                    break;
                case IdleAction.Scrunch:
                    Line(new Vector2(-20, 59), new Vector2(-10, 64), mint, 2);
                    Line(new Vector2(-10, 64), new Vector2(-20, 69), mint, 2);
                    Line(new Vector2(20, 59), new Vector2(10, 64), mint, 2);
                    Line(new Vector2(10, 64), new Vector2(20, 69), mint, 2);
                    Arc(0, 79, true);
                    break;
                case IdleAction.Heart:
                    Grin();
                    break;
                case IdleAction.Cookie:
                    var cookieY = 67 + 1.6f * MathF.Sin(time * 2.8f);
                    draw.AddCircle(At(0, cookieY), 13 * scale, Tint(.54f, .92f, .79f, .13f), 24, 4 * scale);
                    draw.AddCircle(At(0, cookieY), 13 * scale, mint, 24, 1.5f * scale);
                    foreach (var chip in new ReadOnlySpan<Vector2>([new(-4, -6), new(5, -4), new(0, 0), new(-6, 4), new(4, 6)]))
                    {
                        var pixel = At(chip.X, cookieY + chip.Y);
                        draw.AddRectFilled(pixel - new Vector2(scale), pixel + new Vector2(scale), mint);
                    }
                    speech = "cookie?";
                    break;
                case IdleAction.Zz:
                    Arc(-14, 71, false);
                    Arc(5, 71, false);
                    var drift = time % 1.5f / 1.5f;
                    Label("Zz", 19 + 3 * MathF.Sin(time * 2), 63 - drift * 10,
                        ImGui.GetColorU32(MascotScreenColour with { W = MathF.Sin(drift * MathF.PI) }));
                    break;
            }
        }
        finally { draw.PopClipRect(); }

        if (IsPopCultureAction(action))
            return () => DrawPopCultureProps(action, origin, scale, time, compact);

        if (IsPlayfulAction(action))
            return () => DrawPlayfulProps(action, origin, scale, time, compact);

        if (action == IdleAction.ChristmasTree)
            return () => DrawChristmasSnow(origin, scale, time, compact);

        if (action == IdleAction.GlassNudge && !compact)
            return () => DrawGlassNudgeProps(origin, scale, time);

        if (action == IdleAction.SpaceCrawl && !compact)
            return () => DrawSpaceShips(origin, scale, time);

        if (action == IdleAction.Mothercrystal)
            return () => DrawMothercrystalAura(origin, scale, time, compact);

        if (action == IdleAction.Laser)
        {
            // The dot travels around the whole bot, above accessories rather than inside the face clip.
            return () =>
            {
                var position = origin + LaserPosition(time) * scale;
                var fade = Math.Clamp(MathF.Min(time, duration - time) / .25f, 0, 1);
                var pulse = 1 + .10f * MathF.Sin(time * 8);
                draw.AddCircleFilled(position, 8 * scale * pulse, Tint(1, .08f, .12f, .06f * fade), 24);
                draw.AddCircleFilled(position, 4.5f * scale * pulse, Tint(1, .09f, .13f, .19f * fade), 20);
                draw.AddCircleFilled(position, 2.2f * scale, Tint(1, .12f, .16f, fade), 16);
                draw.AddCircleFilled(position - new Vector2(.4f * scale), .8f * scale, Tint(1, .8f, .75f, fade), 12);
            };
        }

        if (!compact && (speech is not null || action == IdleAction.Heart) && time >= speechStart && time < speechEnd)
        {
            // Defer the bubble until equipment has been drawn so hats stay behind it.
            return () =>
            {
                var fade = Math.Clamp(MathF.Min(time - speechStart, speechEnd - time) / .25f, 0, 1);
                var alpha = fade * fade * (3 - 2 * fade);
                var y = -6 + (1 - alpha) * 4;
                y += HomeSpeechOffset(At(0, y).Y, 10 * scale, scale) / scale;
                var halfWidth = action == IdleAction.RamPlease ? 33 : action == IdleAction.Cookie ? 29 : speech == "WAH!" ? 24 : 16;
                var edge = Tint(.37f, .62f, .56f, alpha);
                var fill = Tint(.10f, .19f, .18f, alpha);
                draw.AddRectFilled(At(-halfWidth, y - 10), At(halfWidth, y + 10), edge, 7 * scale);
                draw.AddTriangleFilled(At(-5, y + 8), At(5, y + 8), At(0, y + 16), edge);
                draw.AddRectFilled(At(1 - halfWidth, y - 9), At(halfWidth - 1, y + 9), fill, 6 * scale);
                draw.AddTriangleFilled(At(-4, y + 8), At(4, y + 8), At(0, y + 14), fill);
                if (speech is null) Heart(At(0, y), scale, alpha);
                else Label(speech, 0, y, ImGui.GetColorU32(MascotScreenColour with { W = alpha }));
                };
        }
        return null;
    }
}
