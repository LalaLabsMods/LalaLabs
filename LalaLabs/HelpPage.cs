using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool helpOpen;
    private readonly HashSet<int> expandedHelp = [];
    private static readonly (string Question, string Answer)[] HelpQuestions =
    [
        ("What does LalaLabs do?", "LalaLabs adds Lalafell support to Penumbra animation mods. You can then test the animations in-game and make adjustments where needed."),
        ("Will every animation work?", "We support the majority of animations and we're always working to expand and support more animation types. You may find you still need to adjust the animation with live pose though depending how well it converts to lalafell."),
        ("What races / skeletons can I convert animations from to Lalafell?", "We support converting from every body (even Hroth/Roe). Most skeleton specific animations are also supported and where possible we try to remove the skeleton requirements for you."),
        ("Does it change animations for other races?", "LalaLabs keeps other races’ animation files intact. Experimental summon adjustments can affect other races using the same summon."),
        ("Why does “existing Lalafell support” still need testing?", "The mod already includes a Lalafell animation, but that doesn’t guarantee it looks correct. An in-game test helps confirm it works."),
        ("Why does the animation stretch or look wrong?", "Some animations need a different source or adjustment method. Mark the test as “Didn’t work”, then use “Try again” if it’s available. Also check whether the mod requires a particular skeleton."),
        ("The test didn’t play an emote. What should I check?", "Make sure the emote is unlocked or that your bypass plugin is working. Some emotes require a specific pose or a target. Check any notification shown before marking the animation as failed."),
        ("How do chair-sit and doze tests work?", "With “Sit / Doze anywhere” enabled in Settings, LalaLabs can trigger those tests without furniture. If you disable it, you’ll need to trigger them manually."),
        ("Can I add a facial expression to an animation?", "Yes. Open the ... menu beside “Test”, then choose “Adjust Expression” to select a vanilla expression. Your selection is reapplied when you try another conversion adjustment."),
        ("What’s the difference between “Full Face” and “Mouth Only”?", "For lip syncs, “Full Face” keeps the facial performance, including the eyes and brows. “Mouth Only” focuses on mouth movement and leaves the upper face unchanged."),
        ("What does “Disable for Lalafell” do?", "It removes that animation’s Lalafell redirects while leaving other races unchanged. This can help when multiple options would otherwise conflict. Click it again to restore the redirects while the backup is available."),
        ("Can I undo a conversion?", "Yes. Use the restore arrow beside a mod on Choose a mod, or Manage backups beside its name. You can restore available changes or select individual items while keeping unrelated edits. Settings → Manage backups also lists previous and disconnected backups. Full PMP snapshots are kept separately. Restoring does not require Ko-fi membership."),
        ("What happens if I clear my backups?", "Your installed mods stay as they are, but LalaLabs can no longer restore their backed-up originals."),
        ("Do I need to keep LalaLabs open after converting?", "No. Converted files stay in the mod. Temporary test settings are removed when the test ends."),
        ("Why aren’t my VFX the right size or position?", "VFX don’t always resize with the animation. The experimental VFX adjustment can attempt to resize and reposition supported effects, but results vary between mods."),
        ("What requires Ko-fi membership?", "Multi convert, Express Convert, experimental VFX adjustments, advanced lip-sync adjustments, LivePose modification, experimental summon adjustments, and bot customisation require an active linked membership. You can verify your membership in Settings using your full Ko-fi email address or transaction ID."),
        ("How does Express Convert work?", "Choose all mods or selected Penumbra folders, then work through the animations in a guided queue. Up to five upcoming animations prepare in the background. Press Test, then Worked or Try again. Skip & revert undoes only that animation’s Express changes. Pause saves your progress, and opening Express Convert again lets you resume after the installed mods are rechecked."),
        ("Why isn’t a newly installed mod showing in the list?", "The list updates automatically when a new install is detected. Check your search and “Emote mods only” filter, or use the refresh icon to scan again."),
    ];

    private void DrawHelp()
    {
        if (diagnosticsOpen) { DrawDiagnostics(); return; }
        var scale = Scale;
        PadPlan(16);
        var start = ImGui.GetCursorScreenPos();
        var backSize = new Vector2(22, 26) * scale;
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##back-help", backSize); }
        finally { ImGui.PopStyleColor(); }
        var hovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.ChevronLeft, start + backSize / 2, hovered || ImGui.IsItemFocused() ? Accent : BrowserIcon);
        if (hovered) ShowTooltip("Back");
        if (back) { helpOpen = false; return; }
        using (fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(start + new Vector2(27 * scale, (backSize.Y - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted("Help");
        }
        ImGui.SetCursorScreenPos(start + new Vector2(0, backSize.Y + 18 * scale));
        if (DrawReviewButton("Watch the quick guide", new Vector2(-1, 34 * scale)))
        {
            StartQuickGuide();
            return;
        }
        PadPlan(10);
        if (DrawReviewButton("Create diagnostic report", new Vector2(-1, 34 * scale)))
        {
            OpenDiagnostics();
            return;
        }
        PadPlan(12);
        for (var index = 0; index < HelpQuestions.Length; index++)
        {
            ImGui.PushID(index);
            try { DrawHelpQuestion(index); }
            finally { ImGui.PopID(); }
        }
        if (DrawCenteredLink("Replay introduction", FontAwesomeIcon.Play)) StartIntroduction();
        // Match the question cards' trailing gap below the final action too.
        ImGui.Dummy(new Vector2(0, 8 * scale));
    }

    private void DrawHelpQuestion(int index)
    {
        var (question, answer) = HelpQuestions[index];
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var padding = 12 * scale;
        var questionWidth = Math.Max(1, width - 44 * scale);
        float headerHeight;
        using (fonts?.Action.Push()) headerHeight = Math.Max(44 * scale, ImGui.CalcTextSize(question, false, questionWidth).Y + 20 * scale);
        var expanded = expandedHelp.Contains(index);
        var clicked = ImGui.InvisibleButton("##question", new Vector2(width, headerHeight));
        var hovered = ImGui.IsItemHovered() || ImGui.IsItemFocused();
        if (clicked)
        {
            if (expanded) expandedHelp.Remove(index);
            else expandedHelp.Add(index);
            expanded = !expanded;
        }
        var answerWidth = Math.Max(1, width - padding * 2);
        var totalHeight = headerHeight + (expanded ? ImGui.CalcTextSize(answer, false, answerWidth).Y + 20 * scale : 0);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + new Vector2(width, totalHeight), hovered ? Tint(.10f, .20f, .22f) : Tint(.072f, .138f, .155f), 9 * scale);
        draw.AddRect(start, start + new Vector2(width, totalHeight), expanded ? ImGui.GetColorU32(Accent with { W = .65f }) : Tint(.22f, .36f, .36f), 9 * scale);
        using (fonts?.Action.Push())
        {
            var questionHeight = ImGui.CalcTextSize(question, false, questionWidth).Y;
            ImGui.SetCursorScreenPos(start + new Vector2(padding, (headerHeight - questionHeight) / 2));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + questionWidth);
            try { ImGui.TextUnformatted(question); }
            finally { ImGui.PopTextWrapPos(); }
        }
        DrawGlyph(expanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown,
            start + new Vector2(width - 19 * scale, headerHeight / 2), expanded || hovered ? Accent : Muted);
        if (expanded)
        {
            draw.AddLine(start + new Vector2(padding, headerHeight), start + new Vector2(width - padding, headerHeight), Tint(.19f, .31f, .31f));
            ImGui.SetCursorScreenPos(start + new Vector2(padding, headerHeight + 9 * scale));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + answerWidth);
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            try { ImGui.TextUnformatted(answer); }
            finally { ImGui.PopStyleColor(); ImGui.PopTextWrapPos(); }
        }
        ImGui.SetCursorScreenPos(start + new Vector2(0, totalHeight));
        ImGui.Dummy(new Vector2(width, 8 * scale));
    }
}
