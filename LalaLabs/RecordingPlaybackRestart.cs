namespace LalaLabs;

// Complete the old dance before changing preview settings/redrawing. Otherwise
// redraw can resume its audio before the explicit recording Play command.
internal static class RecordingPlaybackRestart
{
    internal static async Task<bool> Prepare(Func<Task<bool>> needsStop, Func<Task<bool>> stop,
        Func<Task<bool>> idle, Func<Task> wait, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var active = await needsStop().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!active) return true;
        if (!await stop().ConfigureAwait(false)) return false;
        var stable = 0;
        for (var attempt = 0; attempt < 35; attempt++)
        {
            token.ThrowIfCancellationRequested();
            await wait().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var ready = await idle().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Allow the jump action to begin, then require stable grounded idle.
            stable = attempt >= 3 && ready ? stable + 1 : 0;
            if (stable >= 2) return true;
        }
        return false;
    }
}
