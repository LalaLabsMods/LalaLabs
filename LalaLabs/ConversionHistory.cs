using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class ConversionHistory(string configDirectory, Backups backups)
{
    private readonly object gate = new();
    private readonly string path = Path.Combine(configDirectory, "conversion-history.json");
    private HashSet<string>? mods;
    private int count;
    private int initialCount;

    public int Count => Volatile.Read(ref count);

    public int Load(CancellationToken token)
    {
        lock (gate)
        {
            EnsureLoaded(token);
            return initialCount;
        }
    }

    public void Record(ModEntry mod)
    {
        lock (gate)
        {
            var known = EnsureLoaded(CancellationToken.None);
            var id = ModScanner.Identity(mod.Directory);
            if (!known.Add(id)) return;
            try { Save(known); }
            catch { known.Remove(id); throw; }
            Volatile.Write(ref count, known.Count);
        }
    }

    private HashSet<string> EnsureLoaded(CancellationToken token)
    {
        if (mods is not null) return mods;
        var saved = File.Exists(path) ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(path), JsonData.Options) ?? [] : [];
        var known = new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
        known.UnionWith(backups.SavedResults(token).Where(result => result.Status == SavedModStatus.Converted).Select(result => result.Id));
        token.ThrowIfCancellationRequested();
        if (known.Count > saved.Length) Save(known);
        mods = known;
        initialCount = known.Count;
        Volatile.Write(ref count, known.Count);
        return known;
    }

    private void Save(HashSet<string> known)
    {
        Directory.CreateDirectory(configDirectory);
        Storage.AtomicText(path, JsonSerializer.Serialize(known.Order(StringComparer.Ordinal), JsonData.Options));
    }
}
