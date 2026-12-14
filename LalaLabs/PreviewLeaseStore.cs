using System.Text.Json;
using System.Text;
using LalaTrainer.Core;

namespace LalaLabs;

// Records only our IPC ownership, never mappings, actor identities or credentials.
internal sealed class PreviewLeaseStore(string config)
{
    internal sealed record Lease(Guid Collection, string Mod, Guid Owner = default, bool InstalledExpression=false);
    private readonly object queueGate = new();
    private readonly string mutexName = "Local\\LalaLabs-preview-" + ModScanner.Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(config).ToLowerInvariant()));
    private Task tail = Task.CompletedTask;
    private Task<T> Queue<T>(Func<T> operation)
    {
        lock (queueGate)
        {
            var prior = tail;
            var task = Task.Run(async () =>
            {
                // Failed cleanup stays on disk and must be recoverable by a later
                // request, rather than permanently poisoning the ordered queue.
                try { await prior.ConfigureAwait(false); } catch { }
                using var mutex = new Mutex(false, mutexName);
                var held = false;
                try
                {
                    try { held = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
                    catch (AbandonedMutexException) { held = true; }
                    if (!held) throw new IOException("Preview ownership storage is busy. Try the test again.");
                    return operation();
                }
                finally { if (held) mutex.ReleaseMutex(); }
            });
            tail = task;
            return task;
        }
    }
    internal Task<Lease[]> LoadAsync() => Queue(Load);
    internal Task<Lease> BeginAsync(Guid collection, string mod, CancellationToken token,bool installedExpression=false)
        => Queue(() =>
        {
            token.ThrowIfCancellationRequested();
            var lease = new Lease(collection, mod, Guid.NewGuid(),installedExpression);
            Begin(lease);
            return lease;
        });
    internal Task CompleteAsync(Lease lease) => Queue(() => { Complete(lease); return true; });
    internal async Task RecoverAsync(Func<Lease, Task<bool>> remove)
    {
        foreach (var lease in await LoadAsync().ConfigureAwait(false))
        {
            if (!await remove(lease).ConfigureAwait(false)) return;
            await CompleteAsync(lease).ConfigureAwait(false);
        }
    }
    private string PathName => Path.Combine(config, "playback-preview-leases.json");
    internal Lease[] Load()
    {
        if (!File.Exists(PathName)) return [];
        using var stream = File.OpenRead(PathName);
        if (stream.Length > 1024 * 1024) throw new IOException("The preview cleanup record exceeds its limit.");
        var entries = JsonSerializer.Deserialize<Lease[]>(stream) ?? throw new IOException("Invalid preview cleanup record.");
        if (entries.Length > 256 || entries.Any(e => e is null || e.Collection == Guid.Empty || string.IsNullOrWhiteSpace(e.Mod)
            || e.Mod != System.IO.Path.GetFileName(e.Mod)||e.InstalledExpression&&!ExpressionPreviewMod.IsKey(e.Mod))) throw new IOException("Invalid preview cleanup ownership.");
        return entries.Distinct().ToArray();
    }
    private void Save(Lease[] leases)
    {
        Directory.CreateDirectory(config);
        Storage.AtomicText(PathName, JsonSerializer.Serialize(leases));
    }
    private void Begin(Lease lease)
    {
        if (lease.Collection == Guid.Empty || lease.Mod != System.IO.Path.GetFileName(lease.Mod) || string.IsNullOrWhiteSpace(lease.Mod)
            ||lease.InstalledExpression&&!ExpressionPreviewMod.IsKey(lease.Mod))
            throw new IOException("Invalid preview ownership.");
        var entries = Load().Where(l => l.Collection != lease.Collection || l.Mod != lease.Mod).Append(lease).ToArray();
        if (entries.Length > 256) throw new IOException("Too many pending preview cleanup records.");
        Save(entries);
    }
    private void Complete(Lease lease) => Save(Load().Where(l => l != lease).ToArray());
}
