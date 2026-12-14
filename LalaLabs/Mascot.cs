using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private float manualLipMouth;
    private enum MascotExpression { Welcome, Analysing, Converting, ReadyToTest, NeedsReview, ScanningFolder, FolderScanned, Customisation, Restoring, Introduction, IntroductionChoice, Recording }

    private void DrawMascot(MascotExpression expression, float size = 1)
    {
        var origin = ImGui.GetCursorScreenPos() + new Vector2(ImGui.GetContentRegionAvail().X / 2, 0);
        var scale = Scale * size;
        var headroom = expression is MascotExpression.Converting or MascotExpression.Restoring ? 80 * scale : 0;
        origin.Y += headroom;
        if (expression == MascotExpression.Analysing) origin.X -= 30 * scale;
        var hovered = expression == MascotExpression.Welcome && ImGui.IsWindowHovered()
            && ImGui.IsMouseHoveringRect(origin + new Vector2(-61, -8) * scale, origin + new Vector2(61, 127) * scale);
        DrawMascotArt(expression, origin, scale, hovered, hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left));
        ImGui.Dummy(new Vector2(0, 157 * scale + headroom));
    }

    private void DrawMascotArt(MascotExpression expression, Vector2 origin, float scale, bool hovered, bool clicked, bool compact = false,
        BotAppearance? appearance = null, bool studio = false)
    {
        appearance ??= supporterMembership.Latest.Active ? botAppearance : new();
        var previousScreenColour = renderingBotScreenColour;
        renderingBotScreenColour = appearance.ScreenColour == 0 ? Accent
            : BotEquipmentPalette.Choices[BotEquipmentPalette.Valid(appearance.ScreenColour)].Colour;
        try
        {
        var draw = ImGui.GetWindowDrawList();
        if (!compact && !studio) DrawMascotHero(origin, scale);
        var time = (float)ImGui.GetTime();
        var ramHome = expression == MascotExpression.Welcome && !compact && screen == Screen.Welcome
            && !settingsOpen && !helpOpen && !botEditorOpen;
        if (ramHome) UpdateRamTreat(origin, scale);
        var ramActive = ramHome && (ramDragging || ramFeedStarted is not null);
        var petHovered = expression == MascotExpression.Welcome && hovered
            && !ramActive
            && welcomeAction?.Action is not (IdleAction.Reboot or IdleAction.Zoomies or IdleAction.BotHub or IdleAction.TheSnap or IdleAction.MyPrecious)
            && ImGui.IsMouseHoveringRect(origin + new Vector2(-34, -8) * scale - (compact ? new Vector2(3, 0) * Scale : Vector2.Zero),
                origin + new Vector2(34, 44) * scale + (compact ? new Vector2(3, 0) * Scale : Vector2.Zero));
        if (expression == MascotExpression.Welcome && !ramActive) UpdateWelcomeIdle(hovered, clicked, compact, petHovered);
        var rebooting = expression == MascotExpression.Welcome && welcomeAction?.Action == IdleAction.Reboot;
        var rebootTime = rebooting ? ImGui.GetTime() - welcomeAction!.Value.Started : 0;
        var hiding = expression == MascotExpression.Welcome && welcomeAction?.Action == IdleAction.BotHub;
        var botHubTime = hiding ? (float)((ImGui.GetTime() - welcomeAction!.Value.Started) * WelcomeReelSpeed) : -1;
        var sink = rebooting ? RebootSink(rebootTime) : hiding ? BotHubSink(botHubTime) : 0;
        var shake = rebooting && rebootTime < RebootSinkAt
            ? MathF.Sin((float)rebootTime * 83) * 1.5f * Math.Clamp((float)rebootTime * 8, 0, 1) : 0;
        var hover = MathF.Sin(time * 2.1f) * 2.3f;
        if (expression == MascotExpression.Recording && manualLipEdit is { Recording: true } or { BotPreview: true })
            hover += MathF.Sin(time * 6.5f) * 1.5f;
        var introRising = expression == MascotExpression.Introduction && IntroductionElapsed < .8;
        if (introRising)
        {
            var rise = (float)Math.Clamp(IntroductionElapsed / .8, 0, 1);
            hover += 110 * (1 - rise) * (1 - rise);
        }
        var analysisPhase = time % 3.6f / 3.6f;
        if (expression == MascotExpression.Analysing)
            hover += MathF.Sin(Math.Clamp((analysisPhase - .62f) / .22f, 0, 1) * MathF.PI) * 3;
        var shadowHover = hover;
        if (rebooting || hiding) hover = sink + hover * Math.Clamp(1 - sink / 25, 0, 1);
        var accent = expression == MascotExpression.NeedsReview ? Amber : MascotScreenColour;
        var screenLight = ImGui.GetColorU32(accent);

        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        Vector2 Bot(float x, float y) => At(x + shake, y + hover);
        uint HeadTint(float r, float g, float b, float a = 1) => ImGui.GetColorU32(BotEquipmentPalette.CasingTint(ThemeColor(r, g, b, a), appearance.HeadColour));
        uint BodyTint(float r, float g, float b) => ImGui.GetColorU32(BotEquipmentPalette.CasingTint(ThemeColor(r, g, b), appearance.BodyColour));
        void RobotRect(float x1, float y1, float x2, float y2, uint color, float radius) =>
            draw.AddRectFilled(Bot(x1, y1), Bot(x2, y2), color, radius * scale);
        void Diamond(Vector2 center, float radius, uint color)
        {
            var x = new Vector2(radius * scale, 0);
            var y = new Vector2(0, radius * scale);
            draw.AddQuadFilled(center - y, center + x, center + y, center - x, color);
        }
        void Ellipse(Vector2 center, float radiusX, float radiusY, uint color, float tilt = 0)
        {
            const int segments = 32;
            var axisX = new Vector2(MathF.Cos(tilt), MathF.Sin(tilt)) * radiusX * scale;
            var axisY = new Vector2(-MathF.Sin(tilt), MathF.Cos(tilt)) * radiusY * scale;
            for (var i = 0; i < segments; i++)
            {
                var angle = i * MathF.Tau / segments;
                draw.PathLineTo(center + MathF.Cos(angle) * axisX + MathF.Sin(angle) * axisY);
            }
            draw.PathFillConvex(color);
        }

        if (!compact)
        {
            // Fixed workbench and a shadow under the hovering chassis.
            for (var layer = 16; layer >= 1; layer--)
                Ellipse(At(0, 79), 34 + layer * 6, 22 + layer * 4, Tint(.24f, .53f, .45f, .019f));
            if (studio) DrawStudioPlatform(origin, scale);
            else if (drawingChristmasHome && expression == MascotExpression.Welcome)
                ChristmasHomepageArt.DrawPlatform(origin, scale, Accent);
            else DrawMascotPlatform(origin, scale);
            Ellipse(At(0, 129), 31 + shadowHover, 3.5f, Tint(.48f, .74f, .67f, .24f * Math.Clamp(1 - sink / 70, 0, 1)));
            Diamond(At(-79, 60), 2.5f, Tint(.55f, .92f, .81f, .65f));
            Diamond(At(80, 47), 2, Tint(.55f, .92f, .81f, .65f));
        }

        if (expression is MascotExpression.Converting or MascotExpression.Restoring && !compact)
            DrawConversionMachine(origin, scale, time, expression == MascotExpression.Restoring);
        // On the homepage the platform masks the sinking bot. The dock already clips the
        // whole bot to its box, so hiding actions sink through its bottom edge.
        var platformClip = (rebooting || hiding || introRising) && !compact;
        if (platformClip)
            draw.PushClipRect(ImGui.GetWindowPos(), new Vector2(ImGui.GetWindowPos().X + ImGui.GetWindowSize().X, At(0, 132).Y), true);
        try
        {
        var musicTime = expression == MascotExpression.Welcome && welcomeAction is { Action: IdleAction.MusicDance } music
            ? (float)((ImGui.GetTime() - music.Started) * WelcomeReelSpeed) : -1;
        var petTime = expression == MascotExpression.Welcome && welcomeAction is { Action: IdleAction.Pet } pet
            ? (float)((ImGui.GetTime() - pet.Started) * WelcomeReelSpeed) : -1;
        var sleepyTime = expression == MascotExpression.Welcome && welcomeAction is { Action: IdleAction.Sleepy } sleepy
            ? (float)((ImGui.GetTime() - sleepy.Started) * WelcomeReelSpeed) : -1;
        var ramPleaseTime = expression == MascotExpression.Welcome && !compact && welcomeAction is { Action: IdleAction.RamPlease } asking
            ? (float)((ImGui.GetTime() - asking.Started) * WelcomeReelSpeed) : -1;
        var popAction = welcomeAction?.Action ?? IdleAction.Sleepy;
        var popTime = expression == MascotExpression.Welcome && IsPopCultureAction(popAction)
            ? (float)((ImGui.GetTime() - welcomeAction!.Value.Started) * WelcomeReelSpeed) : -1;
        if (popTime >= 0 && popAction is IdleAction.SortingHat or IdleAction.DefyingGravity)
            appearance = appearance with { Hat = BotHat.None };
        var playfulAction = welcomeAction?.Action ?? IdleAction.Sleepy;
        var playfulTime = expression == MascotExpression.Welcome && IsPlayfulAction(playfulAction)
            ? (float)((ImGui.GetTime() - welcomeAction!.Value.Started) * WelcomeReelSpeed) : -1;
        if (musicTime >= 0) DrawMusicLights(origin, scale, musicTime, compact);
        if (popTime >= 0 && popAction == IdleAction.DefyingGravity && !compact)
            DrawDefyingGravityGlow(origin, scale, hover, popTime);
        var robotVertexStart = draw.VtxBuffer.Size;
        // Rounded ear pads and a flask etched into the chassis, as in the mockup.
        if (!appearance.HideSideFins)
        {
            for (var side = -1; side <= 1; side += 2)
            {
                var finVertexStart = draw.VtxBuffer.Size;
                var tilt = -.48f * side;
                Ellipse(Bot(side * 47, 59), 13, 9.5f, HeadTint(.31f, .46f, .43f), tilt);
                Ellipse(Bot(side * 47, 58), 11, 7.5f, HeadTint(.36f, .56f, .51f), tilt);
                draw.AddLine(Bot(side * 54, 55), Bot(side * 46, 59), HeadTint(.58f, .81f, .74f, .9f), 1.6f * scale);
                if (musicTime >= 0)
                    DrawMusicFinMotion(draw, finVertexStart, Bot(side * 40, 61), musicTime, side);
                else if (ramActive)
                    DrawRamFinMotion(draw, finVertexStart, Bot(side * 40, 61), side);
                else if (ramPleaseTime >= 0)
                    DrawRamPleaseFinMotion(draw, finVertexStart, Bot(side * 40, 61), ramPleaseTime, side);
                else if (popTime >= 0)
                    DrawPopCultureFinMotion(draw, finVertexStart, Bot(side * 40, 61), popAction, popTime, side);
                else if (petTime >= 0)
                    DrawPetFinMotion(draw, finVertexStart, Bot(side * 40, 61), petTime, side);
                else if (sleepyTime >= 0)
                    DrawSleepyFinMotion(draw, finVertexStart, Bot(side * 40, 61), sleepyTime, side);
                else if (playfulTime >= 0)
                    DrawPlayfulFinMotion(draw, finVertexStart, Bot(side * 40, 61), playfulAction, playfulTime, side);
            }
        }
        if (appearance.Accessory == BotAccessory.TinyWings)
            DrawBotWings(origin + new Vector2(shake, hover) * scale, scale, appearance.AccessoryColour);
        if (appearance.Accessory == BotAccessory.MoogleWings)
            DrawBotMoogleWings(origin + new Vector2(shake, hover) * scale, scale, appearance.AccessoryColour);
        if (appearance.Accessory == BotAccessory.Capelet)
            DrawBotCapeletBack(origin + new Vector2(shake, hover) * scale, scale, appearance.AccessoryColour);
        if (appearance.Accessory == BotAccessory.Lifebuoy)
            DrawBotLifebuoy(origin + new Vector2(shake, hover) * scale, scale, appearance.AccessoryColour, false);
        RobotRect(-8, 96, 8, 106, BodyTint(.43f, .61f, .56f), 3);
        RobotRect(-29, 101, 29, 124, BodyTint(.36f, .53f, .49f), 11);
        RobotRect(-27, 102, 27, 122, BodyTint(.23f, .38f, .34f), 10);
        RobotRect(-26, 102, 26, 119, BodyTint(.33f, .52f, .47f), 9);
        RobotRect(-24, 102, 24, 117, BodyTint(.39f, .58f, .52f), 8);
        var badge = Tint(.74f, .95f, .87f);
        draw.PathLineTo(Bot(-2, 105));
        draw.PathLineTo(Bot(-2, 110));
        draw.PathLineTo(Bot(-5, 116));
        draw.PathLineTo(Bot(-4, 117));
        draw.PathLineTo(Bot(4, 117));
        draw.PathLineTo(Bot(5, 116));
        draw.PathLineTo(Bot(2, 110));
        draw.PathLineTo(Bot(2, 105));
        draw.PathStroke(badge, ImDrawFlags.None, scale);
        draw.AddLine(Bot(-2.8f, 105), Bot(2.8f, 105), badge, scale);
        draw.AddLine(Bot(-3, 114), Bot(3, 114), badge, scale);

        if (appearance.Hat is BotHat.None or BotHat.Halo or BotHat.LittleHorns or BotHat.FrogHat or BotHat.CrabHat or BotHat.HeadRibbon)
        {
        RobotRect(-2, 25, 2, 39, HeadTint(.44f, .65f, .59f), 2);
        var glow = expression is MascotExpression.Converting or MascotExpression.Restoring ? .10f + .03f * MathF.Sin(time * 6) : .037f;
        for (var layer = 4; layer >= 1; layer--)
            draw.AddCircleFilled(Bot(0, 24), (5 + layer * 2) * scale, ImGui.GetColorU32(accent with { W = glow }));
        Diamond(Bot(0, 24), 5.8f, screenLight);
        }
        if (appearance.Accessory == BotAccessory.Headphones)
        {
            draw.AddBezierCubic(Bot(-52, 57), Bot(-58, -1), Bot(58, -1), Bot(52, 57),
                ImGui.GetColorU32(BotEquipmentPalette.Tint(new Vector4(.37f, .55f, .78f, 1), appearance.AccessoryColour)), 7 * scale);
            draw.AddBezierCubic(Bot(-52, 55), Bot(-58, -3), Bot(58, -3), Bot(52, 55),
                ImGui.GetColorU32(BotEquipmentPalette.Tint(new Vector4(.65f, .79f, .97f, 1), appearance.AccessoryColour)), 2 * scale);
        }
        if (appearance.Hat == BotHat.CatEars)
            DrawBotCatEars(origin + new Vector2(shake, hover) * scale, scale, appearance.HatColour);
        if (appearance.Hat == BotHat.PuppyEars)
            DrawBotPuppyEars(origin + new Vector2(shake, hover) * scale, scale, appearance.HatColour, false);
        if (appearance.Hat == BotHat.LittleHorns)
            DrawBotLittleHorns(origin + new Vector2(shake, hover) * scale, scale, appearance.HatColour);
        DrawBotSummerHatBack(origin + new Vector2(shake, hover) * scale, scale, appearance);
        DrawBotEorzeaHatBack(origin + new Vector2(shake, hover) * scale, scale, appearance);
        RobotRect(-46, 34, 46, 100, HeadTint(.36f, .53f, .48f), 26);
        RobotRect(-44, 35, 44, 98, HeadTint(.46f, .65f, .59f), 24);
        RobotRect(-43, 36, 42, 96, HeadTint(.59f, .75f, .69f), 23);
        RobotRect(-42, 37, 41, 90, HeadTint(.72f, .86f, .81f), 22);
        RobotRect(-39, 41, 39, 93, HeadTint(.31f, .50f, .45f), 21);
        RobotRect(-37, 42, 37, 91, Tint(.10f, .20f, .19f), 19);
        RobotRect(-36, 45, 36, 90, rebooting && rebootTime < RebootRiseAt ? Tint(.035f, .20f, .69f) : Tint(.045f, .11f, .11f), 18);

        void Eye(float x, float y, float height) => RobotRect(x - 5.5f, y, x + 5.5f, y + height, screenLight, 4);
        void Smile(float y) => draw.AddBezierCubic(Bot(-5, y), Bot(-2, y + 4), Bot(2, y + 4), Bot(5, y),
            screenLight, 1.8f * scale);

        Action? speechOverlay = null;
        switch (expression)
        {
            case MascotExpression.Recording:
                if (manualLipMouth > .03f)
                {
                    draw.AddBezierCubic(Bot(-20, 66), Bot(-18, 59), Bot(-11, 59), Bot(-9, 66), screenLight, 2.5f * scale);
                    draw.AddBezierCubic(Bot(9, 66), Bot(11, 59), Bot(18, 59), Bot(20, 66), screenLight, 2.5f * scale);
                }
                else
                {
                    draw.AddCircleFilled(Bot(-14.5f, 64), 5.5f * scale, screenLight);
                    draw.AddCircleFilled(Bot(14.5f, 64), 5.5f * scale, screenLight);
                }
                if (manualLipMouth > .03f) Ellipse(Bot(0, 77), 5, 1.5f + 6 * manualLipMouth, screenLight);
                else Smile(76);
                break;
            case MascotExpression.Introduction:
            case MascotExpression.IntroductionChoice:
                speechOverlay = DrawIntroductionFace(Bot(0, 0), scale, expression == MascotExpression.IntroductionChoice);
                break;
            case MascotExpression.Customisation:
                draw.AddCircleFilled(Bot(-14.5f, 64), 5.5f * scale, screenLight);
                draw.AddCircleFilled(Bot(14.5f, 64), 5.5f * scale, screenLight);
                Smile(76);
                break;
            case MascotExpression.Welcome:
                if (ramActive)
                {
                    DrawRamTreatFace(Bot(0, 0), scale);
                    break;
                }
                UpdateIdleMouseGaze(Bot(0, 0), scale, compact);
                var faceBlend = WelcomeFaceBlend();
                if (faceBlend < 1) DrawIdleMouseFace(Bot(0, 0), scale, 1 - faceBlend);
                if (welcomeAction is not null)
                    DrawWelcomeIdle(Bot(0, 0), scale, hovered, clicked, compact, out speechOverlay, faceBlend);
                break;
            case MascotExpression.Analysing:
                var gaze = 10 + MathF.Sin(analysisPhase * MathF.Tau) * 1.5f;
                var nodding = analysisPhase is > .69f and < .77f;
                Ellipse(Bot(-14.5f + gaze, 62), 4.5f, nodding ? 1 : 6, screenLight);
                Ellipse(Bot(14.5f + gaze, 61), 5, nodding ? 1 : 7, screenLight);
                draw.AddBezierCubic(Bot(2, 76), Bot(5, 80), Bot(10, 80), Bot(13, 75), screenLight, 1.8f * scale);
                break;
            case MascotExpression.ScanningFolder:
                Eye(-8, 68, 6);
                Eye(20, 68, 6);
                RobotRect(3, 81, 9, 83, screenLight, 1);
                break;
            case MascotExpression.Converting:
            case MascotExpression.Restoring:
                var conversionTravel = Math.Clamp((time % 5.2f / 5.2f - .05f) / .9f, 0, 1);
                conversionTravel = conversionTravel * conversionTravel * (3 - 2 * conversionTravel);
                if (expression == MascotExpression.Restoring) conversionTravel = 1 - conversionTravel;
                var conversionGaze = -9 + conversionTravel * 18;
                var conversionBlink = time % 4.1f > 3.95f;
                var conversionEyeY = 64 - MathF.Sin(conversionTravel * MathF.PI) * 8;
                Ellipse(Bot(-14.5f + conversionGaze, conversionEyeY), 4.5f, conversionBlink ? 1 : 6, screenLight);
                Ellipse(Bot(14.5f + conversionGaze, conversionEyeY), 5, conversionBlink ? 1 : 6.5f, screenLight);
                draw.AddBezierCubic(Bot(0, 77), Bot(4, 81), Bot(8, 81), Bot(12, 76), screenLight, 1.8f * scale);
                break;
            case MascotExpression.ReadyToTest:
            case MascotExpression.FolderScanned:
                draw.AddBezierCubic(Bot(-21, 67), Bot(-19, 57), Bot(-11, 57), Bot(-9, 67), screenLight, 2.4f * scale);
                draw.AddBezierCubic(Bot(9, 67), Bot(11, 57), Bot(19, 57), Bot(21, 67), screenLight, 2.4f * scale);
                if (expression == MascotExpression.FolderScanned) Smile(76);
                else RobotRect(-7, 74, 7, 82, screenLight, 4);
                break;
            case MascotExpression.NeedsReview:
                Eye(-15, 59, 11);
                Eye(15, 65, 4);
                draw.AddBezierCubic(Bot(-5, 79), Bot(-2, 77), Bot(2, 76), Bot(5, 77), screenLight, 1.8f * scale);
                break;
        }
        DrawBotEquipment(origin + new Vector2(shake, hover) * scale, scale, appearance);
        if (popTime >= 0)
        {
            DrawPopCultureOnBot(popAction, Bot(0, 0), scale, popTime, compact);
            DrawPopCultureMotion(draw, robotVertexStart, origin, scale, hover, popAction, popTime);
        }
        if (ramActive)
        {
            DrawRamNibble(Bot(0, 0), scale);
            DrawRamTreatMotion(draw, robotVertexStart, origin, scale, hover);
        }
        if (petTime >= 0) DrawPetMotion(draw, robotVertexStart, origin, scale, hover, petTime);
        if (musicTime >= 0) DrawMusicDanceMotion(draw, robotVertexStart, origin, scale, hover, musicTime);
        if (playfulTime >= 0)
            DrawPlayfulMotion(draw, robotVertexStart, origin, scale, hover, playfulAction, playfulTime, compact);
        if (expression == MascotExpression.Welcome && !compact && welcomeAction is { Action: IdleAction.GlassNudge } glassNudge)
            DrawGlassNudgeMotion(draw, robotVertexStart, origin, scale, hover,
                (float)((ImGui.GetTime() - glassNudge.Started) * WelcomeReelSpeed));
        if (expression == MascotExpression.Welcome && welcomeAction is { Action: IdleAction.Zoomies } zoomies)
            DrawZoomiesMotion(draw, robotVertexStart, origin, scale, hover,
                (float)((ImGui.GetTime() - zoomies.Started) * WelcomeReelSpeed));
        if (expression == MascotExpression.Analysing)
        {
            // Tilt the bot and its equipment together; the workbench and cards stay level.
            var pivot = Bot(0, 112);
            var angle = -.13f + MathF.Sin(analysisPhase * MathF.Tau) * .015f;
            var cosine = MathF.Cos(angle);
            var sine = MathF.Sin(angle);
            for (var index = robotVertexStart; index < draw.VtxBuffer.Size; index++)
            {
                var vertex = draw.VtxBuffer[index];
                var offset = vertex.Pos - pivot;
                vertex.Pos = pivot + new Vector2(offset.X * cosine - offset.Y * sine, offset.X * sine + offset.Y * cosine);
                draw.VtxBuffer[index] = vertex;
            }
        }
        if (expression == MascotExpression.Analysing && !compact)
            DrawAnalysisCards(origin, scale, time, analysisPhase);
        speechOverlay?.Invoke();
        if (petTime >= 0 || petHovered)
        {
            if (petHovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            DrawPetHand(origin, scale, hover, petTime);
        }
        }
        finally { if (platformClip) draw.PopClipRect(); }
        if (ramHome) DrawRamTreatBox(origin, scale);
        }
        finally { renderingBotScreenColour = previousScreenColour; }
    }

    // Rendering-local colour: every preview and dock render restores the previous
    // value so a draft cannot tint the UI or another bot's screen.
    private Vector4? renderingBotScreenColour;
    private Vector4 MascotScreenColour => renderingBotScreenColour ?? Accent;
}
