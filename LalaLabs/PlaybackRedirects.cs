using LalaTrainer.Core;

namespace LalaLabs;

internal static class PlaybackRedirects
{
    public static Dictionary<string, string> VerifyFiles(ModSession session, TestOption option, AnimationCase[] animations,
        CancellationToken token)
    {
        try
        {
            if (ModEntry.IsMissing(session.Directory)) throw new ModInstallMissingException();
            if (!DocumentsMatch(session.Directory, session.Documents.ToDictionary(document => document.Path,
                    document => document.DiskHash, StringComparer.OrdinalIgnoreCase), token))
                throw new IOException("The mod settings changed since analysis. Restore or rescan the mod before testing.");
            foreach (var document in session.Documents)
                ModScanner.ValidateRedirectFormat(document.Root, Path.GetFileName(document.Path));
            var verified=VerifyAnimations(session, option, animations, new(StringComparer.OrdinalIgnoreCase), token);
            foreach(var animation in animations.Where(a=>a.BoneFilter is not null))
            foreach(var key in animation.TargetKeys.Where(PapInspector.IsMovementTarget))
            {
                token.ThrowIfCancellationRequested();
                if(!verified.TryGetValue(key,out var path))continue;
                var info=PapInspector.InspectDiagnostic(File.ReadAllBytes(path),PapInspector.AnimationEditValueLimit,allowPredictivePadding:true);
                if(info.Motions.Any(m=>m.Codec!="hkaInterleavedUncompressedAnimation")
                    || info.Motions.Count!=info.PapAnimationCount || info.Motions.Count==0
                    || info.Status.StartsWith("Disk motion inspection unavailable:",StringComparison.Ordinal))
                    throw new IOException("Previously filtered compressed movement is unsafe to test. Use Reset bone filters or Restore Original Mod first.");
            }
            return verified;
        }
        catch (IOException ex) when (ex is not ModInstallMissingException && ModEntry.IsMissing(session.Directory))
        {
            throw new ModInstallMissingException();
        }
    }

    public static bool DocumentsMatch(string directory, Dictionary<string, string> expected, CancellationToken token) =>
        expected.Count > 0 && expected.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(ModScanner.RedirectDocuments(directory))
        && expected.All(entry => File.Exists(entry.Key) && (File.GetAttributes(entry.Key) & FileAttributes.ReparsePoint) == 0
            && HashFile(entry.Key, token) == entry.Value);

    public static Dictionary<string, string> VerifyAnimations(ModSession session, TestOption option, IEnumerable<AnimationCase> animations,
        Dictionary<string, string> hashes, CancellationToken token)
    {
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var animation in animations)
        {
            var files = Expected(session, option, [animation]);
            var prepared = animation.PapTrials?.Select(trial => trial.PreparedHash).ToHashSet(StringComparer.Ordinal);
            var actual = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (key, path) in files)
            {
                if (!hashes.TryGetValue(path, out var hash)) hashes[path] = hash = HashFile(path, token);
                actual.Add(hash);
                if (animation.PreparedTargetHashes is { } targets
                    && (!targets.TryGetValue(key, out var targetHash) || targetHash != hash))
                    throw new IOException("The animation file changed since analysis. Restore or rescan the mod before testing.");
                if (!expected.TryAdd(key, path) && !path.Equals(expected[key], StringComparison.OrdinalIgnoreCase))
                    throw new UserNoticeException("The selected option has conflicting Lalafell mappings.");
            }
            if (prepared is null || !actual.SetEquals(prepared))
                throw new IOException("The animation file changed since analysis. Restore or rescan the mod before testing.");
            if (animation.PreparedTargetHashes is { } recorded && recorded.Count != files.Count
                || animation.PreparedTargetHashes is null && actual.Count > 1)
                throw new IOException("The saved conversion cannot verify every animation file. Restore or rescan the mod before testing.");
        }
        return expected;
    }

    public static string HashFile(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024 * 1024) throw new IOException("The mod file exceeds the verification size limit.");
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[8192];
        int length;
        while ((length = stream.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer[..length]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static Dictionary<string, string> Expected(ModSession session, TestOption option, AnimationCase[] animations)
    {
        var mappings = ModScanner.Files(session, option);
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var animation in animations)
        {
            var keys = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet();
            var files = mappings.Where(pair => keys.Contains(ModScanner.Normalize(pair.Key))).ToArray();
            if (files.Length == 0) throw new UserNoticeException("A prepared animation mapping is missing. Scan the mod again.");
            foreach (var file in files)
            {
                var key = ModScanner.Normalize(file.Key);
                var path = SampleCollector.ResolveLocalPap(session.Directory, file.Value!.GetValue<string>());
                if (!expected.TryAdd(key, path) && !path.Equals(expected[key], StringComparison.OrdinalIgnoreCase))
                    throw new UserNoticeException("The selected option has conflicting Lalafell mappings.");
            }
        }
        return expected;
    }

    public static bool AllResolve(Dictionary<string, string> expected, Func<string, string> resolve)
    {
        foreach (var (gamePath, localPath) in expected)
        {
            var resolved = resolve(gamePath);
            if (!Path.IsPathFullyQualified(resolved) || !Path.GetFullPath(resolved).Equals(localPath, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }
}
