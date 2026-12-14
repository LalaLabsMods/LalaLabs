using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    private unsafe bool BypassHasActiveEmote(nint actor) => conditions[ConditionFlag.Emoting]
        || ((Character*)actor)->Mode == CharacterModes.EmoteLoop;

    private async Task<bool> PrepareBypassIdle(ModEntry mod, (nint Address, int Index) player,
        Action guard, CancellationToken token, PlaybackTrace trace)
    {
        var requested = await PlaybackTick(() =>
        {
            guard();
            if (conditions[ConditionFlag.Casting] || conditions[ConditionFlag.Mounted]) return false;
            if (!BypassHasActiveEmote(player.Address) && !EmoteStartDetection.Restricted(ReadTestPosture(player.Address)))
                return true;
            trace.Request("Bypass recovery jump requested");
            return RequestJump(player.Address);
        }, cancellationToken: token).ConfigureAwait(false);
        if (!requested) return false;

        async Task<bool> WaitForIdle()
        {
            var stable = 0;
            for (var i = 0; i < 35; i++)
            {
                var ready = await PlaybackTick(() =>
                {
                    guard();
                    return Landed(player.Address) && !BypassHasActiveEmote(player.Address)
                        && !conditions[ConditionFlag.Casting] && !conditions[ConditionFlag.Mounted];
                }, delay: TimeSpan.FromMilliseconds(100), cancellationToken: token).ConfigureAwait(false);
                stable = i >= 3 && ready ? stable + 1 : 0;
                if (stable >= 3) return true;
            }
            return false;
        }

        if (!await WaitForIdle().ConfigureAwait(false)) return false;
        var result = await TestPose(mod, 0, player, guard, token, EmoteController.PoseType.Idle, trace).ConfigureAwait(false);
        if (result.Length != 0 || !await WaitForIdle().ConfigureAwait(false)) return false;
        return await PlaybackTick(() =>
        {
            guard();
            var ready = ReadPoseIndex(player.Address, EmoteController.PoseType.Idle) == 0 && Landed(player.Address);
            trace.Request("Bypass recovery idle confirmation", ready ? "Pose 0 confirmed" : "Pose 0 unavailable");
            return ready;
        }, cancellationToken: token).ConfigureAwait(false);
    }
}
