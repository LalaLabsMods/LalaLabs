using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly QuickGuidePlayback quickGuide = new();

    private void StartQuickGuide()
    {
        EndTest();
        settingsOpen = helpOpen = botEditorOpen = diagnosticsOpen = false;
        notice = "";
        quickGuide.Replay();
        screen = Screen.QuickGuide;
        docked = false;
        visible = true;
    }

    private void DrawQuickGuide()
    {
        if (!PromptOpen) quickGuide.Advance(ImGui.GetIO().DeltaTime);
        var room = ImGui.GetContentRegionAvail();
        // Fit the complete one-page guide at the minimum supported window size.
        var s = Math.Min(Scale, Math.Min(room.X / 320, room.Y / 410));
        var origin = ImGui.GetCursorScreenPos() + new Vector2((room.X - 320 * s) / 2, Math.Max(0, (room.Y - 410 * s) / 2));
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * s;
        uint Colour(Vector4 colour) => ImGui.GetColorU32(colour);
        void Text(string text, float x, float y, float size, Vector4 colour, bool centered = false)
        {
            var width = ImGui.CalcTextSize(text).X * size * s / ImGui.GetFontSize();
            draw.AddText(ImGui.GetFont(), size * s, SnapToPixel(At(x, y) - new Vector2(centered ? width / 2 : 0, 0)), Colour(colour), text);
        }
        void Box(float x, float y, float w, float h, Vector4 fill, Vector4 border, float radius = 7)
        {
            draw.AddRectFilled(At(x, y), At(x + w, y + h), Colour(fill), radius * s);
            draw.AddRect(At(x, y), At(x + w, y + h), Colour(border), radius * s);
        }
        void Icon(FontAwesomeIcon icon, float x, float y, Vector4 colour, float size = 14)
            => IntroductionGlyph(icon, At(x, y), colour, s / Scale * size / 14);
        void IconLabel(string text, FontAwesomeIcon icon, float centerX, float centerY, float size, Vector4 colour, bool trailing = false)
        {
            const float gap = 6;
            var textWidth = ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();
            // Measure the label as one group so the gap stays consistent at every scale.
            var left = centerX - (textWidth + gap + size) / 2;
            Text(text, trailing ? left : left + size + gap, centerY - size / 2, size, colour);
            Icon(icon, trailing ? left + textWidth + gap + size / 2 : left + size / 2, centerY, colour, size);
        }
        bool Hit(string id, float x, float y, float w, float h)
        {
            ImGui.SetCursorScreenPos(At(x, y));
            var clicked = ImGui.InvisibleButton(id, new Vector2(w, h) * s);
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            return clicked;
        }
        QuickGuideAction? nextAction = null;
        void Target(QuickGuideAction action, float x, float y, float w, float h)
        {
            if (quickGuide.ExpectedAction != action) return;
            if (Hit("##guide-demo-" + action, x, y, w, h)) nextAction = action;
            var pulse = .5f + .5f * MathF.Sin((float)quickGuide.Elapsed * 3);
            draw.AddRectFilled(At(x, y), At(x + w, y + h), Colour(Accent with { W = .08f + pulse * .1f }), 7 * s);
            draw.AddRect(At(x - 2, y - 2), At(x + w + 2, y + h + 2),
                Colour(Accent with { W = .45f + pulse * .45f }), 8 * s, ImDrawFlags.None, 2 * s);
        }
        var panel = ThemeColor(.075f, .122f, .145f);
        var edge = ThemeColor(.30f, .47f, .48f);
        var normal = ThemeColor(.10f, .17f, .19f);
        var green = new Vector4(.51f, .91f, .70f, 1);
        var white = ThemeColor(.92f, .98f, .97f);
        using (fonts?.Heading.Push()) Text("First Time Guide", 160, 8, 22, white, true);
        Text("How to convert animations to lala!", 160, 41, 13, Accent, true);
        Box(3, 68, 314, 254, panel, edge, 11);
        Box(265, 78, 41, 20, panel, edge);
        Text("Demo", 285.5f, 81, 12, Accent, true);

        var step = quickGuide.Step;
        var time = (float)quickGuide.Elapsed;
        var choosing = step == QuickGuideStep.Choose;
        var loading = step is QuickGuideStep.Preparing or QuickGuideStep.Retrying;
        var good = step is QuickGuideStep.Correct or QuickGuideStep.Worked;
        var wrong = step is QuickGuideStep.TooTall or QuickGuideStep.Failed or QuickGuideStep.Retrying;
        var failedSelected = quickGuide.ShowingFailureFeedback;
        using (fonts?.Heading.Push()) Text(choosing ? "Choose a mod" : "Example Dance", 17, 80, 16, white);
        // Reuse the real mascot renderer, with no homepage interactions or random actions.
        var botOrigin = At(251, 135 + (good ? MathF.Sin(time * 8) * 2 : 0));
        draw.PushClipRect(At(5, 100), At(315, 250), true);
        try
        {
            DrawMascotArt(good ? MascotExpression.FolderScanned : wrong ? MascotExpression.NeedsReview : MascotExpression.Customisation,
                botOrigin, .57f * s, false, false, appearance: new());
        }
        finally { draw.PopClipRect(); }
        if (choosing)
        {
            Box(19, 112, 194, 27, normal, edge);
            IntroductionGlyph(FontAwesomeIcon.Search, At(31, 125), Muted, s / Scale * .75f);
            Text("dance", 46, 117, 14, Muted);
            var names = new[] { "Cool Emotes", "Example Dance", "Fun Effects" };
            for (var i = 0; i < names.Length; i++)
            {
                var y = 149 + i * 36;
                Box(19, y, 194, 29, normal, edge);
                if (i == 1) Target(QuickGuideAction.ChooseMod, 19, y, 194, 29);
                IntroductionGlyph(FontAwesomeIcon.Folder, At(33, y + 14), Accent, s / Scale * .8f);
                Text(names[i], 48, y + 7, 13, white);
                IntroductionGlyph(FontAwesomeIcon.ChevronRight, At(200, y + 14), Accent, s / Scale * .7f);
            }
        }
        else if (loading)
        {
            Text(step == QuickGuideStep.Preparing ? "Preparing animation…" : "Trying the next fix…", 160, 116, 14, white, true);
            var progress = Math.Clamp((float)quickGuide.StepElapsed / 2, 0, 1);
            Box(23, 148, 170, 12, normal, edge, 6);
            draw.AddRectFilled(At(24, 149), At(24 + 168 * progress, 159), Colour(Accent), 5 * s);
            Text("Original files are backed up.", 23, 176, 12, Muted);
        }
        else
        {
            var playing = step is QuickGuideStep.TooTall or QuickGuideStep.Failed or QuickGuideStep.Correct or QuickGuideStep.Worked;
            var bob = playing ? MathF.Sin(time * 5) * 2 : 0;
            var height = wrong ? 94 : 59;
            var head = At(83, 208 - height + bob);
            var neck = head + new Vector2(0, 12) * s;
            var hips = At(83 + (playing ? MathF.Sin(time * 3) * 3 : 0), 192 - height * .23f + bob);
            var dance = playing ? MathF.Sin(time * 5) : 0;
            var line = Colour(Accent);
            draw.AddCircle(head, (wrong ? 9 : 13) * s, line, 24, 2.5f * s);
            draw.AddLine(neck, hips, line, 3 * s);
            draw.AddLine(neck + new Vector2(0, 7) * s, At(56, 173 - height * .35f + dance * 5), line, 3 * s);
            draw.AddLine(neck + new Vector2(0, 7) * s, At(111, 157 - height * .35f - dance * 5), line, 3 * s);
            draw.AddLine(hips, At(66, 218 + Math.Max(0, dance) * -5), line, 3 * s);
            draw.AddLine(hips, At(103, 218 + Math.Max(0, -dance) * -5), line, 3 * s);
            draw.AddLine(At(26, 222), At(151, 222), Colour(edge), 3 * s);
            if (wrong || good)
            {
                Box(139, 114, good ? 86 : 70, 23, normal, good ? green : Amber);
                Text(good ? "Looks right!" : "Too tall!", good ? 182 : 174, 119, 12, good ? green : Amber, true);
            }
            if (step is QuickGuideStep.TestFirst or QuickGuideStep.TestAgain)
            {
                Box(19, 244, 196, 29, Accent, Accent);
                Target(QuickGuideAction.Test, 19, 244, 196, 29);
                Text("Test", 117, 251, 14, Ink, true);
            }
            else
            {
                Text("Did it play correctly?", 117, 230, 12, Muted, true);
                var worked = step == QuickGuideStep.Worked;
                Box(19, 248, 94, 25, normal, worked ? green : edge);
                Box(120, 248, 94, 25, failedSelected ? Vector4.Lerp(normal, Amber, .3f) : normal, failedSelected ? Amber : edge);
                Target(QuickGuideAction.Worked, 19, 248, 94, 25);
                Target(QuickGuideAction.DidntWork, 120, 248, 94, 25);
                Text("Worked", worked ? 72 : 66, 253, 13, worked ? green : Accent, true);
                if (worked) Icon(FontAwesomeIcon.Check, 32, 260, green, 11);
                Text("Didn’t work", 167, 254, 12, failedSelected ? Amber : Accent, true);
                if (step == QuickGuideStep.Failed && !failedSelected)
                {
                    // The next-fix button replaces the feedback row, as in the real flow.
                    Box(19, 248, 195, 25, Accent, Accent);
                    Target(QuickGuideAction.TryAgain, 19, 248, 195, 25);
                    Text("Try again", 110, 253, 14, Ink, true);
                    Icon(FontAwesomeIcon.ArrowRight, 166, 261, Ink, 12);
                }
            }
        }

        string caption = step switch
        {
            QuickGuideStep.Choose => "First, select the mod to convert", QuickGuideStep.Preparing => "Let LalaLabs prepare it.",
            QuickGuideStep.TestFirst or QuickGuideStep.TestAgain => "Press Test to play the animation.",
            QuickGuideStep.TooTall => "Looks wrong? Choose Didn’t work.",
            QuickGuideStep.Failed when failedSelected => "Mark the test as Didn’t work.",
            QuickGuideStep.Failed => "Press Try again for the next fix.",
            QuickGuideStep.Retrying => "Preparing the next fix…",
            QuickGuideStep.Worked => "You're done! Press continue below.",
            _ => "Looks right? Press Worked.",
        };
        draw.AddLine(At(18, 289), At(302, 289), Colour(edge with { W = .6f }), s);
        Text(caption, 160, 300, 14, white, true);
        var pause = Hit("##quick-guide-pause", 284, 259, 25, 23);
        var pauseHover = ImGui.IsItemHovered();
        Box(284, 259, 25, 23, pauseHover ? normal : panel, edge);
        IntroductionGlyph(quickGuide.Paused || quickGuide.Finished ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause,
            At(296.5f, 270.5f), Accent, s / Scale * .75f);
        if (pauseHover) ShowTooltip(quickGuide.Finished ? "Replay guide" : quickGuide.Paused ? "Resume guide" : "Pause guide");
        if (pause) { if (quickGuide.Finished) quickGuide.Replay(); else quickGuide.TogglePause(); }
        if (Hit("##quick-guide-replay", 87, 332, 146, 25)) quickGuide.Replay();
        var replayColour = ImGui.IsItemHovered() ? white : Accent;
        IconLabel("Replay guide", FontAwesomeIcon.RedoAlt, 160, 344.5f, 14, replayColour);
        var continueHome = Hit("##quick-guide-continue", 12, 366, 296, 40);
        var continueHover = ImGui.IsItemHovered();
        Box(12, 366, 296, 40, continueHover ? Vector4.Lerp(Accent, Vector4.One, .15f) : Accent, Accent);
        using (fonts?.Heading.Push()) IconLabel("Continue", FontAwesomeIcon.ArrowRight, 160, 386, 16, Ink, trailing: true);
        if (continueHome) screen = Screen.Welcome;
        else if (nextAction is { } action) quickGuide.Click(action);
        ImGui.SetCursorScreenPos(origin + new Vector2(0, 410 * s));
        ImGui.Dummy(Vector2.Zero);
    }
}
