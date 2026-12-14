using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed class BackupFolderBrowser(bool pmp)
    {
        internal readonly bool Pmp = pmp;
        internal string PathInput = "", NewFolder = "";
        internal BackupFolderListing? Listing;
        internal Task<BackupFolderListing>? Work;
        internal CancellationTokenSource? Cancellation;
        internal bool ResetScroll;
        internal bool Creating;
        internal string? OperationError;
    }
    private BackupFolderBrowser? backupFolderBrowser;
    private bool backupFolderPickerOpen => backupFolderBrowser is not null;

    private void OpenBackupFolderPicker(bool pmp, string path)
    {
        CloseBackupFolderPicker();
        var browser = backupFolderBrowser = new(pmp);
        ReadBackupFolder(browser, path, nearestExisting: true);
    }
    private void CloseBackupFolderPicker()
    {
        if (backupFolderBrowser is not { } browser) return;
        backupFolderBrowser = null;
        browser.Cancellation?.Cancel();
        if (browser.Cancellation is { } cancellation)
        {
            if (browser.Work is { IsCompleted: false } work)
                _ = work.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
            else cancellation.Dispose();
        }
    }
    private void ReadBackupFolder(BackupFolderBrowser browser, string? path, bool nearestExisting = false, string? create = null)
    {
        var previousCancellation = browser.Cancellation;
        previousCancellation?.Cancel();
        if (previousCancellation is not null)
        {
            if (browser.Work is { IsCompleted: false } previous)
                _ = previous.ContinueWith(_ => previousCancellation.Dispose(), TaskScheduler.Default);
            else previousCancellation.Dispose();
        }
        browser.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = browser.Cancellation.Token;
        browser.PathInput = path ?? "";
        browser.Creating = create is not null;
        browser.OperationError = null;
        browser.ResetScroll = true;
        browser.Work = backgroundWork.Start(() => Task.Run(() => create is null
            ? BackupFolderListing.Read(path, token, nearestExisting)
            : BackupFolderListing.Create(path!, create, token), token));
    }
    private void DrawBackupFolderPicker(Vector2 window, Vector2 size)
    {
        if (backupFolderBrowser is not { } browser) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { CloseBackupFolderPicker(); return; }
        if (browser.Work is { IsCompleted: true } completed)
        {
            browser.Work = null;
            try
            {
                var result = completed.GetAwaiter().GetResult();
                if (browser.Creating && result.Error is not null) browser.OperationError = result.Error;
                else
                {
                    browser.Listing = result;
                    browser.PathInput = result.Path ?? "";
                    if (browser.Creating) browser.NewFolder = "";
                }
            }
            catch (OperationCanceledException) { }
        }
        var scale = Scale;
        var dimensions = new Vector2(Math.Min(420 * scale, size.X - 28 * scale), Math.Min(430 * scale, size.Y - 80 * scale));
        var panel = SnapToPixel(window + (size - dimensions) / 2);
        var padding = 14 * scale;
        var width = dimensions.X - 2 * padding;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(window, window + size, false);
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.015f, .025f, .04f, .18f), 14 * scale);
        draw.PopClipRect();
        draw.AddRectFilled(panel, panel + dimensions, Tint(.078f, .135f, .155f), 10 * scale);
        draw.AddRect(panel, panel + dimensions, ImGui.GetColorU32(Accent with { W = .55f }), 10 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 14 * scale));
        using (fonts?.Header.Push()) ImGui.TextUnformatted("Choose backup folder");
        if (FolderPickerIcon("close", FontAwesomeIcon.Times, panel + new Vector2(dimensions.X - 37 * scale, 8 * scale), "Close"))
        { CloseBackupFolderPicker(); return; }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 37 * scale));
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, browser.Pmp ? "Full mod (.pmp) backups" : "Animation restore backups");
        var listing = browser.Listing;
        var busy = browser.Work is not null;
        PushBoneComboStyle(scale);
        try
        {
            var pathRow = panel + new Vector2(padding, 59 * scale);
            var navigateUp = FolderPickerIcon("up", FontAwesomeIcon.ArrowUp, pathRow, "Parent folder", !busy && listing is { Path: not null, Error: null });
            var drives = FolderPickerIcon("drives", FontAwesomeIcon.Hdd, pathRow + new Vector2(31 * scale, 0), "Drives", !busy);
            ImGui.SetCursorScreenPos(pathRow + new Vector2(64 * scale, 0));
            ImGui.SetNextItemWidth(width - 96 * scale);
            bool enter;
            ImGui.BeginDisabled(busy);
            using (fonts?.Small.Push()) enter = ImGui.InputTextWithHint("##backup-folder-path", "Folder path", ref browser.PathInput, 2048, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.EndDisabled();
            var go = FolderPickerIcon("go", FontAwesomeIcon.ArrowRight, pathRow + new Vector2(width - 28 * scale, 0), "Open folder", !busy);
            if (navigateUp) ReadBackupFolder(browser, Directory.GetParent(listing!.Path!)?.FullName);
            else if (drives) ReadBackupFolder(browser, null);
            else if ((enter || go) && !busy) ReadBackupFolder(browser, browser.PathInput);
            var newRow = panel + new Vector2(padding, 94 * scale);
            ImGui.SetCursorScreenPos(newRow);
            ImGui.SetNextItemWidth(width - 33 * scale);
            ImGui.BeginDisabled(busy || listing is not { Path: not null, Error: null });
            using (fonts?.Small.Push()) ImGui.InputTextWithHint("##backup-new-folder", "New folder name", ref browser.NewFolder, 100);
            if (FolderPickerIcon("new", FontAwesomeIcon.Plus, newRow + new Vector2(width - 28 * scale, 0), "Create and open folder", browser.NewFolder.Trim().Length > 0))
            {
                ReadBackupFolder(browser, listing!.Path, create: browser.NewFolder);
            }
            ImGui.EndDisabled();
        }
        finally { PopBoneComboStyle(); }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 130 * scale));
        var opened = ImGui.BeginChild("backup-folder-list", new Vector2(width, Math.Max(40 * scale, dimensions.Y - 226 * scale)), false, ImGuiWindowFlags.NoBackground);
        try
        {
            if (opened)
            {
                using var font = fonts?.Body.Push();
                if (browser.ResetScroll) { ImGui.SetScrollY(0); browser.ResetScroll = false; }
                if (browser.Work is not null) ImGui.TextColored(Muted, "Reading folders…");
                else if (listing?.Error is { } error) ImGui.TextWrapped(error);
                else if (listing is not null)
                {
                    if (browser.OperationError is { } operationError) ImGui.TextWrapped(operationError);
                    if (listing.Folders.Length == 0) ImGui.TextColored(Muted, listing.Empty ? "This folder is empty." : "No subfolders.");
                    foreach (var folder in listing.Folders)
                    {
                        var at = SnapToPixel(ImGui.GetCursorScreenPos());
                        var rowWidth = ImGui.GetContentRegionAvail().X;
                        var selected = ImGui.InvisibleButton("##folder-" + folder, new Vector2(rowWidth, 29 * scale));
                        var hovered = ImGui.IsItemHovered();
                        var rowDraw = ImGui.GetWindowDrawList();
                        if (hovered) rowDraw.AddRectFilled(at, at + new Vector2(rowWidth, 29 * scale), ImGui.GetColorU32(Accent with { W = .10f }), 5 * scale);
                        DrawGlyph(FontAwesomeIcon.Folder, at + new Vector2(12, 14) * scale, Accent);
                        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
                        if (string.IsNullOrEmpty(name)) name = folder;
                        rowDraw.AddText(SnapToPixel(at + new Vector2(29 * scale, (29 * scale - ImGui.GetTextLineHeight()) / 2)), ImGui.GetColorU32(Accent), FitSingleLine(name, rowWidth - 49 * scale));
                        DrawGlyph(FontAwesomeIcon.ChevronRight, at + new Vector2(rowWidth - 9 * scale, 14 * scale), Accent);
                        if (hovered) ShowTooltip(folder);
                        if (selected) { ReadBackupFolder(browser, folder); break; }
                    }
                }
            }
        }
        finally { ImGui.EndChild(); }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, dimensions.Y - 87 * scale));
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextColored(Muted, listing?.Truncated == true ? "Showing the first 2,000 folders. Enter a path to open another."
                : listing is { Path: not null, Empty: false, Error: null } ? "Open or create an empty folder. Existing backups move automatically."
                : "Choose an empty folder. Existing backups move automatically.");
            ImGui.PopTextWrapPos();
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, dimensions.Y - 44 * scale));
        var cancel = DrawReviewButton("Cancel", new Vector2(width * .34f, 30 * scale));
        ImGui.SameLine(0, 7 * scale);
        ImGui.BeginDisabled(browser.Work is not null || browser.OperationError is not null || listing is not { Path: not null, Empty: true, Error: null } || !CanMoveBackupFolders);
        var choose = Primary("Use this folder", new Vector2(width * .66f - 7 * scale, 30 * scale), out _);
        ImGui.EndDisabled();
        if (cancel || choose)
        {
            var path = listing?.Path;
            CloseBackupFolderPicker();
            if (choose && path is not null) Run(() => MoveBackupFolder(browser.Pmp, path));
        }
        else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsAnyItemHovered() && !ImGui.IsAnyItemActive()
            && ImGui.IsMouseHoveringRect(window, window + size))
        { chromeDragging = false; chromeDragStart = (ImGui.GetMousePos(), window); }
        if (windowTooltip is { } tooltip)
        {
            ImGui.SetCursorScreenPos(window + Vector2.One);
            var layer = ImGui.BeginChild("backup-folder-tooltip", size - new Vector2(2), false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try { if (layer) DrawWindowTooltip(tooltip, window, size); }
            finally { ImGui.EndChild(); }
        }
    }
    private bool FolderPickerIcon(string id, FontAwesomeIcon icon, Vector2 position, string tooltip, bool enabled = true)
    {
        ImGui.SetCursorScreenPos(SnapToPixel(position));
        ImGui.BeginDisabled(!enabled);
        var clicked = DrawReviewButton("##backup-picker-" + id, new Vector2(28 * Scale));
        DrawGlyph(icon, position + new Vector2(14 * Scale), Accent);
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        if (hovered) ShowTooltip(tooltip);
        return clicked;
    }
}
