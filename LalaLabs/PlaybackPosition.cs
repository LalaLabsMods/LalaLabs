namespace LalaLabs;

internal enum PlaybackClockIssue { None, Waiting, IncompleteObservation, MissingAnimation, UnknownBinding, AmbiguousControls, InvalidTiming, Interrupted, CharacterChanged, CollectionChanged, ReadFailure, SetupFailure, DurationMismatch }

internal static class PlaybackClockMessages
{
    internal static string RecordingFailure(PlaybackClockIssue issue,bool hadClock=false)
    {
        var reason=issue switch
        {
            PlaybackClockIssue.DurationMismatch=>"The playing animation's length does not match the selected dance.",
            PlaybackClockIssue.AmbiguousControls=>"More than one matching animation is playing, so its timing could not be identified.",
            PlaybackClockIssue.UnknownBinding=>"The main clip's timing could not be identified in this animation.",
            PlaybackClockIssue.InvalidTiming=>"The game returned unavailable or invalid playback timing.",
            PlaybackClockIssue.ReadFailure or PlaybackClockIssue.SetupFailure=>"The animation playback clock could not be read.",
            PlaybackClockIssue.IncompleteObservation=>"The animation timing check could not finish within its processing limit.",
            PlaybackClockIssue.MissingAnimation=>"The selected animation was not detected playing.",
            PlaybackClockIssue.CharacterChanged or PlaybackClockIssue.CollectionChanged=>"Your character or Penumbra collection changed during playback.",
            PlaybackClockIssue.Interrupted=>"Playback was interrupted before its timing could be confirmed.",
            _=>"The animation clock could not be confirmed."
        };
        return reason+(hadClock?" Recording stopped. Your markers are kept. Restart playback to continue.":" Early vocal marks were discarded. Restart playback to try again. Existing markers are kept.");
    }
}

internal sealed class PlaybackPosition
{
    internal sealed record Target(string Path, int BindingIndex);
    internal sealed record View(bool Visible, double? Time = null, double? Duration = null, double Speed = 0, double At = 0, bool Finished = false)
    {
        internal double? Position(double now) => Time is { } time && Duration is { } duration
            ? Math.Clamp((time + (Finished ? 0 : Math.Clamp(now - At, 0, .15) * Speed)) / duration, 0, 1) : null;
        internal string Tooltip(double now) => Position(now) is { } position && Duration is { } duration
            ? $"{Stamp(position * duration)} / {Stamp(duration)}" : "Animation playback position unavailable";
        private static string Stamp(double seconds)
        {
            var total = (long)Math.Floor(Math.Max(0, seconds) + .0001);
            return $"{total / 60:00}:{total % 60:00}";
        }
    }
    private readonly Target[] targets;
    private nint control;
    private double lastSeen, lastTime = double.NaN, duration = double.NaN, speed;
    private uint heldMain, heldSecondary;
    private uint? matchedMain;
    private bool hidden;
    private readonly double acquisitionSeconds;
    private readonly bool recoverAfterRedraw;
    private bool recovering;
    private double acquiringSince = double.NaN, acquiringTime = double.NaN;
    private nint acquiringControl;
    private View view = new(false);
    internal PlaybackPosition(Target[] targets, double acquisitionSeconds = 0,bool recoverAfterRedraw=false)
    {
        this.targets = targets.Select(t => t with { Path = Normalize(t.Path) }).ToArray();
        this.acquisitionSeconds = acquisitionSeconds;
        this.recoverAfterRedraw=recoverAfterRedraw;
    }
    internal View Current => Volatile.Read(ref view);
    internal bool Stopped => hidden;
    internal nint Control => control;
    internal PlaybackClockIssue Issue {get;private set;}=PlaybackClockIssue.Waiting;
    internal void Unavailable(PlaybackClockIssue issue){if(!hidden)Issue=issue;}
    internal bool HasTimedCandidate(EmoteControl[] controls)
        => controls.Where(c=>targets.Any(t=>t.BindingIndex>=0&&t.BindingIndex==c.BindingIndex
            &&t.Path.Equals(Normalize(c.Path),StringComparison.OrdinalIgnoreCase))).DistinctBy(c=>c.Id).ToArray()
            is [var candidate] && float.IsFinite(candidate.Time)&&float.IsFinite(candidate.Duration)&&candidate.Duration>0;
    internal bool CanSeek(double now) => !hidden && Current.Visible && !Current.Finished && control != 0
        && double.IsFinite(lastTime) && double.IsFinite(duration) && duration > .002 && speed > 0
        && now >= lastSeen && now - lastSeen <= .3;

    internal bool MatchesSeekControl(EmoteControl candidate, double now) => CanSeek(now) && candidate.Id == control
        && candidate.BindingIndex == 0 && targets.Any(t => t.BindingIndex == candidate.BindingIndex
            && t.Path.Equals(Normalize(candidate.Path), StringComparison.OrdinalIgnoreCase))
        && float.IsFinite(candidate.Duration) && Math.Abs(candidate.Duration - duration) < .0001
        && float.IsFinite(candidate.Speed) && candidate.Speed > 0 && Math.Abs(candidate.Speed - speed) < .0001 && float.IsFinite(candidate.Time)
        && candidate.Time >= 0 && candidate.Time <= candidate.Duration
        && SeekRetained(candidate.Time, candidate.Duration, speed, lastTime, now - lastSeen, .2);

    internal EmoteControl? SelectSeekControl(EmoteControl[] controls, bool complete, double now)
    {
        if (!complete) return null;
        var matches = controls.Where(c => MatchesSeekControl(c, now)).DistinctBy(c => c.Id).ToArray();
        if (matches is not [var target]) return null;
        // Auxiliary layers in this same PAP are not the selected body control.
        // A competing different body animation still invalidates the test.
        if (controls.Any(c => c.Id != target.Id && (
            Normalize(c.Path).Equals(Normalize(target.Path), StringComparison.OrdinalIgnoreCase) && c.BindingIndex == target.BindingIndex
            || c.Weight > .5f && !Idle(c) && !Normalize(c.Path).Equals(Normalize(target.Path), StringComparison.OrdinalIgnoreCase)))) return null;
        return target;
    }

    internal static bool SeekRetained(double actual, double duration, double speed, double requested, double elapsed, double tolerance = .4)
    {
        if (!double.IsFinite(actual) || !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(speed) || speed <= 0
            || !double.IsFinite(requested) || requested < 0 || requested >= duration || !double.IsFinite(elapsed) || elapsed < 0 || actual < 0 || actual > duration) return false;
        var expected = (requested + elapsed * speed) % duration;
        var difference = Math.Abs(actual - expected);
        return Math.Min(difference, duration - difference) <= tolerance;
    }

    internal bool SeekApplied(double now, nint identity, double time)
    {
        if (!CanSeek(now) || identity != control || !double.IsFinite(time) || time < 0 || time >= duration) return false;
        lastTime = time; lastSeen = now;
        Volatile.Write(ref view, new(true, time, duration, speed, now));
        return true;
    }
    private static string Normalize(string path)
    {
        // Penumbra can namespace a resource name with |collection| before its
        // actual game/file path. Collection ownership is checked by the caller.
        if (path.StartsWith('|') && path.LastIndexOf('|') is var split && split > 0) path = path[(split + 1)..];
        return path.Replace('\\', '/');
    }
    internal static bool Idle(EmoteControl c) => Normalize(c.Path).Contains("/idle", StringComparison.OrdinalIgnoreCase)
        || Normalize(c.Path).EndsWith("/normal.pap", StringComparison.OrdinalIgnoreCase);
    internal void Hide(PlaybackClockIssue issue=PlaybackClockIssue.Interrupted) { Issue=issue;hidden = true; Volatile.Write(ref view, new(false)); }
    private void PauseForRedraw()
    {
        if(!recovering){control=0;lastTime=double.NaN;acquiringSince=double.NaN;acquiringControl=0;recovering=true;}
        Issue=PlaybackClockIssue.IncompleteObservation;Volatile.Write(ref view,new(true));
    }

    internal void Observe(double now, EmoteControl[] controls, bool complete, bool interrupted, uint main, uint secondary)
    {
        if (hidden) return;
        if (interrupted) { Hide(); return; }
        var matches = controls.Where(c => targets.Any(t => t.Path.Equals(Normalize(c.Path), StringComparison.OrdinalIgnoreCase)
            && (t.BindingIndex < 0 || c.BindingIndex == t.BindingIndex))).DistinctBy(c => c.Id).ToArray();
        if (Current.Finished)
        {
            if (matches.Length > 0 || complete && (main != heldMain || secondary != heldSecondary || controls.Any(c => !Idle(c)))) Hide();
            return;
        }
        if (matches.Length == 0)
        {
            if (!Current.Visible) { Issue=complete?PlaybackClockIssue.MissingAnimation:PlaybackClockIssue.IncompleteObservation;acquiringSince = double.NaN; return; }
            var nearEnd = double.IsFinite(lastTime) && double.IsFinite(duration) && duration > 0
                && duration - lastTime <= Math.Min(.2, Math.Max(0, now - lastSeen) * speed + .02) && now - lastSeen <= .4;
            if (complete && nearEnd && controls.All(Idle))
            {
                heldMain = main; heldSecondary = secondary;
                Volatile.Write(ref view, new(true, duration, duration, 0, now, true));
            }
            else if (now - lastSeen > .45)
            {
                if(recoverAfterRedraw)
                {
                    if(complete&&controls.Any(c=>c.Weight>.5f&&!Idle(c)&&c.Path.Contains("/animation/a",StringComparison.OrdinalIgnoreCase)
                        &&!targets.Any(t=>t.Path.Equals(Normalize(c.Path),StringComparison.OrdinalIgnoreCase))))Hide();
                    else PauseForRedraw();
                }
                else Hide(PlaybackClockIssue.MissingAnimation);
            }
            return;
        }
        // A PAP match can confirm playback without identifying a unique main
        // clip. Keep a quiet unavailable track in that case; never guess a timer.
        var candidate = matches.Length == 1 && targets.Any(t => t.BindingIndex >= 0
            && t.BindingIndex == matches[0].BindingIndex && t.Path.Equals(Normalize(matches[0].Path), StringComparison.OrdinalIgnoreCase)) ? matches[0] : null;
        if(candidate is not null&&control!=0&&candidate.Id!=control)
        {
            if(!recoverAfterRedraw){Hide();return;}
            PauseForRedraw();
        }
        // Re-test may observe the previous instance fading out before the new
        // control (or its reset clock) settles. Do not interpret that startup
        // handoff as a manual interruption and permanently suppress the new bar.
        if ((!Current.Visible||recovering) && control == 0 && acquisitionSeconds > 0)
        {
            var identity = matches.Length == 1 ? matches[0].Id : 0;
            var time = candidate?.Time ?? double.NaN;
            if (!double.IsFinite(acquiringSince) || identity != acquiringControl
                || double.IsFinite(time) && double.IsFinite(acquiringTime) && time < acquiringTime - .02)
                acquiringSince = now;
            acquiringControl = identity; acquiringTime = time;
            if (now - acquiringSince < acquisitionSeconds) {Issue=PlaybackClockIssue.Waiting;return;}
        }
        if (matchedMain is { } previousMain && previousMain != main && controls.Any(c => c.Weight > .5f && !Idle(c)
            && c.Path.Contains("/animation/a", StringComparison.OrdinalIgnoreCase)
            && !targets.Any(t => t.Path.Equals(Normalize(c.Path), StringComparison.OrdinalIgnoreCase)))) { Hide(); return; }
        matchedMain = main;
        if (candidate is null) { Issue=matches.Length>1?PlaybackClockIssue.AmbiguousControls:PlaybackClockIssue.UnknownBinding;lastSeen = now; lastTime = double.NaN; Volatile.Write(ref view, new(true)); return; }
        var valid = float.IsFinite(candidate.Time) && float.IsFinite(candidate.Duration) && candidate.Duration > 0
            && float.IsFinite(candidate.Speed) && candidate.Speed >= 0 && candidate.Time >= 0 && candidate.Time <= candidate.Duration + .05;
        if (valid && double.IsFinite(lastTime) && candidate.Time < lastTime - .02)
        {
            var allowance = Math.Max(0, now - lastSeen) * Math.Max(0, speed) + .12;
            if (duration - lastTime > allowance || candidate.Time > allowance)
            {
                if(recoverAfterRedraw)PauseForRedraw();else Hide();
                return;
            }
        }
        control = candidate.Id;
        recovering=false;
        lastSeen = now;
        if (!valid) { Issue=PlaybackClockIssue.InvalidTiming;lastTime = double.NaN; Volatile.Write(ref view, new(true)); return; }
        Issue=PlaybackClockIssue.None;
        lastTime = candidate.Time; duration = candidate.Duration; speed = candidate.Speed;
        Volatile.Write(ref view, new(true, Math.Clamp(lastTime, 0, duration), duration, speed, now));
    }
}
