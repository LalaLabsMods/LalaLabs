using LalaTrainer.Core;

namespace LalaLabs;

// A connected scope accepts only timeline IDs identified by the game's table
// for the selected PAP pair. A change in any unrelated slot still stops capture.
internal sealed class LivePoseTimelineSession
{
    private readonly (ushort Main, ushort Secondary) initial;
    private readonly HashSet<ushort> connected;
    private readonly HashSet<(ushort Main, ushort Secondary)> observed = [];
    internal IEnumerable<(ushort Main, ushort Secondary)> Timelines => observed;

    internal LivePoseTimelineSession((ushort Main, ushort Secondary) initial, IEnumerable<ushort> connected)
    {
        this.initial = initial;
        this.connected = connected.Where(id => id != 0).ToHashSet();
        if (initial.Main == 0 || this.connected.Count > 0
            && !this.connected.Contains(initial.Main) && !this.connected.Contains(initial.Secondary))
            throw new UserNoticeException("Start the selected startup or loop animation before capturing.");
        observed.Add(initial);
        // Read both stored LivePose entries from the beginning, including an
        // inactive part. Otherwise an old adjustment could escape reset checks.
        foreach (var main in this.connected.Contains(initial.Main) ? this.connected : [initial.Main])
        foreach (var secondary in this.connected.Contains(initial.Secondary) ? this.connected : [initial.Secondary])
            observed.Add((main, secondary));
    }

    internal bool Observe((ushort Main, ushort Secondary) current)
    {
        bool Slot(ushort original, ushort value) => connected.Contains(original)
            ? connected.Contains(value) : original == value;
        if (current.Main == 0 || !Slot(initial.Main, current.Main) || !Slot(initial.Secondary, current.Secondary)) return false;
        observed.Add(current);
        return true;
    }

    internal static ushort[] Resolve(IEnumerable<string> primary, IEnumerable<string> companion,
        IEnumerable<(ushort Id, string Key)> timelines)
    {
        static string? Key(string path)
        {
            path = ModScanner.Normalize(path);
            var index = path.IndexOf("/bt_common/", StringComparison.Ordinal);
            return index >= 0 && path.EndsWith(".pap", StringComparison.Ordinal) ? path[(index + 11)..^4] : null;
        }
        var first = primary.Select(Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var second = companion.Select(Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (first.Count != 1 || second.Count != 1 || first.Overlaps(second))
            throw new UserNoticeException("The connected animation timelines could not be identified safely.");
        var rows = timelines.Where(t => t.Id != 0).Select(t => (t.Id, Key: t.Key.Replace('\\', '/').Trim('/').ToLowerInvariant())).ToArray();
        if (!first.Concat(second).All(key => rows.Any(t => t.Key == key)))
            throw new UserNoticeException("The connected animation timelines could not be identified safely.");
        return rows.Where(t => first.Contains(t.Key) || second.Contains(t.Key)).Select(t => t.Id).Distinct().ToArray();
    }
}
