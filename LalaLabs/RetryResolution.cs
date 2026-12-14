using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class RetryResolution
{
    internal static Review RejectUnpreparedFaceRetry(Review current,Review proposed,int optionId,int[] ids)
    {
        var kept=ExpressStore.Copy(current);
        var staged=proposed.Session.Options.Single(o=>o.Id==optionId);
        foreach(var animation in kept.Session.Options.Single(o=>o.Id==optionId).Animations.Where(a=>ids.Contains(a.Id)))
        {
            var attempt=staged.Animations.Single(a=>a.Id==animation.Id);
            animation.FailedFaceMethods=animation.FailedFaceMethods.Concat(attempt.FailedFaceMethods).Distinct().ToList();
            animation.AlternativesExhausted=!FacialConversion.CanCycle(attempt);
        }
        return kept;
    }
    internal static bool Required(ReviewTest test) => !LalafellToggle.IsDisabled(test)
        && !test.PlaybackAnimations.Any(a=>a.Feedback==AnimationFeedback.NotTested)
        && test.Animations.Any(a => a.Feedback == AnimationFeedback.Failed && !a.ConversionSkipped)
        && (test.Animations.Any(a => a.AlternativesExhausted && !AutomaticConversion.CanRetryVerifiedBody(a))
            || test.RetryIds.Length == 0 && test.PlaybackAnimations.Length > 0);

    internal static int[] FailedIds(ReviewTest test) => test.Animations
        .Where(a => a.Feedback == AnimationFeedback.Failed && !a.ConversionSkipped).Select(a => a.Id).ToArray();

    // The options menu must also recover animations that cannot reach playback
    // or feedback. Limit it to the selected row, not the option's other versions.
    internal static int[] MenuIds(ReviewTest test) => test.Animations.Select(a => a.Id).Distinct().ToArray();

    internal static Conversion RevertAndPrepareRestart(Review current,ModEntry mod,Backups backups,int optionId,
        int[] ids,CancellationToken token,Func<byte[],DiagnosticPap,CancellationToken,byte[]?> sample,FacialConversion faces)
    {
        // Stage the restore and first conversion together. The caller commits
        // once, so the row returns ready for playback instead of another restart.
        var reverted=Revert(current,mod,backups,optionId,ids,restart:true,token);
        using var revertedWriter=reverted.Writer;
        return PrepareRestart(reverted.Review,optionId,ids,token,sample,faces);
    }

    internal static Conversion Revert(Review current, ModEntry mod, Backups backups, int optionId,
        int[] ids, bool restart, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!PlaybackRedirects.DocumentsMatch(current.Session.Directory, current.Session.Documents
                .ToDictionary(d => d.Path, d => d.DiskHash, StringComparer.OrdinalIgnoreCase), token))
            throw new IOException("The mod changed. Reopen it before reverting this animation.");
        var review = ExpressStore.Copy(current);
        var option = review.Session.Options.Single(o => o.Id == optionId);
        var files = ModScanner.Files(review.Session, option);
        var originals = backups.OriginalRedirects(mod, review).GetValueOrDefault(optionId);
        foreach (var animation in option.Animations.Where(a => ids.Contains(a.Id)).ToArray())
        {
            token.ThrowIfCancellationRequested();
            // Check the output before restoring its redirects. Do not overwrite outside edits.
            if (animation.PapTrials is { Count: > 0 })
                PlaybackRedirects.VerifyAnimations(review.Session, option, [animation], new(StringComparer.OrdinalIgnoreCase), token);
            var targets = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (originals is null)
            {
                // An untouched existing-support test may never have needed a JSON backup.
                // Generated outputs require that backup to establish what preceded them.
                if (animation.GeneratedKeys.Count > 0 || animation.PapTrials is { Count: > 0 } && !animation.ExistingTrial
                    || files.Any(pair => targets.Contains(ModScanner.Normalize(pair.Key))
                    && pair.Value?.ToString().Replace('\\', '/').StartsWith("lalatrainer-all-mods/", StringComparison.OrdinalIgnoreCase) == true))
                    throw new IOException("The original animation backup is unavailable. No changes were reverted.");
            }
            else
            {
                foreach (var key in files.Select(pair => pair.Key).Where(key => targets.Contains(ModScanner.Normalize(key))).ToArray())
                    files.Remove(key);
                foreach (var (key, path) in originals.Where(pair => targets.Contains(ModScanner.Normalize(pair.Key))))
                {
                    // Verify original assets still exist before committing the restore.
                    if (!File.Exists(SampleCollector.ResolveLocalPap(review.Session.Directory, path)))
                        throw new IOException("An original animation file is missing. No changes were reverted.");
                    files[key] = path;
                }
            }
            Reset(review, option, animation, restart);
        }
        var result=new Conversion(review, new AutomaticConversion(review.Session, token));
        ExpressionConversion.PruneUnusedLibraries(result,option);
        return result;
    }

    internal static void Reset(Review review, TestOption option, AnimationCase animation, bool restart)
    {
        var files = ModScanner.Files(review.Session, option);
        var targets = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = new AnimationCase
        {
            Id = animation.Id, Gender = animation.Gender, VersionFamily = animation.VersionFamily,
            LinkedGender = animation.LinkedGender,
            Destination = animation.Destination, Candidates = animation.Candidates,
            ExcludedSources = animation.ExcludedSources, PresentRaceCodes = animation.PresentRaceCodes,
            TargetKeys = animation.TargetKeys,
            ReviewTestAttempt = 0,
            HadExistingLala = files.Any(pair => targets.Contains(ModScanner.Normalize(pair.Key))),
            IsLipSync = animation.IsLipSync, LipSyncBodyTargets = animation.LipSyncBodyTargets,
            LipSyncConversionType = animation.LipSyncConversionType,
            LipSyncResumeAfterChat = animation.LipSyncResumeAfterChat,
            NaturalMouthOpening = animation.NaturalMouthOpening,
            ResidentLipUncompressed = animation.ResidentLipUncompressed,
            ResidentLipClip = animation.ResidentLipClip, LegacyLipSync = animation.LegacyLipSync,
            LipSyncDeferred = animation.IsLipSync && !restart,
            ConversionSkipped = !restart, RestartConversion = restart,
            Status = restart ? "Ready to restart conversion" : "Reverted and skipped",
            BlockReason = restart ? null : "UserSkipped",
        };
        option.Animations[option.Animations.IndexOf(animation)] = fresh;
        var history = review.History.Single(h => h.OptionId == option.Id);
        foreach (var attempt in history.Attempts) attempt.Sources.RemoveAll(s => s.AnimationId == animation.Id);
        history.Attempts.RemoveAll(attempt => attempt.Sources.Count == 0);
        var index = history.Animations.FindIndex(a => a.AnimationId == animation.Id);
        history.Animations[index] = new() { AnimationId = fresh.Id, Available = fresh.Candidates.Select(c => c.Race).ToList() };
    }

    internal static Conversion PrepareRestart(Review current, int optionId, int[] ids, CancellationToken token,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?> sample, FacialConversion faces)
    {
        var review = ExpressStore.Copy(current);
        var option = review.Session.Options.Single(o => o.Id == optionId);
        foreach (var skipped in option.Animations.Where(a => ids.Contains(a.Id) && a.ConversionSkipped).ToArray())
            Reset(review, option, skipped, restart: true);
        var result = new Conversion(review, new AutomaticConversion(review.Session, token, sample,faces.NativeGameFile), faces);
        try
        {
        foreach (var animation in option.Animations.Where(a => ids.Contains(a.Id) && a.RestartConversion)
            .OrderBy(a => a.Gender == review.Session.GenderSettings?.Default ? 0 : 1).ToArray())
        {
            animation.RestartConversion = false;
            result.PrepareInitialRow(option, animation, review.History.Single(h => h.OptionId == optionId), cycleLip: true);
        }
        FacialConversion.RouteLipTracks(result);
        return result;
        }
        catch {result.Writer.Dispose();throw;}
    }
}
