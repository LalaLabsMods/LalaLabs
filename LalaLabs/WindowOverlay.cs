using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record Notification(string Message, FontAwesomeIcon Icon, double Started);

    private bool restorePromptOpen;
    private ModEntry? browserRestoreMod;
    private bool PromptOpen => homeToolsMenuOpen || quickEntryEditor is not null || quickCategoryAction is not null || createModPicker || createModCopyPicker is not null || expressionLipPrompt is not null || studioPicker is not null || audioAdjustmentEdit is not null || vfxLibrary is not null || tailMovementEdit is not null && stage is null || manualLipClearPrompt || manualLipDiscardPrompt || manualLipReplacement is not null || manualLipEdit is { GenerateOptions: true } || backupManager is not null || backupFolderPickerOpen || modTestSettingsOpen || duplicateAnimationPrompt is not null || reviewFiltersOpen || koFiPromptOpen || vfxOptionsMenu is not null || vfxTuning is not null || summonTuning is not null || summonDiagnosticMenu is not null || livePoseAbandonPrompt || livePoseConfirm is not null || restorePromptOpen || clearBackupsPromptOpen || expressionPicker is not null || animationMenu is not null || boneFilterPicker is not null || lalafellDisablePrompt is not null || botEquipmentPicker is not null || botColourPicker is not null;
    private Notification? notification;
    private string? windowTooltip;
    private bool? conversionTooltipMulti;

    private void ShowTooltip(string text)
    {
        windowTooltip = text;
        conversionTooltipMulti = null;
    }

    private void Notify(string message, FontAwesomeIcon icon = FontAwesomeIcon.InfoCircle) =>
        notification = new Notification(message, icon, ImGui.GetTime());

    private void DrawWindowOverlay(bool focusPrompt)
    {
        // Inspection can finish before its loading-screen minimum expires.
        // Do not let Continue navigate while that final stage still owns the
        // destination screen: it would subsequently send the user back to Review.
        if (manualLipReplacement is not null && stage is not null) return;
        var noticeDuration = notification?.Icon == FontAwesomeIcon.ExclamationTriangle ? 5.2 : 3.6;
        var elapsed = notification is { } notice ? ImGui.GetTime() - notice.Started : noticeDuration;
        if (elapsed >= noticeDuration) notification = null;
        if (!PromptOpen && windowTooltip is null && (notification is null || stage is not null)) return;

        var origin = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var cursor = ImGui.GetCursorScreenPos();
        var flags = ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        if (!PromptOpen) flags |= ImGuiWindowFlags.NoInputs;

        // A later sibling child draws above the page and footer in the same plugin window.
        ImGui.SetCursorScreenPos(origin + Vector2.One);
        var opened = ImGui.BeginChild("window-overlay", size - new Vector2(2), false, flags);
        try
        {
            if (!opened) return;
            if(homeToolsMenuOpen)DrawHomeToolsMenu(origin,size,focusPrompt);
            else if(quickEntryEditor is not null)DrawQuickEntryDialog(origin,size);
            else if(quickCategoryAction is not null)DrawQuickCategoryDialog(origin,size);
            else if(createModPicker)DrawCreateModPicker(origin,size);
            else if(createModCopyPicker is not null)DrawCreateModCopyPicker(origin,size);
            else if (audioAdjustmentEdit is not null) DrawAudioAdjustment(origin,size);
            else if (vfxLibrary is not null) DrawVfxLibrary(origin,size);
            else if (tailMovementEdit is not null) DrawTailMovement(origin, size);
            else if (manualLipClearPrompt || manualLipDiscardPrompt) DrawManualLipDiscardDialog(origin, size);
            else if (manualLipReplacement is { } replacement) DrawManualLipReplacementDialog(replacement, origin, size);
            else if (manualLipEdit is { GenerateOptions: true } lipEdit) DrawManualLipGenerateDialog(lipEdit, origin, size);
            else if (backupManager is not null) DrawBackupManager(origin,size);
            else if (backupFolderPickerOpen) DrawBackupFolderPicker(origin, size);
            else if (modTestSettingsOpen) DrawModTestSettings(origin, size);
            else if (reviewFiltersOpen) DrawReviewFilterPopup(origin, size, focusPrompt);
            else if (koFiPromptOpen) DrawKoFiPrompt(origin, size, focusPrompt);
            else if (vfxOptionsMenu is not null) DrawVfxOptionsMenu(origin, size);
            else if (vfxTuning is not null) DrawVfxTuning(origin, size, focusPrompt);
            else if (summonTuning is not null) DrawSummonTuning(origin, size, focusPrompt);
            else if (summonDiagnosticMenu is not null) DrawSummonDiagnosticMenu(origin, size);
            else if (livePoseAbandonPrompt) DrawAbandonLivePoseRecovery(origin, size);
            else if (livePoseConfirm is not null) DrawLivePoseConfirmation(origin, size, focusPrompt);
            else if (botColourPicker is not null) DrawBotColourPicker(origin, size, focusPrompt);
            else if (botEquipmentPicker is not null) DrawBotEquipmentPicker(origin, size, focusPrompt);
            else if (lalafellDisablePrompt is not null) DrawConfirmation(origin, size, focusPrompt);
            else if (animationMenu is not null) DrawAnimationMenu(origin, size, focusPrompt);
            else if (duplicateAnimationPrompt is not null) DrawDuplicateAnimation(origin,size,focusPrompt);
            else if (boneFilterPicker is not null) DrawBoneFilterPicker(origin, size, focusPrompt);
            else if (expressionLipPrompt is not null) DrawExpressionLipChoice(origin,size);
            else if (expressionPicker is not null) DrawExpressionPicker(origin, size, focusPrompt);
            else if(studioPicker is not null)DrawStudioPicker(origin,size);
            else if (PromptOpen) DrawConfirmation(origin, size, focusPrompt);
            else
            {
                if (notification is { } current && stage is null) DrawNotification(current, origin, size, elapsed, noticeDuration);
                if (windowTooltip is { } text)
                {
                    if (conversionTooltipMulti is { } multi) DrawConversionTooltip(text, multi, origin, size);
                    else DrawWindowTooltip(text, origin, size);
                }
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.SetCursorScreenPos(cursor);
        }
    }

    private void DrawWindowTooltip(string text, Vector2 window, Vector2 size)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var inset = new Vector2(12 * scale);
        var lower = window + inset;
        var upper = window + size - inset;
        var available = upper - lower;
        var padding = new Vector2(11, 8) * scale;
        var wrapWidth = MathF.Min(240 * scale, available.X - 2 * padding.X);
        var textSize = ImGui.CalcTextSize(text, false, wrapWidth);
        var box = Vector2.Min(available, textSize + 2 * padding);
        var mouse = ImGui.GetMousePos();
        var below = mouse.Y + 18 * scale;
        var preferred = new Vector2(mouse.X + 13 * scale, below + box.Y <= upper.Y ? below : mouse.Y - box.Y - 11 * scale);
        var start = Vector2.Clamp(SnapToPixel(preferred), lower, upper - box);
        var end = start + box;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, end, Tint(.10f, .17f, .19f), 7 * scale);
        draw.AddRect(start, end, Tint(.32f, .56f, .51f), 7 * scale);

        ImGui.PushClipRect(start + Vector2.One, end - Vector2.One, true);
        ImGui.SetCursorScreenPos(start + padding);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrapWidth);
        try { ImGui.TextUnformatted(text); }
        finally
        {
            ImGui.PopTextWrapPos();
            ImGui.PopClipRect();
        }
    }

    private void DrawConfirmation(Vector2 window, Vector2 size, bool focusPrompt)
    {
        var clearing = clearBackupsPromptOpen;
        var disabling = lalafellDisablePrompt;
        if (focusPrompt) ImGui.SetWindowFocus();
        if (ImGui.IsWindowFocused() && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            restorePromptOpen = clearBackupsPromptOpen = false;
            browserRestoreMod = null;
            lalafellDisablePrompt = null;
            return;
        }

        var scale = Scale;
        var count = clearing ? backupEntries!.Where(entry => !entry.RestorePending)
            .Select(entry => entry.Id[..64]).Distinct(StringComparer.OrdinalIgnoreCase).Count() : 0;
        var title = disabling is not null ? "Disable for Lalafell?" : clearing ? "Clear animation restore backups?" : "Restore original mod?";
        var message = disabling is not null
            ? "Use this when multiple animations would conflict. Only this animation's Lalafell redirects will be removed; other races are unchanged.\n\nClick the button again to re-enable it later, as long as you haven't cleared this mod's backups in Settings."
            : clearing
            ? $"Deletes individual restore files for {count} {(count == 1 ? "mod" : "mods")}. Your mods will stay as they are, but LalaLabs will no longer be able to restore their original files.\n\nFull mod (.pmp) backups are kept."
            : "Restore available LalaLabs changes while keeping your other edits. Conflicting changes and backup records will be kept.";
        var browserTarget = restorePromptOpen ? browserRestoreMod : null;
        if (browserTarget is not null)
            message = $"{browserTarget.Name}\n\n{message}\n\nNo new backup will be created. Files changed outside LalaLabs will not be overwritten.";
        else if (!clearing && disabling is null && modBatch is not null && selected is { } restoring)
            message = $"{restoring.Name}\n\n{message}";
        var draw = ImGui.GetWindowDrawList();
        var panelWidth = MathF.Min(324 * scale, size.X - 32 * scale);
        var wrapWidth = panelWidth - 36 * scale;
        var buttonTop = MathF.Max(118 * scale, 79 * scale + ImGui.CalcTextSize(message, false, wrapWidth).Y);
        var panelSize = new Vector2(panelWidth, buttonTop + 54 * scale);
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        Vector2 At(float x, float y) => panel + new Vector2(x, y) * scale;
        draw.PushClipRect(window, window + size, false);
        try
        {
            draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .68f), 14 * scale);
            draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
            draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
            draw.AddRectFilled(At(18, 18), At(50, 50), Tint(.13f, .24f, .23f), 8 * scale);
            DrawGlyph(disabling is not null ? FontAwesomeIcon.Ban : clearing ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.UndoAlt, At(34, 34), clearing ? Amber : Accent);

            using (fonts?.Heading.Push())
            {
                ImGui.SetCursorScreenPos(At(62, 34) - new Vector2(0, ImGui.GetTextLineHeight() / 2));
                ImGui.TextUnformatted(FitSingleLine(title, panelSize.X - 80 * scale));
            }
            ImGui.SetCursorScreenPos(At(18, 64));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrapWidth);
            try { ImGui.TextColored(Muted, message); }
            finally { ImGui.PopTextWrapPos(); }

            var buttonWidth = (panelSize.X - 46 * scale) / 2;
            var buttonSize = new Vector2(buttonWidth, 36 * scale);
            ImGui.SetCursorScreenPos(At(18, 0) + new Vector2(0, buttonTop));
            if (focusPrompt) ImGui.SetKeyboardFocusHere();
            var cancel = ImGui.Button("Cancel", buttonSize);
            ImGui.SetCursorScreenPos(At(28, 0) + new Vector2(buttonWidth, buttonTop));
            var confirm = disabling is not null ? Primary("Disable", buttonSize, out _) : clearing
                ? DrawFeedbackButton("Delete backups", FontAwesomeIcon.Trash, buttonSize, success: false)
                : Primary("Restore", buttonSize, out _);
            if (cancel || confirm) { restorePromptOpen = clearBackupsPromptOpen = false; lalafellDisablePrompt = null; browserRestoreMod = null; }
            if (confirm)
            {
                if (disabling is not null) { animationMenu = null; Run(() => ChangeLalafellSupport(disabling)); }
                else if (browserTarget is not null) Run(() => Restore(browserTarget, fromBrowser: true));
                else Run(clearing ? ClearBackups : Restore);
            }
        }
        finally { draw.PopClipRect(); }
    }

    private void DrawNotification(Notification notice, Vector2 window, Vector2 size, double elapsed, double duration)
    {
        const double slideSeconds = .25;
        var progress = (float)Math.Clamp(Math.Min(elapsed, duration - elapsed) / slideSeconds, 0, 1);
        var slide = progress * progress * (3 - 2 * progress);
        var scale = Scale;
        var width = size.X - 36 * scale;
        var wrapWidth = width - 54 * scale;
        var textHeight = ImGui.CalcTextSize(notice.Message, false, wrapWidth).Y;
        var height = MathF.Max(39 * scale, textHeight + 20 * scale);
        var headerBottom = window.Y + 55 * scale;
        var top = SnapToPixel(new Vector2(window.X + 18 * scale, headerBottom - height + (height + 8 * scale) * slide));

        ImGui.PushClipRect(new Vector2(window.X, headerBottom), window + size, true);
        try
        {
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(top, top + new Vector2(width, height), Tint(.101f, .205f, .193f), 8 * scale);
            draw.AddRect(top, top + new Vector2(width, height), Tint(.24f, .46f, .40f), 8 * scale);
            DrawGlyph(notice.Icon, top + new Vector2(19 * scale, height / 2),
                notice.Icon == FontAwesomeIcon.ExclamationTriangle ? Amber : Accent);
            ImGui.SetCursorScreenPos(top + new Vector2(36 * scale, (height - textHeight) / 2));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrapWidth);
            try { ImGui.TextUnformatted(notice.Message); }
            finally { ImGui.PopTextWrapPos(); }
        }
        finally { ImGui.PopClipRect(); }
    }
}

