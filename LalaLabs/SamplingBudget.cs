namespace LalaLabs;

// Native sampling still runs on the game thread, but no callback samples a whole song.
// Adapt the next slice from measured callback time, including native loading/cleanup.
internal sealed class SamplingBudget
{
    internal const int MaximumFrames = 32;
    internal const double TargetMilliseconds = 1.5;
    internal int FramesPerSlice { get; private set; } = 4;

    internal int NextCount(int remaining) => Math.Min(FramesPerSlice, remaining);

    internal void Observe(int completedFrames, TimeSpan elapsed)
    {
        if (completedFrames < 1 || !double.IsFinite(elapsed.TotalMilliseconds) || elapsed < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(completedFrames));
        // Shrink promptly when a slice is expensive; grow cautiously to avoid oscillation.
        if (elapsed.TotalMilliseconds > TargetMilliseconds)
            FramesPerSlice = Math.Max(1, Math.Min(FramesPerSlice / 2,
                (int)Math.Floor(completedFrames * TargetMilliseconds / elapsed.TotalMilliseconds)));
        else if (completedFrames == FramesPerSlice && elapsed.TotalMilliseconds < TargetMilliseconds * .65)
            FramesPerSlice = Math.Min(MaximumFrames, FramesPerSlice + 2);
    }
}
