using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class SupportDiagnostics
{
    private readonly object gate = new();
    private string Index => Path.Combine(directory, "diagnostics", "failed-tests.json");
    private string Data => Path.Combine(directory, "diagnostics", "evidence");
    internal string Reports => Path.Combine(directory, "diagnostics", "reports");
    private const long MaximumEvidenceBytes = 128L * 1024 * 1024;
    private const int MaximumBlobBytes = 64 * 1024 * 1024;
    private sealed record Entry(string Id, string Identity, DateTimeOffset TestedUtc, bool Resolved,
        string RecordHash, long RecordBytes, string ReviewHash, long ReviewBytes);
    private sealed record Manifest(int Version, List<Entry> Entries);
    private sealed record Evidence(string Id, DateTimeOffset TestedUtc, ModEntry Mod, int Option, int Animation, JsonObject Character);
    private string Blob(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit)
        ? Path.Combine(Data, hash + ".json.gz") : throw new IOException("Invalid diagnostic evidence reference.");

    internal List<SupportFailure> Load()
    {
        lock (gate)
        {
            var manifest = ReadManifest(); var reviews = new Dictionary<string, Review>();
            return manifest.Entries.Select(entry =>
            {
                if (!reviews.TryGetValue(entry.ReviewHash, out var review))
                    reviews[entry.ReviewHash] = review = JsonSerializer.Deserialize<Review>(ReadBlob(entry.ReviewHash), JsonData.Options)!;
                var record = JsonSerializer.Deserialize<Evidence>(ReadBlob(entry.RecordHash), JsonData.Options)!;
                return new SupportFailure { Id = record.Id, TestedUtc = record.TestedUtc, Mod = record.Mod, Review = review,
                    Option = record.Option, Animation = record.Animation, Character = record.Character, Resolved = entry.Resolved };
            }).ToList();
        }
    }
    private byte[] ReadBlob(string hash)
    {
        using var input = File.OpenRead(Blob(hash)); using var zip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(); var buffer = new byte[64 * 1024]; int read;
        while ((read = zip.Read(buffer)) > 0)
        {
            if (output.Length + read > MaximumBlobBytes) throw new IOException("Diagnostic evidence exceeds its size limit.");
            output.Write(buffer, 0, read);
        }
        var bytes = output.ToArray();
        if (ModScanner.Hash(bytes) != hash) throw new IOException("Diagnostic evidence failed its integrity check.");
        return bytes;
    }
    private (string Hash, long Bytes) StoreBlob<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonData.Options);
        if (bytes.Length > MaximumBlobBytes) throw new IOException("This diagnostic record is too large to retain. Other diagnostic records are unchanged.");
        var hash = ModScanner.Hash(bytes); Directory.CreateDirectory(Data);
        if (!File.Exists(Blob(hash)))
        {
            using var output = new MemoryStream();
            using (var zip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(bytes);
            Storage.AtomicBytes(Blob(hash), output.ToArray());
        }
        return (hash, bytes.LongLength);
    }
    private Manifest ReadManifest()
    {
        if (!File.Exists(Index)) return new(2, []);
        using var stream = File.OpenRead(Index);
        int first; do { first = stream.ReadByte(); } while (first >= 0 && char.IsWhiteSpace((char)first));
        stream.Position = 0;
        if (first == '[')
        {
            // Stream legacy indexes one record at a time, including indexes above
            // the old read limit. Preserve the original until migration commits.
            var entries = new List<Entry>();
            var enumerator = JsonSerializer.DeserializeAsyncEnumerable<SupportFailure>(stream, JsonData.Options).GetAsyncEnumerator();
            try
            {
                while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                    if (enumerator.Current is { } record) { entries.Add(Store(record)); Trim(entries); }
            }
            finally { enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            var migrated = new Manifest(2, entries);
            stream.Dispose();
            File.Copy(Index, Index + ".legacy", overwrite: true);
            SaveManifest(migrated);
            return migrated;
        }
        if (stream.Length > 512 * 1024) throw new IOException("Invalid diagnostic evidence index.");
        var manifest = JsonSerializer.Deserialize<Manifest>(stream, JsonData.Options);
        if (manifest is not { Version: 2, Entries.Count: <= 200 }) throw new IOException("Unsupported diagnostic evidence index.");
        return manifest;
    }
    private Entry Store(SupportFailure record)
    {
        var review = StoreBlob(record.Review);
        var evidence = StoreBlob(new Evidence(record.Id, record.TestedUtc, record.Mod, record.Option, record.Animation, record.Character));
        return new(record.Id, Identity(record), record.TestedUtc, record.Resolved, evidence.Hash, evidence.Bytes, review.Hash, review.Bytes);
    }
    private static void Trim(List<Entry> entries)
    {
        entries.Sort((a, b) => b.TestedUtc.CompareTo(a.TestedUtc));
        long Size() => entries.Sum(e => e.RecordBytes) + entries.DistinctBy(e => e.ReviewHash).Sum(e => e.ReviewBytes);
        while (entries.Count > 200 || entries.Count > 1 && Size() > MaximumEvidenceBytes) entries.RemoveAt(entries.Count - 1);
        if (Size() > MaximumEvidenceBytes) throw new IOException("Diagnostic evidence exceeds its storage budget.");
    }
    private void SaveManifest(Manifest manifest)
    {
        Trim(manifest.Entries); Directory.CreateDirectory(Path.GetDirectoryName(Index)!);
        var json = JsonSerializer.Serialize(manifest, JsonData.Options);
        while (System.Text.Encoding.UTF8.GetByteCount(json) > 512 * 1024 && manifest.Entries.Count > 1)
        {
            manifest.Entries.RemoveAt(manifest.Entries.Count - 1);
            json = JsonSerializer.Serialize(manifest, JsonData.Options);
        }
        if (System.Text.Encoding.UTF8.GetByteCount(json) > 512 * 1024)
            throw new IOException("The diagnostic identity is too large to retain. Existing records are unchanged.");
        Storage.AtomicText(Index, json);
        var retained = manifest.Entries.SelectMany(e => new[] { e.RecordHash, e.ReviewHash }).ToHashSet(StringComparer.Ordinal);
        if (Directory.Exists(Data))
            foreach (var file in Directory.EnumerateFiles(Data, "*.json.gz"))
                if (!retained.Contains(Path.GetFileName(file)[..^8]))
                    try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    private static string Identity(SupportFailure item)
    {
        var option = item.Review.Session.Options.Single(o => o.Id == item.Option);
        var animation = option.Animations.Single(a => a.Id == item.Animation);
        return ModScanner.Identity(item.Mod.Directory) + "\n" + option.Label + "\n" + string.Join('/', option.NodePath)
            + "\n" + animation.Destination + "\n" + animation.Gender;
    }
    internal void Record(ModEntry mod, Review review, int option, int animation, JsonObject character, bool worked)
    {
        lock (gate)
        {
            var records = ReadManifest();
            var record = new SupportFailure { Mod = mod, Review = review, Option = option, Animation = animation, Character = character, Resolved = worked };
            var identity = Identity(record); var prior = records.Entries.FindIndex(e => e.Identity == identity);
            if (worked)
            {
                if (prior < 0) return;
                records.Entries[prior] = records.Entries[prior] with { Resolved = true };
            }
            else
            {
                var entry = Store(record);
                if (prior >= 0) records.Entries[prior] = entry; else records.Entries.Add(entry);
            }
            SaveManifest(records);
        }
    }
    internal void ImportSavedFailures(ModEntry mod, Review review)
    {
        lock (gate)
        {
            var known = ReadManifest().Entries.Select(e => e.Identity).ToHashSet(StringComparer.Ordinal);
            foreach (var (option, animation) in review.Rows.Where(row => row.Animation.Feedback == AnimationFeedback.Failed))
            {
                if (!known.Add(Identity(new SupportFailure { Mod = mod, Review = review, Option = option.Id, Animation = animation.Id }))) continue;
                if (IsPreparationUnavailable(option, animation))
                {
                    Record(mod, review, option.Id, animation.Id, PreparationEvidence(animation), false);
                    continue;
                }
                var safetyBlocked = animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true;
                Record(mod, review, option.Id, animation.Id, new JsonObject
                {
                    ["Unavailable"] = safetyBlocked ? "Playback was prevented by safety checks; no animation was started."
                        : "No character snapshot was recorded for this older saved failed test.",
                    ["Evidence"] = safetyBlocked ? "Saved validation events identify the failed stage, block reason and attempted repairs."
                        : "Saved animation feedback is Failed; exact playback timestamp is unavailable.",
                }, false);
            }
        }
    }

    internal List<SupportFailure> LoadPreparationFailures(ModEntry mod, Review current)
    {
        lock (gate)
        {
            // Explicit reporting is scoped to the chosen mod. Importing every
            // installed mod afterwards can evict this evidence from the bounded store.
            var frozen = ExpressStore.Copy(current);
            foreach (var (option, animation) in frozen.Rows.Where(row => IsPreparationUnavailable(row.Option, row.Animation)))
                Record(mod, frozen, option.Id, animation.Id, PreparationEvidence(animation), false);
            return Load().Where(item => !item.Resolved
                && item.Mod.Directory.Equals(mod.Directory, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }
}
