using LalaTrainer.Core;

namespace LalaLabs;

internal static class PreparationRecheck
{
    internal static bool Eligible(AnimationCase animation) => !animation.SafetyBlocked
        && animation.DisabledLalafell is null && !animation.ConversionSkipped && !animation.RestartConversion
        && !animation.Awaiting && !animation.Worked && !animation.Checked && animation.Feedback != AnimationFeedback.Worked
        && (animation.Feedback == AnimationFeedback.NotTested
            || animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true)
        && animation.ReviewTestAttempt.GetValueOrDefault() == 0
        && animation.PapTrials is not { Count: > 0 } && animation.GeneratedKeys.Count == 0
        && (animation.BlockReason is "NoReadablePap" or "NoEligibleSource" or "CandidatesExhausted" or "UnsupportedFaceRetarget"
            || animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true);

    internal static bool Due(AnimationCase animation, string? currentVersion = null) => Eligible(animation)
        && (!Version.TryParse(animation.LastPreparationVersion, out var previous)
            || Version.Parse(currentVersion ?? AutomaticConversion.PreparationVersion) > previous);

    internal static bool Needed(Review review) => review.Rows.Any(row => Due(row.Animation)
        && LalafellVersions.Enabled(review.Session, row.Animation));

    internal static Conversion Prepare(Review source, CancellationToken token,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?> sample, FacialConversion faces,
        Action<int, int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var review = ExpressStore.Copy(source);
        faces = faces.ForPreparation(token);
        var result = new Conversion(review, new AutomaticConversion(review.Session, token, sample, faces.NativeGameFile), faces);
        try
        {
            var pending = review.Rows.Where(row => Due(row.Animation) && LalafellVersions.Enabled(review.Session, row.Animation))
                .Select(row => (row.Option, row.Animation)).ToArray();
            for (var i = 0; i < pending.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(i, pending.Length);
                var (option, old) = pending[i];
                // These rows never had a prepared output. Their source redirects
                // are still intact; reset only their stale preparation history.
                RetryResolution.Reset(review, option, old, restart: true);
                var animation = option.Animations.Single(a => a.Id == old.Id);
                animation.RestartConversion = false;
                if (!faces.Prepare(result, option, animation))
                    result.Writer.Prepare(option, animation, review.History.Single(h => h.OptionId == option.Id), firstRound: true);
                if (animation.Awaiting) animation.Attempt = 1;
                progress?.Invoke(i + 1, pending.Length);
            }
            // Standalone preparations stay within their rows. Routing an entire
            // existing lip-sync family here could rewrite already tested bodies.
            faces.ClearPreparationCache();
            return result;
        }
        catch
        {
            result.Writer.Dispose();
            faces.ClearPreparationCache();
            throw;
        }
    }
}
