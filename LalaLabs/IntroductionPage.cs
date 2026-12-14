using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private IntroductionSetup? introductionSetup;
    private Task<PlaybackSettings>? introductionWrite;
    private int introductionStep;
    private bool introductionCompletingSetup;
    private bool introductionReplay;
    private int introductionScene;
    private double introductionStarted;
    private double introductionFeatureAt;
    private double IntroductionElapsed => Math.Max(0, ImGui.GetTime() - introductionStarted);
    private float IntroductionFeatureTime => (float)Math.Max(0, ImGui.GetTime() - introductionFeatureAt);

    private void StartIntroduction(bool replay = true)
    {
        EndTest();
        settingsOpen = helpOpen = botEditorOpen = changelogOpen = diagnosticsOpen = false;
        notice = "";
        introductionSetup = new(playbackSettings);
        introductionReplay = replay;
        introductionStep = introductionScene = 0;
        if (!replay && !IntroductionSetup.NeedsStudioWelcome(playbackSettings)) introductionStep = 1;
        introductionStarted = -1;
        introductionFeatureAt = 0;
        initialWindowSizeApplied = false;
        screen = Screen.Introduction;
        docked = false;
        visible = true;
    }

    private void ConfirmIntroduction()
    {
        if (introductionWrite is not null || introductionSetup is not { CanComplete: true } setup) return;
        var updated = setup.Confirm(playbackSettings);
        SaveIntroduction(updated, completingSetup: true);
    }

    private void SaveIntroduction(PlaybackSettings updated, bool completingSetup)
    {
        if (introductionWrite is not null || settingsWrite is not null) return;
        introductionCompletingSetup = completingSetup;
        introductionWrite = RunDisk(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(playbackSettingsPath)!);
            Storage.AtomicText(playbackSettingsPath, JsonSerializer.Serialize(updated));
            return updated;
        }, writes: true);
    }

    private void FinishIntroduction()
    {
        if (introductionWrite is not { IsCompleted: true } write) return;
        introductionWrite = null;
        try
        {
            // Completion becomes active only after the preferences were saved successfully.
            playbackSettings = write.GetAwaiter().GetResult();
            initialWindowSizeApplied = false;
            if (introductionCompletingSetup)
            {
                introductionSetup = null;
                StartQuickGuide();
            }
            else if (introductionReplay || !playbackSettings.IntroductionCompleted)
            {
                introductionStep = 1;
                introductionStarted = ImGui.GetTime();
            }
            else
            {
                introductionSetup = null;
                screen = Screen.Welcome;
            }
        }
        catch (Exception ex)
        {
            Notify("Your choices could not be saved. Please try again.", FontAwesomeIcon.ExclamationTriangle);
            log.Warning(ex, "LalaLabs could not finish the introduction");
        }
    }

    private void DrawIntroduction()
    {
        if (introductionStarted < 0)
        {
            introductionStarted = ImGui.GetTime();
            introductionFeatureAt = introductionStarted;
        }
        introductionSetup ??= new(playbackSettings);
        if (introductionStep == 0) { DrawStudioWelcome(); return; }
        var scale = Scale;
        ImGui.SetScrollY(0);
        var origin = ImGui.GetCursorScreenPos();
        var room = ImGui.GetContentRegionAvail();
        var layout = IntroductionLayout.Fit(room.X / scale, room.Y / scale);
        DrawIntroductionChoices(origin, layout);
        var buttonWidth = Math.Min(Math.Max(1, room.X - 36 * scale), 420 * scale);
        ImGui.SetCursorScreenPos(origin + new Vector2((room.X - buttonWidth) / 2, layout.ButtonTop * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleColor(ImGuiCol.Border, ThemeColor(.71f, .96f, .87f));
        ImGui.BeginDisabled(introductionWrite is not null || settingsWrite is not null || !introductionSetup.CanComplete);
        bool next;
        try
        {
            next = Primary(introductionWrite is not null ? "Saving…" : "Let’s go",
                new Vector2(buttonWidth, 44 * scale), out var labelWidth, semibold: true);
            var buttonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            DrawGlyph(FontAwesomeIcon.ArrowRight, buttonCenter + new Vector2(labelWidth / 2 + 17 * scale, 0), Ink);
        }
        finally { ImGui.EndDisabled(); ImGui.PopStyleColor(); ImGui.PopStyleVar(2); }
        if (next)
        {
            Run(ConfirmIntroduction);
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(0, room.Y - 8 * scale));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawIntroductionChoices(Vector2 origin, IntroductionLayout layout)
    {
        var scale = Scale;
        ImGui.BeginDisabled(introductionWrite is not null);
        var backPosition = origin + new Vector2(0, layout.HeroTop + 4) * scale;
        ImGui.SetCursorScreenPos(backPosition);
        if (ImGui.InvisibleButton("##introduction-back", new Vector2(24 * scale)))
        {
            introductionStep = 0;
            initialWindowSizeApplied = false;
            introductionStarted = ImGui.GetTime();
            introductionFeatureAt = introductionStarted;
        }
        var backHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.ChevronLeft, backPosition + new Vector2(12 * scale), backHovered ? Accent : Muted);
        if (backHovered) ShowTooltip("Back");
        DrawIntroductionChoiceHero(origin + new Vector2(0, layout.HeroTop * scale), new Vector2(layout.Width, layout.HeroHeight) * scale);
        ImGui.SetCursorScreenPos(origin + new Vector2(0, layout.HeadingTop * scale));
        using (fonts?.Wordmark.Push()) Center("LalaLabs", ThemeColor(.95f, .99f, .98f));
        ImGui.SetCursorScreenPos(origin + new Vector2(0, layout.SubtitleTop * scale));
        using (fonts?.Subtitle.Push()) Center("Who are we converting for?", Accent);
        ImGui.SetCursorScreenPos(origin + new Vector2(0, (layout.FeaturesTop - 2) * scale));
        using (fonts?.Small.Push()) Center(introductionSetup!.CanComplete ? "Choose either or both." : "Choose at least one.",
            introductionSetup.CanComplete ? Muted : Amber);
        var start = origin + new Vector2(0, layout.GenderCardsTop * scale);
        var card = new Vector2((layout.Width - 10) / 2, layout.GenderCardsHeight) * scale;
        for (var index = 0; index < 2; index++)
        {
            var position = start + new Vector2(index * (card.X + 10 * scale), 0);
            var chosen = index == 0 ? introductionSetup.Male : introductionSetup.Female;
            ImGui.SetCursorScreenPos(position);
            if (ImGui.InvisibleButton(index == 0 ? "##intro-male" : "##intro-female", card))
            {
                if (index == 0) introductionSetup.Male = !chosen;
                else introductionSetup.Female = !chosen;
                chosen = !chosen;
            }
            var draw = ImGui.GetWindowDrawList();
            DrawIntroductionSelection(position, card, chosen);
            if (chosen) DrawGlyph(FontAwesomeIcon.CheckCircle, position + new Vector2(card.X - 14 * scale, 14 * scale), Accent);
            IntroductionGlyph(index == 0 ? FontAwesomeIcon.Mars : FontAwesomeIcon.Venus,
                position + new Vector2(card.X / 2, 26 * scale), chosen ? Accent : Muted, 2);
            using (fonts?.Subtitle.Push())
            {
                var label = index == 0 ? "Male Lalafell" : "Female Lalafell";
                draw.AddText(position + new Vector2((card.X - ImGui.CalcTextSize(label).X) / 2, card.Y - 22 * scale), ImGui.GetColorU32(chosen ? Accent : Muted), label);
            }
        }
        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(origin + new Vector2(0, layout.ChoiceNoteTop * scale));
        using (fonts?.Small.Push()) Center("Can be changed later in settings", Muted);
    }

    private void DrawIntroductionChoiceHero(Vector2 start, Vector2 size)
    {
        var scale = Math.Min(Scale, Math.Min(size.X / 300, size.Y / 154));
        var origin = start + new Vector2(size.X / 2, (size.Y - 154 * scale) / 2 + 8 * scale);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(start, start + size, true);
        try
        {
            DrawMascotArt(MascotExpression.IntroductionChoice,
                origin, scale, false, false, appearance: new());
        }
        finally { draw.PopClipRect(); }
    }

    private void IntroductionGlyph(FontAwesomeIcon icon, Vector2 center, Vector4 colour, float ratio)
    {
        var displaySize = 14 * ratio * Scale;
        var sizedFont = fonts?.IntroductionIconAt((int)MathF.Ceiling(14 * ratio));
        using var font = (sizedFont is { Available: true } ? sizedFont : pi.UiBuilder.IconFontHandle).Push();
        var text = icon.ToIconString();
        var measured = ImGui.CalcTextSize(text) * (displaySize / ImGui.GetFontSize());
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), displaySize,
            SnapToPixel(center - measured / 2), ImGui.GetColorU32(colour), text);
    }

    private static string[] IntroductionLines(string text, float width, float ratio)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && ImGui.CalcTextSize(next).X * ratio > width)
                { lines.Add(line); line = word; }
                else line = next;
            }
            lines.Add(line);
        }
        return lines.ToArray();
    }

    private static void IntroductionText(string text, Vector2 position, float width, Vector4 colour, float ratio = 1)
    {
        foreach (var line in IntroductionLines(text, width, ratio))
        {
            ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize() * ratio, SnapToPixel(position), ImGui.GetColorU32(colour), line);
            position.Y += ImGui.GetFontSize() * ratio;
        }
    }

    private Action? DrawIntroductionFace(Vector2 origin, float scale, bool choosing)
    {
        var draw = ImGui.GetWindowDrawList();
        var gaze = choosing ? introductionSetup is { Male: true, Female: false } ? -5 : introductionSetup is { Male: false, Female: true } ? 5 : 0
            : 0;
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        var eyeY = choosing ? 68 : 64;
        var blink = ImGui.GetTime() % 4.3 > 4.13;
        foreach (var side in new[] { -1, 1 })
        {
            var eye = At(side * 14.5f + gaze, eyeY);
            if (blink) draw.AddLine(eye - new Vector2(5 * scale, 0), eye + new Vector2(5 * scale, 0), ImGui.GetColorU32(Accent), 2 * scale);
            else draw.AddCircleFilled(eye, 5.5f * scale, ImGui.GetColorU32(Accent));
        }
        draw.AddBezierCubic(At(-5 + gaze / 3, 77), At(-2 + gaze / 3, 81), At(2 + gaze / 3, 81), At(5 + gaze / 3, 77), ImGui.GetColorU32(Accent), 1.8f * scale);
        return null;
    }

}
