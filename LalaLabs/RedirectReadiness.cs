using System.Diagnostics;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class RedirectReadiness
{
    internal const string UnavailableNotice = "Penumbra could not activate the selected animation. Check conflicting options or mods.";

    // The caller schedules probes on successive framework ticks. Already-ready
    // selections bypass this loop; there is no fixed delay on the normal path.
    internal static async Task<int> Wait(Func<Task<bool>> probe, CancellationToken token,
        int maximumProbes = 600, Func<bool>? expired = null)
    {
        var started = Stopwatch.GetTimestamp();
        expired ??= () => Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(10);
        for (var attempt = 1; attempt <= maximumProbes; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (await probe().ConfigureAwait(false)) return attempt;
            if (expired()) break;
        }
        throw new UserNoticeException(UnavailableNotice);
    }
}
