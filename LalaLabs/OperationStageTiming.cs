using System.Diagnostics;

namespace LalaLabs;

internal static class OperationStageTiming
{
    internal static bool CanFinish(bool completed, bool visible, bool processingPage, long shown, long started, long now)
    {
        if (!completed) return false;
        if (!visible || !processingPage) return true;
        if (shown == 0) return false;
        // Only processing pages draw the splash which records Shown. Other
        // pages must not leave a completed disk operation waiting forever.
        var began = shown;
        return Stopwatch.GetElapsedTime(began,now).TotalSeconds >= 1;
    }
}
