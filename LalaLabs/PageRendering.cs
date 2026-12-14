using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    // Presentation-only router. Shared renderers retain their handlers, item IDs,
    // validation, fixed footers, scrolling and virtualisation with the current presentation.
    private void DrawScreenContent(float scale)
    {
        var studioSplash = screen == Screen.Introduction && introductionStep == 0 && !settingsOpen && !helpOpen && !changelogOpen && !botEditorOpen;
        DrawInterfaceBackdrop(fullPage: studioSplash);
        if (studioSplash)
        {
            DrawInterfaceFrame(showHeaderRule: false);
            var position = ImGui.GetWindowPos();
            var size = ImGui.GetWindowSize();
            glassNudgeWindowStart = position;
            glassNudgeWindowEnd = position + size;
            ImGui.SetCursorPos(Vector2.Zero);
            var open = ImGui.BeginChild("studio-welcome-screen", size, false,
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground);
            try
            {
                if (open)
                {
                    // Paint the splash on its own full-window child layer as well:
                    // no native window/header background can show through it.
                    var draw = ImGui.GetWindowDrawList();
                    draw.PushClipRect(position, position + size, false);
                    try
                    {
                        draw.AddRectFilled(position + Vector2.One, position + size - Vector2.One,
                            ImGui.GetColorU32(new Vector4(.045f, .085f, .135f, 1)), 14 * scale);
                    }
                    finally { draw.PopClipRect(); }
                    ImGui.SetCursorScreenPos(position + new Vector2(18, 6) * scale);
                    DrawIntroduction();
                    DrawStudioWindowControls(position, size);
                }
            }
            finally { ImGui.EndChild(); }
            return;
        }
        DrawChrome();
        DrawInterfaceFrame();
        glassNudgeWindowStart = ImGui.GetWindowPos();
        glassNudgeWindowEnd = glassNudgeWindowStart + ImGui.GetWindowSize();
        if (!visible || docked) return;
        var canRestore = modBatch is null && !settingsOpen && !helpOpen && !changelogOpen && screen == Screen.Review
            && backups.StorageLocations.Error is null && selected is { } mod && backups.HasBackup(mod);
        var canRestoreFromBrowser = modBatch is null && !settingsOpen && !helpOpen && !changelogOpen && !botEditorOpen
            && screen == Screen.Browse && backups.StorageLocations.Error is null && browserRestoreMod is { } browserMod
            && browser.Listings?.GetValueOrDefault(browserMod.Key)?.BackupAvailable == true;
        if (!canRestore && !canRestoreFromBrowser && modBatch is null)
        {
            restorePromptOpen = false;
            browserRestoreMod = null;
        }
        var footer = 40 * scale;
        var flags = changelogOpen || !settingsOpen && !helpOpen && screen is Screen.Browse or Screen.Introduction or Screen.QuickGuide
            ? ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None;
        if (PromptOpen) flags |= ImGuiWindowFlags.NoScrollWithMouse;
        var scroll = !changelogOpen && (settingsOpen || helpOpen || botEditorOpen
            || screen is not (Screen.Welcome or Screen.Introduction or Screen.QuickGuide));
        var id = changelogOpen ? "changelog-screen" : helpOpen ? "help-screen" : settingsOpen ? "settings-screen" : "screen";
        var height = Math.Max(160 * scale, ImGui.GetContentRegionAvail().Y - footer);
        var frame = changelogOpen || !settingsOpen && !helpOpen && !botEditorOpen
            && screen is Screen.Browse or Screen.Plan or Screen.Review or Screen.ExpressSetup or Screen.ExpressReview or Screen.QuickEmotes or Screen.QuickEmoteSettings;
        var opened = frame ? BeginPageFrame(id, height)
            : scroll ? BeginPageScroll(id, height, fullPage: true, flags: flags)
            : ImGui.BeginChild(id, new Vector2(0, height), false, flags);
        try
        {
            if (!opened) return;
            if (changelogOpen) DrawChangelog();
            else if (helpOpen) DrawHelp();
            else if (settingsOpen) DrawSettings();
            else if (botEditorOpen) DrawBotEditor(ImGui.GetContentRegionAvail().X);
            else if (backups.StorageLocations.Error is not null && screen is not (Screen.Introduction or Screen.QuickGuide))
            {
                PadPlan(16);
                ImGui.TextWrapped("Backup storage needs attention before converting or restoring mods.");
                if (DrawReviewButton("Open Settings", new Vector2(-1, 34 * scale))) OpenSettings();
            }
            else
            {
                if (notice.Length > 0 && stage is null)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Amber);
                    try { ImGui.TextWrapped(notice); } finally { ImGui.PopStyleColor(); }
                    ImGui.Spacing();
                }
                switch (screen)
                {
                    case Screen.Introduction: DrawIntroduction(); break;
                    case Screen.QuickGuide: DrawQuickGuide(); break;
                    case Screen.Welcome:
                        if (ChristmasHomepageArt.Enabled) DrawChristmasHome();
                        else DrawHome();
                        break;
                    case Screen.Browse: DrawBrowse(); break;
                    case Screen.Analyse: DrawSplash("Analysing mod", false); break;
                    case Screen.Rescan: DrawRescan(); break;
                    case Screen.Plan: DrawPlan(); break;
                    case Screen.VerifyExisting: DrawSplash("Verifying Lalafell support", false); break;
                    case Screen.Convert: DrawSplash(restorePending ? "Restoring mod" : "Converting animations", true); break;
                    case Screen.Review: DrawReview(canRestore); break;
                    case Screen.LivePose: DrawLivePosePage(); break;
                    case Screen.ManualLip: DrawManualLipPage(); break;
                    case Screen.ExpressionStudio: DrawExpressionStudio(); break;
                    case Screen.CreateMod: DrawCreateMod(); break;
                    case Screen.CreatingMod: DrawSplash("Creating your mod", true); break;
                    case Screen.QuickEmotes: DrawQuickEmotesPage(); break;
                    case Screen.QuickEmoteSettings: DrawQuickEmoteSettingsPage(); break;
                    case Screen.SummonDiagnostics: DrawSummonDiagnostics(); break;
                    case Screen.SummonReport: DrawSplash("Creating summons report", false); break;
                    case Screen.ExpressSetup: DrawExpressSetup(); break;
                    case Screen.ExpressReview: DrawExpressReview(); break;
                    case Screen.ExpressStop: DrawExpressStop(); break;
                }
            }
        }
        finally
        {
            if (frame) EndPageFrame();
            else if (scroll) EndPageScroll();
            else ImGui.EndChild();
        }
        DrawFooterRule(footer);
        using (fonts?.Small.Push())
        {
            Center("WAHWorks™ 2026", Muted);
            if (screen == Screen.Introduction) return;
            var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            DrawPenumbraStatus(center.Y, ImGui.GetItemRectMin().X);
            var footerCenterY = ImGui.GetWindowPos().Y + ImGui.GetWindowSize().Y - footer / 2;
            DrawKoFiButton(footerCenterY - 2 * scale);
        }
    }

    private void DrawSplash(string title, bool processing)
    {
        // Preserve the operation's existing timing/progress/cancellation contract.
        if (stage is { Shown: 0 } current) current.Shown = Stopwatch.GetTimestamp();
        var scale = Scale;
        ImGui.Dummy(new Vector2(0, (processing ? 10 : 38) * scale));
        DrawMascot(processing ? restorePending ? MascotExpression.Restoring : MascotExpression.Converting : MascotExpression.Analysing);
        Heading(title);
        if (Volatile.Read(ref batchProgress) is { } progress) CenterModName(progress);
        Center(selected?.Name ?? "", Muted);
        ImGui.Dummy(new Vector2(0, 15 * scale));
        var preparing = stage?.Label == "Preparing remaining animations…" ? remainingPreparation : null;
        ImGui.TextWrapped(diagnosticGenerating ? Volatile.Read(ref diagnosticDetail)
            : preparing is not null ? Volatile.Read(ref preparing.Detail) : stage?.Label ?? "Finishing…");
        if (Volatile.Read(ref samplingProgress) is { Length: > 0 } sampling)
            using (fonts?.Small.Push()) ImGui.TextColored(Muted, sampling);
        var fraction = Volatile.Read(ref samplingFraction);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.035f, .075f, .12f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Lerp(new Vector4(.07f, .14f, .22f, 1), Accent, .40f));
        try { ImGui.ProgressBar(fraction >= 0 ? fraction : preparing is not null ? Volatile.Read(ref preparing.Progress) : stage?.Progress ?? 1, new Vector2(-1, 8 * scale), ""); }
        finally { ImGui.PopStyleColor(2); }
        if (stage is not null)
        {
            PadPlan(12);
            var cancelling = operationCancellation?.IsCancellationRequested == true;
            ImGui.BeginDisabled(cancelling || stage.WaitForDisplay || screen==Screen.CreatingMod&&stage.Work.IsCompletedSuccessfully);
            try { if (DrawReviewButton(cancelling ? "Cancelling…" : "Cancel", new Vector2(-1, 30 * scale))) CancelOperation(); }
            finally { ImGui.EndDisabled(); }
        }
    }

    private void DrawReviewCardSurface(Vector2 start, Vector2 end, ReviewTest[] options)
    {
        var draw = ImGui.GetWindowDrawList();
        var headerEnd = new Vector2(end.X - 1, Math.Min(end.Y, start.Y + 50 * Scale));
        draw.AddRectFilled(start + Vector2.One, headerEnd, ImGui.GetColorU32(new Vector4(.09f, .17f, .25f, 1)), 8 * Scale, ImDrawFlags.RoundCornersTop);
        var active = false;
        if (activeReviewTest is not null)
            foreach (var option in options)
                foreach (var animation in option.Animations)
                    if (activeReviewTest.Animations.Contains(animation)) active = true;
        if (active)
            draw.AddLine(start + new Vector2(2, 8) * Scale, new Vector2(start.X + 2 * Scale, end.Y - 8 * Scale),
                ImGui.GetColorU32(Accent with { W = .8f }), 2 * Scale);
    }
}
