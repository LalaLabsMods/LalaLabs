namespace LalaTrainer.Core;

internal static class LinkedGenderPolicy
{
    internal static Dictionary<int, AnimationCase> RetrySources(TestOption option, IReadOnlyCollection<AnimationCase> primary)
    {
        var libraries = primary.Where(a => a.IsLipSync).SelectMany(a => a.TargetKeys
            .Select(key => (a.Gender, Library: Path.GetFileNameWithoutExtension(ModScanner.Normalize(key))))).ToHashSet();
        // A lip mode change prepares every supported face variant of the same
        // performance. Include those completed proposals when mirroring genders.
        return primary.Concat(option.Animations.Where(a => a.IsLipSync && a.Awaiting && !a.ConversionSkipped
            && a.PapTrials?.Any(t => t.Method is "LipSyncMouthOnly" or "LipSyncFullFace") == true
            && a.TargetKeys.Any(key => libraries.Contains((a.Gender, Path.GetFileNameWithoutExtension(ModScanner.Normalize(key)))))))
            .Where(a => a.VersionFamily != 0).GroupBy(a => a.VersionFamily).ToDictionary(g => g.Key, g => g.First());
    }

    internal static void Initialize(TestOption option, LalafellConversionSettings? settings, IReadOnlySet<int>? families = null)
    {
        if (settings is not { LinkVersions: true, Male: true, Female: true }) return;
        foreach (var group in option.Animations.Where(a => a.VersionFamily != 0 && a.Gender != LalafellGender.Shared
            && (families is null || families.Contains(a.VersionFamily))).GroupBy(a => a.VersionFamily))
        {
            if (group.Any(a => a.LinkedGender is not null || a.SafetyBlocked) || group.Select(a => a.Gender).Distinct().Count() != 2) continue;
            var eligible = group.All(CanLink);
            foreach (var a in group) a.LinkedGender = eligible;
        }
    }
    internal static bool CanLink(AnimationCase a) => a.Feedback == AnimationFeedback.NotTested && a.Attempt <= 1
        && (a.ReviewTestAttempt is null or <= 1) && !a.FaceUsesVanilla
        && !a.Status.StartsWith("LivePose", StringComparison.Ordinal)
        && a.BoneFilter is null && a.TailMovement is null && a.MutedAudio is null && a.AudioAdjustment is null && a.AttachedExpression is null && a.AddedVfx is not {Active:true}
        && a.LipSyncConversionType == 1
        && !a.LipSyncResumeAfterChat
        && a.DisabledLalafell is null && !a.ConversionSkipped && a.FaceAdjustment == 0
        && a.PapTrials?.Any(t => t.Method is "LivePose" or "LivePoseRotation" or "LipSyncFullFace" or "LipSyncMouthOnly") != true;

    internal static void ClearResolvedNotices(TestOption option, IEnumerable<AnimationCase> edited)
    {
        foreach (var animation in edited.Where(a => a.LinkedGender == false && a.Awaiting && a.Gender != LalafellGender.Shared))
        foreach (var member in option.Animations.Where(a => a.VersionFamily == animation.VersionFamily))
            if (member.LinkedGenderNotice is { } notice
                && (notice.StartsWith(animation.Gender + " version", StringComparison.OrdinalIgnoreCase)
                    || notice.Contains(" " + animation.Gender + " Lalafell", StringComparison.OrdinalIgnoreCase)))
                member.LinkedGenderNotice = null;
    }
    // Compare the actual repair route and its behavioural flags, not file hashes
    // or gender-specific source/target skeleton codes.
    internal static string Method(PapTrialReport t) =>
        $"{t.Method}|{t.DetectedProfile}|{t.BodyControlsExcluded}|{t.LegacyFaceCueRemoved}|{t.NativeIdleLoopMetadata}|{t.DefaultLalafellFace}|{t.OriginalFacialCuePreserved}";

    internal static bool SameMethod(IEnumerable<PapTrialReport>? expected, IEnumerable<PapTrialReport>? actual)
    {
        var methods = expected?.Select(Method).ToHashSet(StringComparer.Ordinal);
        return methods is { Count: > 0 } && actual is not null
            && methods.SetEquals(actual.Select(Method));
    }
}
