using FFXIVClientStructs.FFXIV.Client.Game.Control;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    private async Task<string> TestSeatedEmote(ModEntry mod, FurniturePose furniture, EmoteDisplay display,
        IReadOnlyDictionary<string, string> expected, (nint Address, int Index) actor,
        Action guard, CancellationToken token, PlaybackTrace trace)
    {
        // EnsureTestStance has already exited an incompatible ground/bed stance.
        // Keep an existing chair pose; only a fresh chair entry needs a default.
        var currentPose = await PlaybackTick(() =>
        {
            guard();
            return ReadPoseIndex(actor.Address, EmoteController.PoseType.Sit);
        }, cancellationToken: token).ConfigureAwait(false);
        trace.Request("Seated emote chair preparation", $"Command={furniture.SeatedCommand}; currentPose={currentPose?.ToString() ?? "standing"}");
        var prepared = await TestPose(mod, furniture.EntryPose(currentPose), actor, guard, token,
            EmoteController.PoseType.Sit, trace).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(prepared)) return prepared;

        // The pose index can update before chair entry finishes. Wait for the
        // game's command-availability signal before sending the seated action.
        // This signal is only a readiness check; actual playback is checked below.
        var ready = false;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            ready = await PlaybackTick(() =>
            {
                guard();
                return ReadPoseIndex(actor.Address, EmoteController.PoseType.Sit) is not null
                    && ObserveEmoteStart(actor.Address, display).CanUse != false;
            }, delay: attempt == 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(100), cancellationToken: token).ConfigureAwait(false);
            if (ready) break;
            if (attempt == 0) trace.Request("Waiting for seated emote readiness", furniture.SeatedCommand);
        }
        if (!ready) trace.Request("Seated readiness inconclusive", "Chair entry will be rechecked before requesting the action; availability alone cannot reject a seated variant.");

        var before = await PlaybackTick(() =>
        {
            guard();
            if (ReadPoseIndex(actor.Address, EmoteController.PoseType.Sit) is null)
                throw new UserNoticeException("Chair sitting could not be confirmed. Sit down and test this animation again.");
            var observed = ObserveEmoteStart(actor.Address, display);
            trace.Request("Seated emote requested", furniture.SeatedCommand);
            if (!TrySendEmoteCommand(furniture.SeatedCommand!, trace))
                throw new UserNoticeException("The seated emote command could not be sent. Try again while sitting.");
            return observed;
        }, cancellationToken: token).ConfigureAwait(false);
        var result = await WaitForEmoteStart(before, display, expected, guard, token, trace).ConfigureAwait(false);
        // A chair-only target must never fall through to ordinary-emote recovery:
        // standing up would select the wrong variant of wave/clap/doze again.
        return result == EmoteStartResult.Started ? "Selected seated animation started. Check playback."
            : "The seated animation could not be confirmed. Remain sitting and try again.";
    }
}
