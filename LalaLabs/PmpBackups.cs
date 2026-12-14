using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class PmpBackups
{
    internal static bool AllowedForRun(int modCount) => modCount is >= 1 and <= 10;
    private sealed record Source(string Name, string Path, long Length, DateTime Modified, byte[]? Original);

    internal static string Create(ModEntry mod, string folder, IReadOnlyDictionary<string, byte[]> originals,
        IReadOnlySet<string> generated, CancellationToken token, Action<int, int>? progress = null)
    {
        var root = Path.GetFullPath(mod.Directory);
        var output = Path.GetFullPath(folder);
        if (output.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || output.Equals(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("The PMP backup folder must be outside the mod.");
        RejectLink(root);
        var sources = new List<Source>();
        void Visit(string directory)
        {
            token.ThrowIfCancellationRequested();
            RejectLink(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                RejectLink(path);
                if (Directory.Exists(path)) { Visit(path); continue; }
                var name = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (generated.Contains(name)) continue;
                var info = new FileInfo(path);
                sources.Add(new(name, path, info.Length, info.LastWriteTimeUtc, originals.GetValueOrDefault(name)));
            }
        }
        Visit(root);
        sources.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        if (!sources.Any(source => source.Name.Equals("meta.json", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The mod metadata is missing; no PMP backup was created.");
        // Original JSON content gives the same identity before and after a LalaLabs edit.
        var manifest = new StringBuilder(ModScanner.Identity(root));
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            manifest.Append('\n').Append(source.Name).Append('\0');
            if (source.Original is not null || source.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                manifest.Append(Convert.ToHexString(SHA256.HashData(source.Original ?? File.ReadAllBytes(source.Path))));
            else manifest.Append(source.Length).Append(':').Append(source.Modified.Ticks);
        }
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())))[..16];
        var namePart = new string(mod.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (namePart.Length > 70) namePart = namePart[..70];
        if (namePart.Length == 0) namePart = "Mod";
        Directory.CreateDirectory(output);
        RejectLink(output);
        var destination = Path.Combine(output, $"{namePart}-{fingerprint}.pmp");
        // Display-name changes do not create a second copy of the same original
        // snapshot. The fingerprint already includes the installed folder identity.
        if(!File.Exists(destination))
            destination=Directory.EnumerateFiles(output,$"*-{fingerprint}.pmp",SearchOption.TopDirectoryOnly)
                .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()??destination;
        if (File.Exists(destination))
        {
            RejectLink(destination);
            using var existing = ZipFile.OpenRead(destination);
            var entries = existing.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            if (entries.Count != sources.Count || sources.Any(source => !entries.TryGetValue(source.Name, out var entry)
                || entry.Length != (source.Original?.LongLength ?? source.Length)))
                throw new IOException("The existing PMP backup is incomplete. Move it out of the backup folder and try again.");
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                using var archived = entries[source.Name].Open();
                using var input = source.Original is not null ? (Stream)new MemoryStream(source.Original)
                    : new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!Hash(archived, token).AsSpan().SequenceEqual(Hash(input, token)))
                    throw new IOException("The existing PMP backup contents do not match the original mod. Move it out of the backup folder and try again.");
            }
            return destination;
        }
        var temporary = Path.Combine(output, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var buffer = new byte[128 * 1024];
                    for (var index = 0; index < sources.Count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        var source = sources[index];
                        progress?.Invoke(index, sources.Count);
                        RejectLink(source.Path);
                        var info = new FileInfo(source.Path);
                        if (info.Length != source.Length || info.LastWriteTimeUtc != source.Modified)
                            throw new IOException("The mod changed while its PMP backup was being created. Try again.");
                        var entry = archive.CreateEntry(source.Name, CompressionLevel.Fastest);
                        using var target = entry.Open();
                        if (source.Original is not null) target.Write(source.Original);
                        else
                        {
                            using var input = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                            int read;
                            while ((read = input.Read(buffer)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                target.Write(buffer, 0, read);
                            }
                        }
                    }
                }
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            // Fail rather than publish a mixed snapshot if any source changed during compression.
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                RejectLink(source.Path);
                var info = new FileInfo(source.Path);
                if (info.Length != source.Length || info.LastWriteTimeUtc != source.Modified)
                    throw new IOException("The mod changed while its PMP backup was being created. Try again.");
            }
            var originalNames = sources.Select(source => source.Name).ToHashSet(StringComparer.Ordinal);
            sources.Clear();
            Visit(root);
            if (!originalNames.SetEquals(sources.Select(source => source.Name)))
                throw new IOException("Files were added or removed while the PMP backup was being created. Try again.");
            File.Move(temporary, destination, overwrite: false);
            progress?.Invoke(sources.Count, sources.Count);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked files and folders cannot be included in a PMP backup.");
    }

    private static byte[] Hash(Stream stream, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, read); }
        return hash.GetHashAndReset();
    }
}
