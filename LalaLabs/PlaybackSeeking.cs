using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Playback.Control;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    internal string? SeekUnavailableReason
    {
        get
        {
            var session = Volatile.Read(ref positionSession);
            if (session is null) return "Start a test before seeking.";
            if (session.SeekReason is { } reason) return reason;
            if (session.State.Current.Finished) return "Re-test this animation before seeking.";
            if (!session.State.CanSeek(PositionClock)) return "Seeking requires a confirmed, actively playing body clip.";
            return null;
        }
    }

    internal Task SeekPosition(double fraction)
    {
        var session = Volatile.Read(ref positionSession);
        if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1 || session is null || SeekUnavailableReason is not null)
            throw new UserNoticeException("This animation cannot be seeked right now. Test it again first.");
        return framework.RunOnTick(() => ApplyPositionSeek(session, fraction), cancellationToken: session.Token);
    }

    private unsafe void ApplyPositionSeek(PositionSession session, double fraction)
    {
        if (!ReferenceEquals(session, Volatile.Read(ref positionSession)) || session.Token.IsCancellationRequested
            || session.Reader is null || session.SeekReason is not null || !session.State.CanSeek(PositionClock))
            throw new UserNoticeException("The test changed before the seek could be applied.");
        try
        {
            var player = RequirePlayer();
            if (player.Address != session.Actor || !penumbra.IsCurrent(player.Index))
                throw new UserNoticeException("Your character or collection changed. Test again before seeking.");
            var actor = (Character*)player.Address;
            if (actor->IsJumping() || session.Position is { } position && Vector3.DistanceSquared(position, objects.LocalPlayer!.Position) > .0001f)
            { session.State.Hide(); throw new UserNoticeException("The animation was interrupted. Test it again before seeking."); }
            var observed = DiagnosticRuntimeEvidence.ObserveBodyControls(player.Address, reader: session.Reader,milliseconds:3);
            var target = session.State.SelectSeekControl(observed.Controls, observed.Complete, PositionClock);
            if (target is null)
                throw new UserNoticeException("The active animation is ambiguous or changed. Seeking was not applied.");
            // Recheck immediately; the pointer must still belong to
            // this actor's expected body binding immediately before the update.
            var current = DiagnosticRuntimeEvidence.ObserveBodyControls(player.Address, reader: session.Reader,milliseconds:3);
            if (session.State.SelectSeekControl(current.Controls, current.Complete, PositionClock) is not { } final || final.Id != target.Id)
                throw new UserNoticeException("The animation changed while checking the seek. Nothing was applied.");
            var read = session.Reader;
            var binding = read.Pointer(target.Id, "hkaDefaultAnimationControl", "Binding");
            var control = (hkaAnimationControl*)target.Id;
            var field = read.Field(target.Id, "hkaDefaultAnimationControl", "LocalTime");
            if (binding == 0 || (nint)control->Binding.ptr != binding || (nint)(&control->LocalTime) != field)
                throw new UserNoticeException("The animation control changed. Seeking was not applied.");
            var seconds = (float)Math.Clamp(fraction * target.Duration, 0, Math.Max(0, target.Duration - .001f));
            // The guarded observation and this one-field update run together on
            // the framework thread. Playback speed and the timeline stay intact.
            control->LocalTime = seconds;
            if (Math.Abs(read.Float(field) - seconds) > .002f)
            {
                session.SeekReason = "The game did not accept seeking for this test.";
                throw new UserNoticeException(session.SeekReason);
            }
            if (!session.State.SeekApplied(PositionClock, target.Id, seconds))
            { session.State.Hide(); throw new UserNoticeException("The test changed while seeking. Test again."); }
            session.SeekExpected = seconds; session.SeekRequestedAt = PositionClock;
            session.LastPoll = 0;
            diagnosticTrace?.Request("Animation position selected", $"Seconds={seconds:F3}");
        }
        catch (UserNoticeException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
        { throw new UserNoticeException("The animation could not be verified for seeking. Test it again.", ex); }
    }
}
