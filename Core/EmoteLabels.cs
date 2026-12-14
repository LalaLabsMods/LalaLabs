namespace LalaTrainer.Core;

// UI-only lookup: names and commands never enter the anonymous export models.
public sealed class EmoteLabels
{
    private readonly Dictionary<string, HashSet<string>> labels = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string timelineKey, string name, string command)
    {
        var key = timelineKey.Replace('\\', '/').Trim('/');
        if (key.Length == 0) return;
        var label = command.Length > 0 ? $"{name} ({command})" : name;
        if (!labels.TryGetValue(key, out var entries)) labels[key] = entries = new(StringComparer.OrdinalIgnoreCase);
        entries.Add(label);
    }

    public string Describe(IEnumerable<string> gamePaths)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var gamePath in gamePaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = gamePath.Replace('\\', '/');
            if (!ModScanner.Pap(path)) continue;
            var withoutExtension = path[..^4];
            var start = withoutExtension.IndexOf("/bt_common/", StringComparison.OrdinalIgnoreCase);
            var key = start >= 0 ? withoutExtension[(start + "/bt_common/".Length)..] : "";
            // Also handles animation paths without the bt_common directory prefix.
            if (key.Length == 0)
                foreach (var prefix in new[] { "/emote/", "/emote_sp/" })
                {
                    start = withoutExtension.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                    if (start >= 0) { key = withoutExtension[(start + 1)..]; break; }
                }
            if (labels.TryGetValue(key, out var entries))
            {
                var phase = key.EndsWith("_start", StringComparison.OrdinalIgnoreCase) ? " [start]"
                    : key.EndsWith("_loop", StringComparison.OrdinalIgnoreCase) ? " [loop]" : "";
                foreach (var label in entries) found.Add(label + phase);
            }
            else unknown.Add(Path.GetFileName(path));
        }
        var result = found.Count > 0 ? string.Join("; ", found) : "Unidentified emote";
        if (unknown.Count > 0) result += " — " + string.Join(", ", unknown);
        return result;
    }
}
