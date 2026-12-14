using System.Security.Cryptography;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class ExpressStore
{
    // Small atomic index points at immutable per-mod records. All records are
    // durable before the index changes; a failed save leaves the old index valid.
    private sealed record CheckpointBlob(string Hash, long Length);
    private sealed record CheckpointIndex(ExpressQueue Queue, CheckpointBlob[] Mods, CheckpointBlob? Transaction);
    internal long CheckpointLimit { get; init; } = 256L * 1024 * 1024;
    private const long IndexLimit = 8L * 1024 * 1024;
    private const long QueueLimit = 256L * 1024 * 1024;
    private string CheckpointDirectory => Path.Combine(config, "express-checkpoints");

    private void SaveCheckpoint(ExpressQueue queue)
    {
        Directory.CreateDirectory(CheckpointDirectory);
        if (queue.Mods.Count > 10000) throw new IOException("The Express queue contains too many mods. Select fewer folders.");
        long budget = 0;
        var mods = queue.Mods.Select(mod =>
        {
            var blob = WriteBlob(mod);
            CheckBudget(ref budget, blob.Length);
            return blob;
        }).ToArray();
        var transaction = queue.Transaction is null ? null : WriteBlob(queue.Transaction);
        if (transaction is not null) CheckBudget(ref budget, transaction.Length);
        var header = new ExpressQueue { Version = 3, JournalId = queue.JournalId, PreviousJournalId = queue.PreviousJournalId,
            JournalSequence = queue.JournalSequence, Root = queue.Root, IncludeExisting = queue.IncludeExisting,
            Folders = queue.Folders, Focus = queue.Focus, PmpModCount = queue.PmpModCount };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new CheckpointIndex(header, mods, transaction), JsonData.Options);
        if (bytes.LongLength > IndexLimit) throw new IOException("The Express checkpoint index exceeds its size limit.");
        Storage.AtomicBytes(FilePath, bytes);
        // Old immutable records are removed only after publication. Interrupted
        // saves can leave harmless orphan records which the next save removes.
        var retained = mods.Select(m => m.Hash).Append(transaction?.Hash ?? "").ToHashSet(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(CheckpointDirectory, "*.json"))
            if (!retained.Contains(Path.GetFileNameWithoutExtension(path)))
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private CheckpointBlob WriteBlob<T>(T value)
    {
        var temporary = Path.Combine(CheckpointDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var bounded = new LimitedWriteStream(file, CheckpointLimit))
                    JsonSerializer.Serialize(bounded, value, SnapshotJson.Options);
                file.Flush(true);
                file.Position = 0;
                var hash = Convert.ToHexString(SHA256.HashData(file));
                var blob = new CheckpointBlob(hash, file.Length);
                file.Close();
                File.Move(temporary, Path.Combine(CheckpointDirectory, hash + ".json"), true);
                return blob;
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private ExpressQueue LoadCheckpoint()
    {
        using var stream = File.OpenRead(FilePath);
        if (stream.Length > CheckpointLimit) throw new IOException("The Express queue exceeds its size limit.");
        // Probe only the first property. Legacy queues have Version at the root;
        // new indexes have Queue and no large reviews in the index.
        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("Queue", out _))
            return document.Deserialize<ExpressQueue>(JsonData.Options) ?? throw new IOException("Invalid Express queue.");
        if (stream.Length > IndexLimit) throw new IOException("The Express checkpoint index exceeds its size limit.");
        var index = document.Deserialize<CheckpointIndex>(JsonData.Options) ?? throw new IOException("Invalid Express index.");
        var queue = index.Queue ?? throw new IOException("Missing Express header.");
        if (queue.Version != 3 || queue.Mods.Count != 0 || queue.Transaction is not null || index.Mods is null || index.Mods.Length > 10000)
            throw new IOException("Invalid Express checkpoint index.");
        long budget = 0;
        foreach (var blob in index.Mods) CheckBudget(ref budget, blob?.Length ?? -1);
        if (index.Transaction is not null) CheckBudget(ref budget, index.Transaction.Length);
        foreach (var blob in index.Mods) queue.Mods.Add(ReadBlob<ExpressMod>(blob));
        if (queue.Mods.Select(m => m.Mod.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != queue.Mods.Count)
            throw new IOException("Duplicate Express mod checkpoint.");
        queue.Transaction = index.Transaction is null ? null : ReadBlob<ExpressTransaction>(index.Transaction);
        return queue;
    }

    private static void CheckBudget(ref long used, long bytes)
    {
        if (bytes < 0 || bytes > QueueLimit - used)
            throw new IOException("The Express queue exceeds its recovery size limit. Select fewer mods or folders.");
        used += bytes;
    }

    private T ReadBlob<T>(CheckpointBlob blob)
    {
        if (blob is null || blob.Hash is not { Length: 64 } || !blob.Hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')
            || blob.Length < 0 || blob.Length > CheckpointLimit) throw new IOException("Invalid Express checkpoint reference.");
        using var file = File.OpenRead(Path.Combine(CheckpointDirectory, blob.Hash + ".json"));
        if (file.Length != blob.Length || Convert.ToHexString(SHA256.HashData(file)) != blob.Hash)
            throw new IOException("The Express checkpoint is incomplete or damaged.");
        file.Position = 0;
        return JsonSerializer.Deserialize<T>(file, JsonData.Options) ?? throw new IOException("Invalid Express checkpoint record.");
    }

    private sealed class LimitedWriteStream(Stream target, long limit) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (target.Position > limit - buffer.Length) throw new IOException("An Express mod checkpoint exceeds its size limit.");
            target.Write(buffer);
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => target.Length;
        public override long Position { get => target.Position; set => throw new NotSupportedException(); }
        public override void Flush() => target.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
