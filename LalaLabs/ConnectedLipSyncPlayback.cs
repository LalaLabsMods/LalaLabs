using LalaTrainer.Core;

namespace LalaLabs;

internal static class ConnectedLipSyncPlayback
{
    internal sealed record Selection(TestOption Option, AnimationCase Animation);
    internal const string Hint = "Testing first connected animation, if lip sync is attached to multiple anims then suggested to test directly via the animation above.";

    internal static Selection Select(Review review, ReviewTest face, LalafellGender gender)
    {
        var targets = face.PlaybackAnimations.Where(a => a.IsLipSync).SelectMany(a => a.LipSyncBodyTargets ?? [])
            .Select(ModScanner.Normalize).ToHashSet(StringComparer.Ordinal);
        // A separate dance-only group may replace the same target paths. Prefer
        // the body supplied by this lip-sync option before shared body groups.
        foreach (var row in review.Rows.OrderBy(row => row.Option.Id == face.Option.Id ? 0 : 1))
            if (ExpressionConversion.IsBody(row.Animation) && ReviewTest.HasPlaybackMapping(row.Animation)
                && !ExpressionConversion.ReplacesLipSync(row.Animation)
                && LalafellVersions.Enabled(review.Session, row.Animation)
                && (row.Animation.Gender == LalafellGender.Shared || row.Animation.Gender == gender)
                && !row.Option.Animations.Any(a => a.ManualVocalTiming is not null && !a.ConversionSkipped
                    && a.LipSyncBodyTargets?.Intersect(row.Animation.TargetKeys).Any() == true
                    && !face.PlaybackAnimations.Any(f => f.TargetKeys.Any(k => a.TargetKeys.Any(own =>
                        Path.GetFileNameWithoutExtension(own) == Path.GetFileNameWithoutExtension(k)))))
                && row.Animation.TargetKeys.Any(key => targets.Contains(ModScanner.Normalize(key)))
                && ModOptionConditions.CanCombine(review.Session, face.Option, row.Option))
                return new(row.Option, row.Animation);
        throw new UserNoticeException("No connected animation is ready for this character. Test the matching animation above first.");
    }

    internal static Dictionary<string, string> Verify(ModSession session, TestOption faceOption, AnimationCase[] faces,
        Selection? body, CancellationToken token)
    {
        var expected = PlaybackRedirects.VerifyFiles(session, faceOption, faces, token);
        if (body is null) return expected;
        foreach (var entry in PlaybackRedirects.VerifyFiles(session, body.Option, [body.Animation], token))
            if (!expected.TryAdd(entry.Key, entry.Value) && !string.Equals(expected[entry.Key], entry.Value, StringComparison.OrdinalIgnoreCase))
                throw new UserNoticeException("The connected animation has conflicting preview mappings. Test it directly from its animation panel.");
        return expected;
    }
}
