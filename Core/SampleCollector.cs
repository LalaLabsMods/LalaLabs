namespace LalaTrainer.Core;

public enum SampleCategory { Working, Broken }

public static class SampleCollector
{
    public static IReadOnlyList<string> Copy(Storage storage, ModSession session, TestOption option,
        AnimationCase? animation, SampleCategory category)
    {
        if (!Enum.IsDefined(category)) throw new ArgumentOutOfRangeException(nameof(category));
        if (!session.Started) throw new InvalidOperationException("Prepare a trial before collecting its PAP file.");
        var document = session.Documents[option.Document];
        if (ModScanner.Hash(File.ReadAllBytes(document.Path)) != document.DiskHash)
            throw new IOException("Mod JSON changed outside the trainer. The current sample cannot be identified reliably.");
        var files = ModScanner.Files(session, option);
        var selected = animation is null ? option.Animations.Where(a => a.Attempt > 0) : new[] { animation }.AsEnumerable();
        var samples = new List<(string Name, byte[] Bytes)>();
        foreach (var item in selected)
        {
            if (item.Attempt == 0) continue;
            var keys = item.TargetKeys.Select(ModScanner.Normalize).ToHashSet();
            var paths = files.Where(kv => ModScanner.Race(kv.Key) == "C1101" && keys.Contains(ModScanner.Normalize(kv.Key)))
                .Select(kv => kv.Value!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var localPath in paths)
            {
                var path = ResolveLocalPap(session.Directory, localPath);
                if (!seen.Add(path)) continue;
                var bytes = File.ReadAllBytes(path);
                var hash = ModScanner.Hash(bytes);
                var race = item.CandidateIndex >= 0 ? item.Candidates[item.CandidateIndex].Race : "C1101";
                samples.Add(($"mod-{session.ModId:D3}_opt-{option.Id:D2}_anim-{item.Id:D2}_trial-{item.Attempt:D2}_{race}_{hash[..16]}.pap", bytes));
            }
        }
        if (samples.Count == 0) throw new InvalidOperationException("No current C1101 PAP file exists for this selection. Prepare or test a conversion first.");
        var folder = Path.Combine(storage.DirectoryPath, category.ToString());
        Directory.CreateDirectory(folder);
        var copied = new List<string>();
        foreach (var sample in samples)
        {
            var destination = Path.Combine(folder, sample.Name);
            if (File.Exists(destination))
            {
                if (ModScanner.Hash(File.ReadAllBytes(destination)) == ModScanner.Hash(sample.Bytes))
                { copied.Add(destination); continue; }
                destination = Path.Combine(folder, Path.GetFileNameWithoutExtension(sample.Name) + "_" + Guid.NewGuid().ToString("N") + ".pap");
            }
            var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, sample.Bytes);
                File.Move(temporary, destination, false);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            copied.Add(destination);
        }
        return copied;
    }

    internal static string ResolveLocalPap(string root, string relative) => ResolveLocalAsset(root, relative, ".pap");
    internal static string ResolveLocalAvfx(string root, string relative) => ResolveLocalAsset(root, relative, ".avfx");
    internal static string ResolveLocalSummonSkeleton(string root, string relative) => ResolveLocalAsset(root, relative, ".sklb");
    internal static string ResolveLocalSummonModel(string root, string relative) => ResolveLocalAsset(root, relative, ".mdl");
    internal static string ResolveLocalTimeline(string root, string relative) => ResolveLocalAsset(root, relative, ".tmb");

    internal static string ResolveLocalAsset(string root, string relative, string extension)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Mod assets must remain inside the selected mod directory and use the expected file format.");
        var current = path;
        while (true)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked source files or directories cannot be collected.");
            if (current.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
            current = Path.GetDirectoryName(current)!;
        }
        return path;
    }
}
