namespace LalaLabs;

internal static class OwnerThreadCleanup
{
    internal static void Wait(Task cleanup, CancellationToken shutdown)
    {
        try { cleanup.WaitAsync(shutdown).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            // Cancelling the worker's wait must never cancel the native cleanup.
            _ = cleanup.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
