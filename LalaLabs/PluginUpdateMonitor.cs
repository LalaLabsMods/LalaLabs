using System.Diagnostics;

namespace LalaLabs;

// Poll Dalamud's already-filtered update result. No repository requests, version
// channel selection or background writes belong in the drawing code.
internal sealed class PluginUpdateMonitor(Version installed, Func<Task<Version?>> check, bool enabled = true)
{
    private sealed record Result(Version? Version, bool Succeeded);
    private Task<Result>? pending;
    private long nextCheck;
    private static readonly long Interval = Stopwatch.Frequency * 60;
    internal Version? AvailableVersion { get; private set; }
    internal Task? PendingCheck => pending;

    internal void Poll(long now, CancellationToken token)
    {
        if (!enabled || token.IsCancellationRequested) return;
        if (pending is { } work)
        {
            if (!work.IsCompleted) return;
            var result = work.GetAwaiter().GetResult();
            pending = null;
            nextCheck = now + Interval;
            if (result.Succeeded) AvailableVersion = result.Version > installed ? result.Version : null;
            return;
        }
        if (now >= nextCheck) pending = CheckAsync(token);
    }

    private async Task<Result> CheckAsync(CancellationToken token)
    {
        try { return new(await check().WaitAsync(token).ConfigureAwait(false), true); }
        catch { return new(null, false); }
    }
}
