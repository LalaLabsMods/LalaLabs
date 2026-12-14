using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed class TailMovementEdit(ModEntry mod, Review original, ReviewTest test, EmoteDisplay emote,
        AnimationSkeletonEditor editor, BoneFilterConversion.TailSelection selection)
    {
        internal readonly ModEntry Mod = mod;
        internal Review Original = original;
        internal readonly ReviewTest Source = test;
        internal readonly EmoteDisplay Emote = emote;
        internal readonly AnimationSkeletonEditor Editor = editor;
        internal readonly BoneFilterConversion.TailSelection Selection = selection;
        internal TailMovementStyle Style = selection.Settings.Style;
        internal TailMotionMode Motion = selection.Settings.Motion;
        internal int Strength = selection.Settings.Strength;
        internal float Speed = selection.Settings.Speed;
        internal float Rotation = selection.Settings.Rotation;
        internal bool Preview, Restoring, CloseRecoveryRequested;
        internal TailMovementSettings? PreviewSettings;
        internal string? Error;
        internal TailMovementSettings Settings => new(Style, Strength, Speed, Motion, Rotation);
        internal ReviewTest Test(Review current)
        {
            var option = current.Session.Options.Single(o => o.Id == Source.Option.Id);
            return new(option, option.Animations.Where(a => Source.Animations.Any(old => old.Id == a.Id)).ToArray());
        }
    }
    private TailMovementEdit? tailMovementEdit;
    private void RequireTailMovementMembership(TailMovementSettings? settings)
    {
        if (settings is not null && TailMovementSettings.RequiresMembership(settings.Style) && !supporterMembership.Latest.Active)
            throw new UserNoticeException("This tail movement requires Ko-Fi membership.");
    }
    private string? TailMovementUnavailable(ReviewTest test)
        => modBatch is not null || expressQueue is not null ? "Open this mod in standard conversion to adjust tail movement."
        : test.PlaybackAnimations.Length == 0 || test.PlaybackAnimations.Any(a => !ExpressionConversion.IsBody(a)
            || a.SafetyBlocked || a.DisabledLalafell is not null || a.TargetKeys.Any(PapInspector.IsMovementTarget))
            ? "Select a prepared body emote or pose."
        : livePosePreviews.Exists ? "Finish or recover the current animation preview first." : null;

    private void OpenTailMovement(ReviewTest test, EmoteDisplay emote)
    {
        if (TailMovementUnavailable(test) is { } reason) throw new UserNoticeException(reason);
        RequirePenumbraReady(); EndTest();
        var current = review!; var mod = selected!;
        var rows = BoneFilterConversion.TailTargets(current, test);
        var scope = CaptureAnimationSkeletonEditor(rows.Select(r => current.Session.Options.Single(o => o.Id == r.Option)
            .Animations.Single(a => a.Id == r.Animation)), OperationToken);
        screen = Screen.Analyse;
        StartStage("Checking tail movement…", .2f, RunDisk(() => scope.Editor.InspectTail(current, test, OperationToken)), inspected =>
        {
            VerifyEditingScope(scope);
            if (playbackSettings.TailMovementDefaults is { } defaults)
            {
                try { defaults.Validate(); inspected = inspected with { Settings = defaults }; }
                catch (InvalidDataException ex) { log.Warning(ex, "Ignoring invalid saved tail movement defaults"); }
            }
            tailMovementEdit = new(mod, current, test, emote, scope, inspected); screen = Screen.Review;
        }, Screen.Review);
    }
    private void SaveTailMovementDefaults()
    {
        if (tailMovementEdit is not { } edit) return;
        var settings = edit.Settings;
        settings.Validate();
        playbackSettings.TailMovementDefaults = settings;
        SavePlaybackSettings();
        Notify("Tail movement defaults saved.", FontAwesomeIcon.CheckCircle);
    }
    private void PreviewTailMovement(bool restoreOriginal = false)
    {
        if (stage is not null || tailMovementEdit is not { } edit) return;
        var settings = restoreOriginal ? null : edit.Settings;
        RequireTailMovementMembership(settings);
        edit.Error = null; EndTest();
        if (livePosePreviews.Exists) RestoreTailMovementPreview(false, () => BuildTailMovementPreview(edit, settings));
        else BuildTailMovementPreview(edit, settings);
    }
    private void BuildTailMovementPreview(TailMovementEdit edit, TailMovementSettings? settings)
    {
        RequireTailMovementMembership(settings);
        RequirePenumbraReady(edit.Mod); VerifyEditingScope(edit.Editor); screen = Screen.Convert;
        StartStage(settings is null ? "Preparing original tail…" : "Preparing tail movement…", .3f, RunDisk(() =>
        {
            RequireTailMovementMembership(settings);
            var conversion = edit.Editor.Editor.ChangeTail(edit.Original, edit.Selection.Rows, settings, OperationToken);
            try
            {
                edit.Editor.References.VerifyFiles(OperationToken); edit.Editor.References.TrackSources(conversion.Writer);
                conversion.Writer.ValidateBeforeCommit(() => { RequireTailMovementMembership(settings); VerifyEditingScopeOnFramework(edit.Editor, OperationToken); });
                return conversion;
            }
            catch { conversion.Writer.Dispose(); throw; }
        }), conversion =>
        {
            StartStage("Applying temporary tail preview…", .65f, RunPrepared(conversion, () =>
            {
                RequireTailMovementMembership(settings);
                RequirePenumbraReady(edit.Mod); edit.Editor.References.VerifyFiles(OperationToken);
                backups.Prepare(edit.Mod, conversion, OperationToken);
                livePosePreviews.BeginEdited(edit.Mod, edit.Original, conversion.Review, edit.Selection.Rows, conversion.Writer.PreparedAssetPaths.ToArray());
                conversion.Writer.Write(() => { RequireTailMovementMembership(settings); RequirePenumbraReady(edit.Mod); });
                backups.SaveReview(edit.Mod, conversion.Review); return conversion.Review;
            }, writes: true), result =>
            {
                review = result; edit.Preview = true; edit.PreviewSettings = settings; edit.Restoring = settings is null; reviewSummary = null;
                StartStage("Reloading tail preview…", .9f, ReloadOnFramework(edit.Mod), _ =>
                {
                    screen = Screen.Review;
                    if (visible && !docked) Run(() => StartReviewTest(review!, edit.Test(review!), edit.Emote));
                }, Screen.Review);
            }, Screen.Review);
        }, Screen.Review);
    }
    private void RestoreTailMovementPreview(bool leave, Action? afterwards = null)
    {
        if (tailMovementEdit is not { } edit) return;
        EndTest(); screen = Screen.Convert;
        StartStage("Restoring the pre-preview animation…", .4f,
            RunDisk(() => livePosePreviews.RestoreOrLoadCurrent(backups, edit.Mod, OperationToken), writes: true), restored =>
        {
            review = restored.Review ?? throw new UserNoticeException("The preview could not be restored. Reopen the mod to recover it.");
            edit.Original = review; edit.Preview = false; edit.PreviewSettings = null; edit.Restoring = false; reviewSummary = null;
            StartStage("Reloading the animation…", .85f, ReloadOnFramework(edit.Mod), _ =>
            {
                screen = Screen.Review;
                if (leave) tailMovementEdit = null;
                else if (restored.Restored) afterwards?.Invoke();
                else { tailMovementEdit = null; Notify("No pending preview was found. The installed mod was left unchanged."); }
            }, Screen.Review);
        }, Screen.Review);
    }
    private void CancelTailMovement()
    {
        if (stage is not null || tailMovementEdit is null) return;
        EndTest();
        if (livePosePreviews.Exists) RestoreTailMovementPreview(true);
        else { tailMovementEdit = null; reviewSummary = null; }
    }
    private void KeepTailMovement()
    {
        if (stage is not null || tailMovementEdit is not { Preview: true } edit) return;
        RequireTailMovementMembership(edit.PreviewSettings);
        if (!edit.Restoring && edit.Settings != edit.PreviewSettings) throw new UserNoticeException("Preview the updated settings before keeping them.");
        EndTest(); screen = Screen.Convert;
        var previewSettings = edit.PreviewSettings;
        StartStage("Keeping tail movement…", .8f, RunDisk(() => { RequireTailMovementMembership(previewSettings); return livePosePreviews.Keep(backups); }, writes: true), kept =>
        {
            review = kept; tailMovementEdit = null; reviewSummary = null; screen = Screen.Review;
            Notify(edit.Restoring ? "Original tail restored." : "Tail movement saved.", FontAwesomeIcon.CheckCircle);
        }, Screen.Review);
    }
}
