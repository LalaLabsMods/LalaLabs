namespace LalaTrainer.Core;

// One round owns its buffers and at most one private spill file. Cached repair
// results retain handles, never additional references to spilled byte arrays.
internal sealed class PreparedAssetStore : IDisposable
{
    internal const long DefaultMemoryLimit = 256L * 1024 * 1024;
    internal sealed class Payload(PreparedAssetStore owner, byte[]? memory, long offset, int length, string hash)
    {
        internal byte[]? Memory = memory;
        internal readonly long Offset = offset;
        internal int Length { get; } = length;
        internal string Hash { get; } = hash;
        internal byte[] Read() => owner.Read(this);
        // Internal inspection follows the old owned-buffer fast path. Editing
        // callers use Read(), which always returns their own array.
        internal byte[] Inspect() => owner.Read(this, copyMemory: false);
    }
    private readonly object gate = new();
    private readonly Dictionary<string, Payload> entries = new(StringComparer.Ordinal);
    private readonly CancellationToken token;
    private readonly long memoryLimit;
    private readonly string directory;
    private CancellationTokenRegistration cancellation;
    private FileStream? spill;
    private bool disposed;
    internal long MemoryBytes { get; private set; }
    internal long DiskBytes { get; private set; }
    internal string? SpillPath { get; private set; }

    internal PreparedAssetStore(CancellationToken token = default, long memoryLimit = DefaultMemoryLimit, string? directory = null)
    {
        if (memoryLimit < 0) throw new ArgumentOutOfRangeException(nameof(memoryLimit));
        this.token = token; this.memoryLimit = memoryLimit; this.directory = directory ?? Path.GetTempPath();
        // A cancellation registration must not keep an abandoned writer alive.
        var weak = new WeakReference<PreparedAssetStore>(this);
        cancellation = token.Register(() => { if (weak.TryGetTarget(out var store)) store.Dispose(); });
    }

    internal Payload Stage(byte[] bytes)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(disposed, this);
            var hash = ModScanner.Hash(bytes);
            if (entries.TryGetValue(hash, out var existing)) return existing;
            if (spill is null && bytes.Length <= memoryLimit - MemoryBytes)
            {
                var buffered = new Payload(this, bytes, 0, bytes.Length, hash);
                entries.Add(hash, buffered); MemoryBytes += bytes.Length;
                return buffered;
            }
            try
            {
                if (spill is null)
                {
                    Directory.CreateDirectory(directory);
                    SpillPath = Path.Combine(directory, "LalaLabs-prepared-" + Guid.NewGuid().ToString("N") + ".tmp");
                    spill = new FileStream(SpillPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
                        FileOptions.DeleteOnClose | FileOptions.RandomAccess);
                }
                spill.Position = spill.Length;
                var offset = spill.Position;
                spill.Write(bytes);
                token.ThrowIfCancellationRequested();
                var staged = new Payload(this, null, offset, bytes.Length, hash);
                entries.Add(hash, staged); DiskBytes += bytes.Length;
                return staged;
            }
            catch { Dispose(); throw; }
        }
    }

    private byte[] Read(Payload entry, bool copyMemory = true)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(disposed, this);
            var bytes = entry.Memory is { } memory ? copyMemory ? memory.ToArray() : memory : new byte[entry.Length];
            if (entry.Memory is null)
            {
                spill!.Position = entry.Offset;
                spill.ReadExactly(bytes);
            }
            if (ModScanner.Hash(bytes) != entry.Hash) throw new IOException("A staged conversion asset changed. Reopen the mod and try again.");
            return bytes;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            cancellation.Unregister();
            try { spill?.Dispose(); }
            finally
            {
                spill = null;
                foreach (var entry in entries.Values) entry.Memory = null;
                entries.Clear(); MemoryBytes = DiskBytes = 0;
            }
        }
    }
}
