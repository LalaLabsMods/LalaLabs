using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class LalafellToggle
{
    internal static bool IsDisabled(ReviewTest test) => test.Animations.Any(animation => animation.DisabledLalafell is not null);

    // UI eligibility uses the verified review and mappings; file checks stay on the worker.
    internal static bool CanDisable(Review review, ReviewTest test)
        => CanDisable(test, PapTargets(review, test.Option));

    internal static HashSet<string> PapTargets(Review review, TestOption option) => ModScanner.Files(review.Session, option)
        .Where(pair => pair.Value is not null && pair.Value.ToString().EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
        .Select(pair => ModScanner.Normalize(pair.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static bool CanDisable(ReviewTest test, IReadOnlySet<string> targets)
    {
        return test.Animations.Any(animation =>
        {
            if (!ReviewTest.HasPlaybackMapping(animation) || animation.PapTrials is not { Count: > 0 }) return false;
            var keys = Keys(animation);
            return keys.Any(targets.Contains);
        });
    }

    private static HashSet<string> Keys(AnimationCase animation) => animation.Gender != LalafellGender.Shared
        ? animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : animation.TargetKeys
        .SelectMany(key => new[] { ModScanner.Normalize(ModScanner.LalaKey(key)), ModScanner.Normalize(ModScanner.LalaKey(key)).Replace("/c1101/", "/c1201/") })
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static Conversion Toggle(Review current, int optionId, int[] animationIds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var review = ExpressStore.Copy(current);
        BoneFilterConversion.RestoreUnfiltered(review);
        var option = review.Session.Options.Single(option => option.Id == optionId);
        var animations = option.Animations.Where(animation => animationIds.Contains(animation.Id)).ToArray();
        var test = new ReviewTest(option, animations);
        var writer = new AutomaticConversion(review.Session, token);
        try
        {
        var files = ModScanner.Files(review.Session, option);
        var restoring = IsDisabled(test);
        if (!restoring && !CanDisable(review, test)) throw new UserNoticeException("No valid Lalafell animation is available to disable.");
        if (!PlaybackRedirects.DocumentsMatch(review.Session.Directory, review.Session.Documents.ToDictionary(document => document.Path,
                document => document.DiskHash, StringComparer.OrdinalIgnoreCase), token))
            throw new IOException("The mod changed. Reopen it before changing Lalafell support.");
        foreach (var animation in animations)
        {
            token.ThrowIfCancellationRequested();
            if (restoring)
            {
                if (animation.DisabledLalafell is not { } saved) continue;
                foreach (var (key, path) in saved.Redirects)
                {
                    if (files.Any(pair => ModScanner.Normalize(pair.Key) == ModScanner.Normalize(key)))
                        throw new IOException("A Lalafell redirect was added after disabling this animation. Reopen the mod before restoring it.");
                    if (!saved.Hashes.TryGetValue(key, out var hash) || ModScanner.Hash(writer.ReadPreparedAsset(path)) != hash)
                        throw new IOException("The saved animation changed or is missing. Restore the original mod instead.");
                    files[key] = path;
                }
                animation.Awaiting = saved.Awaiting;
                animation.Feedback = saved.Feedback;
                animation.Worked = saved.Worked;
                animation.Checked = saved.Checked;
                animation.DisabledLalafell = null;
            }
            else
            {
                if (!ReviewTest.HasPlaybackMapping(animation) || animation.PapTrials is not { Count: > 0 }) continue;
                PlaybackRedirects.VerifyFiles(review.Session, option, [animation], token);
                var keys = Keys(animation);
                var redirects = files.Where(pair => keys.Contains(ModScanner.Normalize(pair.Key)))
                    .ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<string>());
                var hashes = redirects.ToDictionary(pair => pair.Key, pair => ModScanner.Hash(writer.ReadPreparedAsset(pair.Value)));
                animation.DisabledLalafell = new() { Redirects = redirects, Hashes = hashes, Awaiting = animation.Awaiting,
                    Feedback = animation.Feedback, Worked = animation.Worked, Checked = animation.Checked };
                foreach (var key in redirects.Keys) files.Remove(key);
                animation.Awaiting = animation.Worked = animation.Checked = false;
                animation.Feedback = AnimationFeedback.NotTested;
            }
        }
        return new(review, writer);
        }
        catch {writer.Dispose();throw;}
    }
}
