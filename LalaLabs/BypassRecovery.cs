namespace LalaLabs;

// One recovery belongs to one playback request, never to the saved fix/test count.
internal sealed class BypassRecovery
{
    private int attempted;

    internal async Task<bool> TryRecover(Func<Task<bool>> prepareIdle, Func<Task<bool>> retry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref attempted, 1) != 0) return false;
        if (!await prepareIdle().ConfigureAwait(false)) return false;
        token.ThrowIfCancellationRequested();
        return await retry().ConfigureAwait(false);
    }
}
