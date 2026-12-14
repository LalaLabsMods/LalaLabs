using LalaTrainer.Core;

namespace LalaLabs;

// A collection-scoped lease for exactly the PAPs already verified by playback.
// Mandatory single-choice groups cannot always be isolated using settings alone.
internal sealed class PlaybackFilePreview(Func<Guid, Dictionary<string, string>, int> register, Func<Guid, int> remove)
{
    internal const int FilePriority = int.MaxValue;
    internal const int SettingsPriority = int.MaxValue - 1;
    private Guid? collection;

    internal static Dictionary<string, string> Paths(string directory, IReadOnlyDictionary<string, string> expected)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, path) in expected)
        {
            var target = ModScanner.Normalize(key);
            if (!target.StartsWith("chara/", StringComparison.Ordinal) || !target.EndsWith(".pap", StringComparison.Ordinal)
                || !Path.IsPathFullyQualified(path))
                throw new IOException("Only verified animation files can be used for an Express test preview.");
            var local = SampleCollector.ResolveLocalPap(directory, Path.GetRelativePath(directory, path));
            if (!result.TryAdd(target, local) && !string.Equals(result[target], local, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The selected animation has conflicting test redirects.");
        }
        if (result.Count == 0) throw new IOException("No verified animation files were selected for the Express preview.");
        return result;
    }

    internal void Apply(Guid targetCollection, Dictionary<string, string> paths)
    {
        Clear();
        // Retain ownership even if IPC throws after registering the preview.
        collection = targetCollection;
        var status = register(targetCollection, new(paths, StringComparer.Ordinal));
        if (status != 0) throw new IOException($"Penumbra could not prepare the animation preview (code {status}).");
    }

    internal void Clear()
    {
        if (collection is not { } owner) return;
        var status = remove(owner);
        if (status is not (0 or 1 or 2)) throw new IOException($"Penumbra could not clear the animation preview (code {status}).");
        collection = null;
    }
}
