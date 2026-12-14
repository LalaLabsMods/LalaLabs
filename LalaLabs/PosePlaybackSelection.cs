using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class PosePlaybackSelection
{
    internal sealed record RequiredPose(int? Standing = null, int? Ground = null, FurniturePose? Furniture = null);
    internal static RequiredPose? Required(IEnumerable<string> targets)
    {
        var poses = targets.Where(key => ModScanner.Normalize(key).Contains("/animation/a",StringComparison.Ordinal))
            .Select(key =>
            {
                var path = ModScanner.Normalize(key);
                if (StandingPose.Find(path) is { } standing) return new RequiredPose(Standing:standing);
                if (FurniturePose.Find(path) is { } furniture) return new RequiredPose(Furniture:furniture);
                var file = Path.GetFileNameWithoutExtension(path);
                if (file == "jmn") return new RequiredPose(Ground:0);
                if (file.StartsWith("j_pose",StringComparison.Ordinal) && file.Length >= 8 && int.TryParse(file.AsSpan(6,2),out var ground))
                    return new RequiredPose(Ground:ground);
                return null;
            }).Distinct().ToArray();
        return poses is [{ } pose] ? pose : null;
    }
    internal static async Task<(int? Current, int? LastSeen)> Cycle(int? current, int target, int lastPose, bool replayEntry,
        Func<bool, Task<(int? Pose, bool Sent)>> advance, Func<int?, Task<int?>> wait)
    {
        var pending = replayEntry && current == target;
        var lastSeen = current;
        for (var steps = 0; steps <= lastPose && current.HasValue && (current != target || pending); steps++)
        {
            var next = await advance(pending).ConfigureAwait(false);
            current = next.Pose;
            lastSeen = current ?? lastSeen;
            if (!next.Sent) break;
            pending = false;
            current = await wait(current).ConfigureAwait(false);
            lastSeen = current ?? lastSeen;
        }
        return (current, lastSeen);
    }

    private static readonly Regex PosePath = new(@"^chara/human/c\d{4}/animation/a\d{4}/bt_common/emote/(?<pose>j_pose\d{2}|pose\d{2})_(?<phase>start|loop)\.pap$",
        RegexOptions.CultureInvariant);

    internal static bool NeedsEntryReplay(IEnumerable<string> targets) => targets.Any(key =>
        PosePath.Match(ModScanner.Normalize(key)) is { Success: true } match && match.Groups["phase"].Value == "start");

    internal static string? CompanionKey(string key)
    {
        key = ModScanner.Normalize(key);
        var match = PosePath.Match(key);
        if (!match.Success) return null;
        var phase = match.Groups["phase"];
        return key[..phase.Index] + (phase.Value == "start" ? "loop" : "start") + ".pap";
    }

    internal static AnimationCase[] RelatedAnimations(TestOption option, AnimationCase selected)
    {
        var companions = CompanionKeys(option, selected).ToHashSet(StringComparer.Ordinal);
        return new[] { selected }.Concat(option.Animations.Where(a => a != selected && !a.SafetyBlocked
            && a.DisabledLalafell is null && !a.ConversionSkipped && a.Gender == selected.Gender
            && a.TargetKeys.Any(key => companions.Contains(ModScanner.Normalize(key))))).ToArray();
    }

    internal static string[] CompanionKeys(TestOption option, AnimationCase selected) => selected.TargetKeys
        .Select(CompanionKey).OfType<string>().Distinct(StringComparer.Ordinal)
        .Where(key => !option.Animations.Any(a => (a.SafetyBlocked || a.DisabledLalafell is not null || a.ConversionSkipped)
            && a.TargetKeys.Any(target => ModScanner.Normalize(target) == key))).ToArray();
}
