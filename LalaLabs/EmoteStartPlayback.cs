using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using LalaTrainer.Runtime;

namespace LalaLabs;

internal sealed partial class Playback
{
    internal const string UnconfirmedEmoteNotice = "Emote may not have triggered correctly. You may need to be standing first.";
    private NativeRead? emoteStartReader;

    private async Task PrepareRecordingRestart(Action requireReady, CancellationToken token, PlaybackTrace trace)
    {
        var actor = await PlaybackTick(() => { token.ThrowIfCancellationRequested(); requireReady(); return RequirePlayer(); },
            cancellationToken: token).ConfigureAwait(false);
        void Guard()
        {
            token.ThrowIfCancellationRequested(); requireReady();
            if (RequirePlayer() != actor) throw new LalaTrainer.Core.UserNoticeException("Your character changed before recording. Press Play again.");
        }
        var ready = await RecordingPlaybackRestart.Prepare(
            () => PlaybackTick(() => { Guard(); return ReadTestPosture(actor.Address) == TestPosture.Standing && BypassHasActiveEmote(actor.Address); }, cancellationToken: token),
            () => PlaybackTick(() =>
            {
                Guard();
                if (conditions[ConditionFlag.Casting] || conditions[ConditionFlag.Mounted]) return false;
                trace.Request("Stopping the previous dance before recording redraw");
                return RequestJump(actor.Address);
            }, cancellationToken: token),
            () => PlaybackTick(() => { Guard(); return Landed(actor.Address) && !BypassHasActiveEmote(actor.Address); }, cancellationToken: token),
            () => Task.Delay(100,token), token).ConfigureAwait(false);
        if (!ready) throw new LalaTrainer.Core.UserNoticeException("Stop the current dance, then press Play again to start recording.");
    }

    private unsafe TestPosture ReadTestPosture(nint actor) => ((Character*)actor)->EmoteController.GetPosture() switch
    {
        EmoteController.Posture.Normal => TestPosture.Standing,
        EmoteController.Posture.SittingOnGround => TestPosture.GroundSit,
        EmoteController.Posture.SittingInChair => TestPosture.ChairSit,
        EmoteController.Posture.Dozing => TestPosture.Doze,
        _ => TestPosture.Other,
    };

    private unsafe EmoteStartSnapshot ObserveEmoteStart(nint actor, EmoteDisplay display, bool inspectControls = false)
    {
        var posture = ReadTestPosture(actor);
        var timeline = ((Character*)actor)->Timeline.TimelineSequencer.GetSlotTimeline(0);
        // Control snapshots are used only to decide whether a seated/dozing
        // request was refused. Standing tests never consume them, and walking
        // native listeners here can otherwise stall the emote-start frame.
        if (!inspectControls && !EmoteStartDetection.Restricted(posture))
            return new(posture, null, timeline, [], false, Stopwatch.GetTimestamp());
        var agent = AgentEmote.Instance();
        bool? canUse = agent != null && display.Emote is { } emote && emote.RowId <= ushort.MaxValue
            ? agent->CanUseEmote((ushort)emote.RowId) : null;
        bool? postureAllowed = null;
        if (display.Emote is { } row)
        {
            EmoteController.EmoteDetails details;
            if (EmoteController.TryGetEmoteDetails(row.RowId,&details))
                postureAllowed = EmoteStartDetection.AllowsPosture(posture,details.Standing,details.SittingOnGround,details.SittingInChair);
        }
        try
        {
            var observed = DiagnosticRuntimeEvidence.ObserveBodyControls(actor,
                reader: emoteStartReader ??= new NativeRead(), milliseconds: 2);
            return new(posture, canUse, timeline, observed.Controls, observed.Complete, Stopwatch.GetTimestamp(),postureAllowed);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return new(posture, canUse, timeline, [], false, Stopwatch.GetTimestamp(),postureAllowed); }
    }

    private async Task<EmoteStartResult> WaitForEmoteStart(EmoteStartSnapshot before, EmoteDisplay display,
        IReadOnlyDictionary<string,string> expected, Action guard, CancellationToken token, PlaybackTrace trace)
    {
        var targets = expected.Where(p => p.Key.Contains("/animation/a",StringComparison.OrdinalIgnoreCase)
            && !DozeLoopSelection.IsTransition(p.Key)).Select(p=>p.Value).ToArray();
        if (targets.Length == 0) targets = expected.Values.ToArray();
        var samples = new List<(EmoteStartSnapshot State,double Seconds)>();
        var began = Stopwatch.GetTimestamp();
        for (var index = 0; index < 12; index++)
        {
            var sample = await PlaybackTick(() =>
            {
                token.ThrowIfCancellationRequested(); guard();
                return (State: ObserveEmoteStart(RequirePlayer().Address,display,inspectControls:true),
                    Seconds: Stopwatch.GetElapsedTime(before.CapturedAt == 0 ? began : before.CapturedAt).TotalSeconds);
            }, delay: TimeSpan.FromMilliseconds(100), cancellationToken: token).ConfigureAwait(false);
            samples.Add(sample);
            if (EmoteStartDetection.Evaluate(before,samples,targets,false) == EmoteStartResult.Started)
            {
                trace.Request("Requested animation start confirmed", $"Observed after {sample.Seconds:F2}s");
                return EmoteStartResult.Started;
            }
        }
        var unlocked = await PlaybackTick(() => { guard(); return IsUnlocked(display); },cancellationToken:token).ConfigureAwait(false);
        var result = EmoteStartDetection.Evaluate(before,samples,targets,unlocked);
        var detail = $"{result}; posture={before.Posture}; allowed={before.PostureAllowed?.ToString() ?? "unknown"}; canUse={before.CanUse?.ToString() ?? "unknown"}; unlocked={unlocked}; baselineComplete={before.Complete}; completeSamples={samples.Count(s=>s.State.Complete)}/{samples.Count}";
        trace.Request("Emote start observation completed",detail);
        return result;
    }

    private unsafe bool Landed(nint actor) => ReadTestPosture(actor) == TestPosture.Standing && !((Character*)actor)->IsJumping();

    private async Task<bool> EnsureTestStance(TestPosture requested, Action guard, CancellationToken token, PlaybackTrace trace)
    {
        var needsExit = await PlaybackTick(() =>
        {
            token.ThrowIfCancellationRequested(); guard();
            var current = ReadTestPosture(RequirePlayer().Address);
            trace.Request("Required pose stance",$"Current={current}; requested={requested}");
            return EmoteStartDetection.NeedsStanceExit(current,requested);
        },cancellationToken:token).ConfigureAwait(false);
        return !needsExit || await ExitTestPosture(guard,token,trace).ConfigureAwait(false);
    }

    private async Task<bool> ExitTestPosture(Action guard, CancellationToken token, PlaybackTrace trace)
    {
        var requested = await PlaybackTick(() =>
        {
            token.ThrowIfCancellationRequested(); guard();
            var player = RequirePlayer();
            if (!EmoteStartDetection.Restricted(ReadTestPosture(player.Address)))
            { trace.Request("Posture exit skipped","Character no longer seated or dozing"); return false; }
            if (conditions[ConditionFlag.Casting] || conditions[ConditionFlag.Mounted])
            { trace.Request("Posture exit skipped","Character is casting or mounted"); return false; }
            trace.Request("Posture exit jump requested");
            var accepted = RequestJump(player.Address);
            trace.Request("Posture exit jump action result",accepted ? "Accepted" : "Refused by game");
            return accepted;
        },cancellationToken:token).ConfigureAwait(false);
        if (!requested) return await PlaybackTick(() => { guard(); return Landed(RequirePlayer().Address); },cancellationToken:token).ConfigureAwait(false);
        var stable = 0;
        for (var index = 0; index < 35; index++)
        {
            var ready = await PlaybackTick(() =>
            {
                token.ThrowIfCancellationRequested(); guard();
                return Landed(RequirePlayer().Address);
            },delay:TimeSpan.FromMilliseconds(100),cancellationToken:token).ConfigureAwait(false);
            // Let the jump action start and require stable grounded observations.
            stable = index >= 3 && ready ? stable + 1 : 0;
            if (stable >= 3) { trace.Request("Posture exit confirmed grounded"); return true; }
        }
        trace.Request("Posture exit not confirmed");
        return false;
    }
}
