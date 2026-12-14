namespace LalaLabs;

internal static class ModelReadiness
{
    internal static async Task Wait(Func<Task<bool>> probe, Func<Task> nextTick, CancellationToken token, int maximumProbes = 50)
    {
        for (var attempt=0;attempt<maximumProbes;attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (await probe().ConfigureAwait(false)) return;
            if (attempt+1 < maximumProbes) await nextTick().ConfigureAwait(false);
        }
        throw new LalaTrainer.Core.UserNoticeException("Your character's skeleton is still loading after redraw. Wait for it to appear, then press Test again.");
    }
}
