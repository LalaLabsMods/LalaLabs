using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class LivePoseConnections
{
    internal sealed record Choice(int Option, int Animation, string Label);

    internal static Choice[] Find(Review review, ReviewTest selected, bool includeLinked = false)
    {
        var counterparts = selected.PlaybackAnimations.SelectMany(a => a.TargetKeys).Select(Counterpart)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (counterparts.Count == 0) return [];
        var genders = selected.PlaybackAnimations.Select(a => a.Gender).ToHashSet();
        return review.Rows.Where(r => ExpressionConversion.IsBody(r.Animation)
                && ReviewTest.HasPlaybackMapping(r.Animation) && !r.Animation.SafetyBlocked && r.Animation.BlockReason is null
                && genders.Contains(r.Animation.Gender)
                && (includeLinked || !(review.Session.GenderSettings is { LinkVersions: true, Male: true, Female: true } && r.Animation.LinkedGender == true))
                && !(r.Option.Id == selected.Option.Id && selected.Animations.Any(a => a.Id == r.Animation.Id))
                && r.Animation.TargetKeys.Any(k => counterparts.Contains(k))
                && r.Animation.TargetKeys.All(k => counterparts.Contains(k))
                && ModOptionConditions.CanCombine(review.Session, selected.Option, r.Option))
            .Select(r => new Choice(r.Option.Id, r.Animation.Id, r.Option.Label)).ToArray();
    }

    internal static string? Counterpart(string key)
    {
        key = ModScanner.Normalize(key);
        if (!key.StartsWith("chara/human/c1101/",StringComparison.Ordinal)
            && !key.StartsWith("chara/human/c1201/",StringComparison.Ordinal)) return null;
        return PosePlaybackSelection.CompanionKey(key);
    }

    internal static ReviewTest Resolve(Review review, ReviewTest selected, Choice choice)
    {
        if (!Find(review, selected).Any(c => c.Option == choice.Option && c.Animation == choice.Animation))
            throw new UserNoticeException("The connected startup or loop is no longer ready. Reopen LivePose adjustments.");
        var option = review.Session.Options.Single(o => o.Id == choice.Option);
        return new(option, [option.Animations.Single(a => a.Id == choice.Animation)]);
    }

    internal static int Match(Review review, ReviewTest selected, Choice[] choices,
        IReadOnlyDictionary<string,string>? resolved = null)
    {
        if (choices.Length == 1) return 0;
        int Unique(IEnumerable<int> matches)
        {
            var indices = matches.Take(2).ToArray(); return indices.Length == 1 ? indices[0] : -1;
        }
        var same = Unique(Enumerable.Range(0,choices.Length).Where(i => choices[i].Option == selected.Option.Id));
        if (same >= 0) return same;
        var label = Variant(selected.Option.Label);
        if (label is not null)
        {
            var match = Unique(Enumerable.Range(0,choices.Length).Where(i => Variant(choices[i].Label) == label));
            if (match >= 0) return match;
        }
        if (resolved is not null)
        {
            var match = Unique(Enumerable.Range(0,choices.Length).Where(i =>
            {
                var test = Resolve(review,selected,choices[i]);
                var files = ModScanner.Files(review.Session,test.Option);
                return test.PlaybackAnimations.SelectMany(a=>a.TargetKeys).All(key => resolved.TryGetValue(key,out var path)
                    && files[key]?.GetValue<string>() is {} local
                    && Path.GetFullPath(Path.Combine(review.Session.Directory,local)).Equals(path,StringComparison.OrdinalIgnoreCase));
            }));
            if (match >= 0) return match;
        }
        return -1;
    }

    private static string? Variant(string label)
    {
        var parts = label.Split(" / ",2,StringSplitOptions.None);
        if (parts.Length != 2) return null;
        string Tokens(string text) => Regex.Replace(text.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
        var group = Tokens(parts[0]); var value = Tokens(parts[1]);
        if (group == "basic idle" || group == "startup" && value == "basic") return "basic";
        if (group == "full idle") return "full:" + value;
        if (group == "startup" && value.StartsWith("full ",StringComparison.Ordinal)) return "full:" + value[5..];
        // Exact option-value equality supports other clearly named pairs without
        // treating partial labels or similar bone counts as proof of a match.
        return value.Length > 0 ? "value:" + value : null;
    }
}
