namespace LalaLabs;

internal enum TestPosture { Standing, GroundSit, ChairSit, Doze, Other }
internal sealed record EmoteControl(nint Id, string Path, float Time, float Duration, float Speed, int BindingIndex = -1, float Weight = 1);
internal sealed record EmoteStartSnapshot(TestPosture Posture, bool? CanUse, uint Timeline,
    EmoteControl[] Controls, bool Complete, long CapturedAt = 0, bool? PostureAllowed = null);
internal enum EmoteStartResult { Started, Refused, Inconclusive }

internal static class EmoteStartDetection
{
    internal static bool IsBypassRefusal(string sender, string message)
    {
        static bool Tagged(string text) => text.StartsWith("[Bypass Emote]", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("[BypassEmote]", StringComparison.OrdinalIgnoreCase);
        return (Tagged(sender) || Tagged(message))
            && (message.Contains("You cannot bypass this emote right now", StringComparison.OrdinalIgnoreCase)
                || message.Contains("base pose (pose 0)", StringComparison.OrdinalIgnoreCase)
                    && message.Contains("safe mode", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool Restricted(TestPosture posture) => posture is TestPosture.GroundSit or TestPosture.ChairSit or TestPosture.Doze;
    internal static bool? AllowsPosture(TestPosture posture, bool standing, bool groundSit, bool chairSit) => posture switch
    {
        TestPosture.Standing => standing,
        TestPosture.GroundSit => groundSit,
        TestPosture.ChairSit => chairSit,
        // There is no separate Dozing flag. A standing-only body emote has
        // no seated variant; other doze cases retain the uncertainty fallback.
        TestPosture.Doze when standing && !groundSit && !chairSit => false,
        _ => null,
    };
    internal static bool NeedsStanceExit(TestPosture current, TestPosture requested)
        => Restricted(current) && current != requested;
    private static string Normalize(string value) => value.Replace('\\','/');

    internal static EmoteStartResult Evaluate(EmoteStartSnapshot before, IReadOnlyList<(EmoteStartSnapshot State, double Seconds)> samples,
        IEnumerable<string> expected, bool unlocked)
    {
        var paths = expected.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Count == 0 || samples.Any(s => !double.IsFinite(s.Seconds) || s.Seconds < 0))
            return EmoteStartResult.Inconclusive;
        foreach (var (state, seconds) in samples)
        foreach (var control in state.Controls.Where(c => paths.Contains(Normalize(c.Path))))
        {
            var prior = before.Controls.FirstOrDefault(c => c.Id == control.Id && Normalize(c.Path).Equals(Normalize(control.Path), StringComparison.OrdinalIgnoreCase));
            if (prior is null && before.Complete) return EmoteStartResult.Started;
            if (prior is not null && float.IsFinite(control.Time) && float.IsFinite(prior.Time)
                && control.Time < prior.Time - .015f && float.IsFinite(prior.Duration) && prior.Duration > 0
                && float.IsFinite(prior.Speed) && prior.Speed >= 0 && seconds >= 0
                && prior.Time + seconds * prior.Speed < prior.Duration - .05)
                return EmoteStartResult.Started;
        }
        // Generic availability and sheet flags are not playback acknowledgements.
        // A complete observation window with the exact same seated controls and
        // timeline establishes that the request did not change playback. Never
        // leave a pose whose selected animation is already running.
        if (!unlocked || !Restricted(before.Posture) || !before.Complete || before.Controls.Length == 0
            || samples.Count < 3 || samples[^1].Seconds < 1.1 || before.Controls.Any(c => paths.Contains(Normalize(c.Path))))
            return EmoteStartResult.Inconclusive;
        var identities = before.Controls.Select(c => (c.Id, Path: Normalize(c.Path).ToLowerInvariant())).ToHashSet();
        return samples.All(s => s.State.Complete && s.State.Posture == before.Posture
            && s.State.Timeline == before.Timeline
            && identities.SetEquals(s.State.Controls.Select(c => (c.Id, Normalize(c.Path).ToLowerInvariant()))))
            ? EmoteStartResult.Refused : EmoteStartResult.Inconclusive;
    }
}
