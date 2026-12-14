using LalaTrainer.Core;

namespace LalaLabs;

internal enum ReviewStatusFilter { Working, Failed, Untested, Skipped }
internal enum ReviewTypeFilter { Emotes, IdlesPoses, WalkRun, Expressions, LipSyncs }

internal static class ReviewFilters
{
    internal static readonly ReviewStatusFilter[] AllStatuses = Enum.GetValues<ReviewStatusFilter>();
    internal static readonly ReviewTypeFilter[] AllTypes = Enum.GetValues<ReviewTypeFilter>();
    // All checked and all unchecked both mean unrestricted. Partial selections
    // count the exclusions, matching the click-to-hide interaction.
    internal static int ExclusionCount(int selected, int total) => selected == 0 || selected == total ? 0 : total - selected;

    internal static ReviewStatusFilter Status(ReviewTest test)
    {
        if (test.IsTested) return test.Failed ? ReviewStatusFilter.Failed : ReviewStatusFilter.Working;
        if (test.Animations.All(a => a.ConversionSkipped || a.DisabledLalafell is not null)) return ReviewStatusFilter.Skipped;
        return ReviewStatusFilter.Untested;
    }

    internal static ReviewTypeFilter Type(AnimationCase animation)
    {
        if (animation.IsLipSync) return ReviewTypeFilter.LipSyncs;
        if (FacialConversion.IsFace(animation)) return ReviewTypeFilter.Expressions;
        var paths = animation.TargetKeys.Select(ModScanner.Normalize).ToArray();
        if (paths.Length > 0 && paths.All(p => p.Contains("/animation/f", StringComparison.Ordinal))) return ReviewTypeFilter.Expressions;
        if (paths.Any(p => p.Contains("/resident/", StringComparison.Ordinal)
            && Path.GetFileNameWithoutExtension(p) is var file
            && (file.StartsWith("move_", StringComparison.Ordinal) || file.StartsWith("walk", StringComparison.Ordinal)
                || file.StartsWith("run", StringComparison.Ordinal)))) return ReviewTypeFilter.WalkRun;
        if (paths.Any(p => StandingPose.Find(p) is not null || FurniturePose.Find(p) is { SeatedCommand: null }
            || Path.GetFileNameWithoutExtension(p) is "idle" or "jmn"
            || Path.GetFileNameWithoutExtension(p).StartsWith("j_pose", StringComparison.Ordinal))) return ReviewTypeFilter.IdlesPoses;
        return ReviewTypeFilter.Emotes;
    }

    internal static bool Matches(ReviewTest test, IReadOnlySet<ReviewStatusFilter> statuses, IReadOnlySet<ReviewTypeFilter> types)
        => test.Animations.Length > 0 && (statuses.Count == 0 || statuses.Contains(Status(test)))
            && (types.Count == 0 || test.Animations.Any(a => types.Contains(Type(a))));
}
