using LalaTrainer.Core;

namespace LalaLabs;

// UI indexes belong to one review snapshot. Conversion continues to validate
// the current files independently before writing or playing an animation.
internal sealed class ReviewRelations
{
    private sealed class LipSyncLink(TestOption first)
    {
        internal readonly HashSet<int> Options = [first.Id];
        internal bool MultipleContainers;
        internal bool SameContainer(TestOption option) => first.Document == option.Document
            && first.NodePath.AsSpan(0, Math.Max(0, first.NodePath.Length - 1))
                .SequenceEqual(option.NodePath.AsSpan(0, Math.Max(0, option.NodePath.Length - 1)));
        internal void Add(TestOption option)
        {
            Options.Add(option.Id);
            MultipleContainers |= !SameContainer(option);
        }
    }
    private readonly Dictionary<string, LipSyncLink> lipSyncTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TestOption, HashSet<string>> papTargets = new(ReferenceEqualityComparer.Instance);
    private readonly Review review;
    internal bool HasVfx { get; }

    internal ReviewRelations(Review review)
    {
        this.review = review;
        foreach (var (option, animation) in review.Rows)
        {
            HasVfx |= animation.VfxDetected || animation.VfxScaleBaseline is { Count: > 0 } || animation.VfxPrivateSources is { Count: > 0 };
            if (!animation.IsLipSync || animation.LipSyncBodyTargets is not { } targets) continue;
            foreach (var target in targets)
            {
                if (!lipSyncTargets.TryGetValue(target, out var linked)) lipSyncTargets[target] = new(option);
                else linked.Add(option);
            }
        }
    }

    internal bool HasLinkedLipSync(ReviewTest test)
    {
        foreach (var body in test.Animations)
        foreach (var target in body.TargetKeys)
            if (lipSyncTargets.TryGetValue(target, out var linked)
                && (linked.Options.Contains(test.Option.Id) || linked.MultipleContainers || !linked.SameContainer(test.Option))) return true;
        return false;
    }

    internal bool CanDisable(ReviewTest test)
    {
        if (!papTargets.TryGetValue(test.Option, out var targets))
            papTargets[test.Option] = targets = LalafellToggle.PapTargets(review, test.Option);
        return LalafellToggle.CanDisable(test, targets);
    }
}
