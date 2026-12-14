namespace LalaLabs;

internal sealed class BackgroundWork
{
    private readonly object gate = new();
    private readonly HashSet<Task> active = [];
    private bool closed;
    internal T Start<T>(Func<T> start) where T : Task
    {
        lock (gate)
        {
            if (closed) throw new OperationCanceledException("LalaLabs is unloading.");
            var task = start();
            active.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) active.Remove(done); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    internal Task Close()
    {
        lock (gate) { closed = true; return Task.WhenAll(active.ToArray()); }
    }
}
