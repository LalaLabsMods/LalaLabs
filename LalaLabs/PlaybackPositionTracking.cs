using System.Diagnostics;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using LalaTrainer.Runtime;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    private sealed record PositionSetup(PlaybackPosition.Target[] Targets, NativeRead? Reader, string? SeekReason = null,PlaybackClockIssue Issue=PlaybackClockIssue.None);
    private sealed class PositionSession(PlaybackPosition state, nint actor, bool face, CancellationToken token, NativeRead? reader, string? seekReason,bool recording)
    {
        internal readonly PlaybackPosition State = state;
        internal readonly nint Actor = actor;
        internal readonly bool Face = face;
        internal readonly CancellationToken Token = token;
        internal readonly NativeRead? Reader = reader;
        internal string? SeekReason = seekReason;
        internal double? SeekExpected;
        internal double SeekRequestedAt;
        internal long LastPoll;
        internal Vector3? Position;
        internal readonly PlaybackProbeSchedule Schedule = new(retryWhileUnchanged:!recording);
        internal readonly Dictionary<nint,DiagnosticRuntimeEvidence.ControlProof> Controls = [];
        internal double LastFullScan = double.NegativeInfinity;
        internal int DiagnosticFailures;
    }
    private PositionSession? positionSession;
    private double recordingStartedAt = double.NaN;
    internal double? RecordingStartedAt => double.IsFinite(Volatile.Read(ref recordingStartedAt)) ? Volatile.Read(ref recordingStartedAt) : null;
    internal PlaybackPosition.View PositionView => Volatile.Read(ref positionSession)?.State.Current ?? new(false);
    internal void ClearPosition() { Volatile.Write(ref positionSession, null); Volatile.Write(ref recordingStartedAt, double.NaN); }
    internal static double PositionClock => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private static PositionSetup PreparePosition(IReadOnlyDictionary<string, string> expected, IEnumerable<string> requested,
        ModSession modSession, AnimationCase[] animations)
    {
        try
        {
            // Safety companions include entry/exit clips. They must not make the
            // bar appear before the animation actually selected for this test.
            var keys = requested.Select(ModScanner.Normalize).ToHashSet(StringComparer.Ordinal);
            var selected = expected.Where(p => keys.Contains(ModScanner.Normalize(p.Key))).ToDictionary(p => p.Key, p => p.Value);
            var reason = AnimationSeekPolicy.Reason(modSession, animations);
            var bodies = selected.Where(p => p.Key.Contains("/animation/a", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (bodies.Length != 1) reason ??= "Seeking requires one unambiguous body animation.";
            if (reason is null)
            {
                var file = bodies[0].Value;
                var length = new FileInfo(file).Length;
                reason = length is < 66 or > PapInspector.AnimationEditByteLimit ? "This animation is outside the seeking inspection limits."
                    : PapInspector.AnimationSeekTimelineReason(File.ReadAllBytes(file));
            }
            return new(PlaybackPositionTargets.Read(selected), new NativeRead(), reason);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new([], null,Issue:PlaybackClockIssue.SetupFailure); }
    }

    private void ArmPosition(PositionSetup setup, nint actor, CancellationToken token,bool recording=false)
    {
        token.ThrowIfCancellationRequested();
        var state=new PlaybackPosition(setup.Targets,acquisitionSeconds:.3,recoverAfterRedraw:!recording);
        if(setup.Issue!=PlaybackClockIssue.None)state.Unavailable(setup.Issue);
        Volatile.Write(ref positionSession, new(state, actor,
            !setup.Targets.Any(t => t.Path.Contains("/animation/a", StringComparison.OrdinalIgnoreCase)), token, setup.Reader, setup.SeekReason,recording));
    }

    internal unsafe void TickPosition()
    {
        var session = Volatile.Read(ref positionSession);
        if (session is null || session.State.Stopped || session.Reader is null) return;
        if (session.Token.IsCancellationRequested) { ClearPosition(); return; }
        var now = Stopwatch.GetTimestamp();
        if (session.LastPoll != 0 && Stopwatch.GetElapsedTime(session.LastPoll, now).TotalSeconds < .125) return;
        session.LastPoll = now;
        try
        {
            var player = RequirePlayerIdentity();
            if (player.Address != session.Actor) { session.State.Hide(PlaybackClockIssue.CharacterChanged); return; }
            var actor = (Character*)player.Address;
            var position = playerState.IsLoaded ? objects.LocalPlayer!.Position : Vector3.Zero;
            var moved = session.Position is { } previous && Vector3.DistanceSquared(previous, position) > .0001f;
            session.Position = position;
            var jumped = actor->IsJumping();
            if (moved || jumped) { session.State.Hide(); return; }
            var main=actor->Timeline.TimelineSequencer.GetSlotTimeline(0);
            var secondary=actor->Timeline.TimelineSequencer.GetSlotTimeline(1);
            var seconds=PositionClock;
            if(!session.Schedule.Due(seconds,main,secondary))return;
            if(!penumbra.IsCurrent(player.Index)){session.State.Hide(PlaybackClockIssue.CollectionChanged);return;}
            (EmoteControl[] Controls,bool Complete) controls;
            if(DiagnosticRuntimeEvidence.TryObserveKnownControls(player.Address,session.Face,session.Reader,session.Controls,out var known))
                controls=(known,true);
            else if(seconds-session.LastFullScan>=.5)
            {
                session.LastFullScan=seconds;session.Controls.Clear();
                controls=DiagnosticRuntimeEvidence.ObserveBodyControls(player.Address,allPartials:session.Face,reader:session.Reader,milliseconds:2,cache:session.Controls);
                if(!controls.Complete)session.Controls.Clear();
            }
            else controls=([],false);
            if (session.SeekExpected is { } sought)
            {
                var same = controls.Controls.FirstOrDefault(c => c.Id == session.State.Control);
                if (same is not null && !PlaybackPosition.SeekRetained(same.Time, same.Duration, same.Speed, sought, PositionClock - session.SeekRequestedAt))
                {
                    session.SeekReason = "The game did not retain the requested position. Seeking is disabled for this test.";
                    session.SeekExpected = null;
                    if (!session.State.SeekApplied(PositionClock, same.Id, same.Time)) { session.State.Hide(); return; }
                }
                if (same is not null || PositionClock - session.SeekRequestedAt > .5) session.SeekExpected = null;
            }
            session.State.Observe(PositionClock, controls.Controls, controls.Complete, moved || jumped,
                main,secondary);
            session.Schedule.Result(seconds,controls.Complete&&session.State.HasTimedCandidate(controls.Controls));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            session.Controls.Clear();session.Schedule.Result(PositionClock,false);session.State.Observe(PositionClock, [], false, false, 0, 0);
            session.State.Unavailable(PlaybackClockIssue.ReadFailure);
            if(DiagnosticsEnabled()&&session.DiagnosticFailures++<3)
                diagnosticTrace?.Request("Playback clock read failed",ex.GetType().Name);
        }
    }

    internal PlaybackClockIssue RecordingClockIssue(double expectedDuration)
    {
        var session=Volatile.Read(ref positionSession);var view=session?.State.Current;
        return view?.Duration is {} duration&&Math.Abs(duration-expectedDuration)>=.1
            ?PlaybackClockIssue.DurationMismatch:session?.State.Issue??PlaybackClockIssue.Waiting;
    }
    internal void RecordClockFailure(double expectedDuration)
    {
        if(!DiagnosticsEnabled())return;
        var session=Volatile.Read(ref positionSession);var view=session?.State.Current;
        diagnosticTrace?.Request("Recording clock unavailable",$"Reason={RecordingClockIssue(expectedDuration)}; ExpectedDuration={expectedDuration}; ObservedDuration={view?.Duration}; KnownControls={session?.Controls.Count??0}; DiscoverySuspended={session?.Schedule.Suspended}");
    }
}
