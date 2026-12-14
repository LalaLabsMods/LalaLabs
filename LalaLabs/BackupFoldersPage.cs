using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private Task<string>? backupFolderMove;
    private string BackupModRoot() => penumbra.HasDirectoryApi ? penumbra.Directory()
        : Volatile.Read(ref localPenumbra)?.Directory ?? "";

    private void RetryBackupRecovery()
    {
        if (!CanMoveBackupFolders) return;
        backupFolderMove = backgroundWork.Start(() => Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            return backups.StorageLocations.Recover(lifetime.Token);
        }, lifetime.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        settingsWrite = backupFolderMove;
    }

    private void DrawBackupRecovery()
    {
        if (backups.StorageLocations.Error is not { } error) return;
        ImGui.TextWrapped(error);
        PadPlan(6);
        ImGui.BeginDisabled(!CanMoveBackupFolders);
        if (DrawReviewButton("Retry backup recovery", new Vector2(-1, 30 * Scale))) RetryBackupRecovery();
        ImGui.EndDisabled();
        if (DrawReviewButton("Open plugin settings folder", new Vector2(-1, 30 * Scale))) Run(() =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(backups.StorageLocations.ConfigDirectory) { UseShellExecute = true }));
        PadPlan(12);
    }
    private bool CanMoveBackupFolders => settingsWrite is null && backupFolderMove is null && backupInventory is null
        && stage is null && testing is null && activeReviewTest is null && !reloadPending && !LivePoseBusy
        && expressQueue is null && expressCommand is null && expressPreparation is null && modBatch is null
        && browserLoad is null && (diskWork is null || diskWork.IsCompleted)
        && (feedbackWrite is null || feedbackWrite.IsCompleted) && expressResultWrites.IsCompleted && expressReviewWrites.IsCompleted;

    private void DrawBackupFolderSetting(bool pmp)
    {
        var path = pmp ? backups.PmpDirectory : backups.ConversionsDirectory;
        PadPlan(8);
        using (fonts?.Small.Push())
        {
            ImGui.TextColored(Muted, "Storage folder");
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
            ImGui.TextUnformatted(backups.StorageLocations.Error is null ? path : "Unavailable until backup settings are recovered.");
            ImGui.PopTextWrapPos();
        }
        PadPlan(5);
        ImGui.PushID(pmp ? "pmp-location" : "animation-location");
        ImGui.BeginDisabled(!CanMoveBackupFolders || backupFolderPickerOpen || backups.StorageLocations.Error is not null);
        if (DrawReviewButton("Browse…", new Vector2(100, 28) * Scale))
            OpenBackupFolderPicker(pmp, path);
        ImGui.SameLine();
        var isDefault = string.Equals(path, backups.StorageLocations.Default(pmp), StringComparison.OrdinalIgnoreCase);
        ImGui.BeginDisabled(isDefault);
        if (DrawReviewButton("Use default", new Vector2(110, 28) * Scale)) Run(() => MoveBackupFolder(pmp, backups.StorageLocations.Default(pmp)));
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        ImGui.PopID();
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
            ImGui.TextColored(Muted, backupFolderMove is not null ? "Moving and verifying backups…"
                : "Existing backups move automatically. Choose an empty folder.");
            ImGui.PopTextWrapPos();
        }
    }

    private void MoveBackupFolder(bool pmp, string folder)
    {
        if (!CanMoveBackupFolders) throw new LalaTrainer.Core.UserNoticeException("Finish the current operation before changing backup folders.");
        var root = BackupModRoot();
        var token = lifetime.Token;
        backupFolderMove = backgroundWork.Start(() => Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            return backups.StorageLocations.Move(pmp, folder, root, token,
                () => framework.RunOnTick(BackupModRoot, cancellationToken: token).GetAwaiter().GetResult());
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        settingsWrite = backupFolderMove;
    }
}
