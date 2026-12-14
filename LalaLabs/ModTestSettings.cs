using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class ModOptionConditions
{
    internal sealed record ExtraValue(string Name, bool Selected, string? Locked);
    internal sealed record ExtraGroup(string Name, bool Multi, ExtraValue[] Values, string? Locked);
    private const string ProtectedReason = "Some settings can't be adjusted to allow our conversions and tests to run correctly.";
    private static readonly string[] ProtectedExtensions = [".pap", ".tmb", ".sklb", ".skp", ".phyb", ".eid"];

    private Group[] ExtraGroups() => session.Documents.SelectMany(d => d.Root["Groups"] is JsonArray groups
        ? groups.OfType<JsonObject>() : new[] { d.Root }).Where(n => n["Options"] is JsonArray || n["DataContainers"] is JsonArray)
        .Select(n => new Group(n, Name(n), StringValue(n["Type"]))).ToArray();

    private static bool ProtectedValue(JsonObject node) => new[] { node["Files"], node["FileSwaps"] }.OfType<JsonObject>()
        .Any(files => files.Any(p => ProtectedPath(p.Key) || p.Value is JsonValue v && v.TryGetValue<string>(out var path) && ProtectedPath(path)))
        || node["Manipulations"] is JsonArray { Count: > 0 };

    private static bool ProtectedPath(string path) => ProtectedExtensions
        .Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    internal ExtraGroup[] TestSettings(Dictionary<string, IReadOnlyList<string>> settings,
        IReadOnlyDictionary<string, (string[] Options, int Kind)> available)
    {
        var groups = ExtraGroups();
        var effective = new Dictionary<string, IReadOnlyList<string>>(settings, StringComparer.Ordinal);
        foreach (var group in groups)
            if (!effective.ContainsKey(group.Name)) effective[group.Name] = ReadSelection(group, settings, available);
        var protectedChoices = groups.SelectMany(g => g.Options.Where(ProtectedValue).Select(n => new Choice(g, n, Name(n)))).ToArray();
        var dependencies = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        var unknown = false;
        foreach (var choice in protectedChoices)
            try { foreach (var reference in ReferencedChoices(Requirements(choice))) dependencies.Add(reference.Node); }
            catch (InvalidDataException) { unknown = true; }
        return groups.Select(g =>
        {
            var nodes = g.Options.ToArray();
            var names = nodes.Select(Name).ToArray();
            string? locked = unknown ? "An animation prerequisite could not be verified. " + ProtectedReason
                : g.Type is not ("Single" or "Multi") ? "This option format is not supported here."
                : string.IsNullOrWhiteSpace(g.Name) || names.Any(string.IsNullOrWhiteSpace)
                    || groups.Count(other => other.Name == g.Name) != 1 || names.Distinct(StringComparer.Ordinal).Count() != names.Length
                    || !available.TryGetValue(g.Name, out var offered) || !offered.Options.SequenceEqual(names)
                    || offered.Kind != (g.IsMulti ? 1 : 0) ? "The mod settings changed or could not be identified unambiguously."
                : !g.IsMulti && nodes.Any(n => ProtectedValue(n) || dependencies.Contains(n)) ? ProtectedReason : null;
            var selection = ReadSelection(g, settings, available);
            var values = nodes.Select(n =>
            {
                var choice = new Choice(g, n, Name(n));
                var reason = locked ?? (ProtectedValue(n) || dependencies.Contains(n) ? ProtectedReason : null);
                if (reason is null)
                    try { if (!Evaluate(Requirements(choice), effective)) reason = "This option's prerequisites are not enabled."; }
                    catch (InvalidDataException) { reason = "This option's prerequisites could not be verified."; }
                return new ExtraValue(choice.Name, selection.Contains(choice.Name), reason);
            }).ToArray();
            return new ExtraGroup(g.Name, g.IsMulti, values, locked);
        }).ToArray();
    }

    internal void ApplyTestSettings(Dictionary<string, IReadOnlyList<string>> destination,
        IReadOnlyDictionary<string, (string[] Options, int Kind)> available,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>> edits)
    {
        // Validate against the actual test selections, after isolation and prerequisite
        // solving. Never let UI state bypass animation locks or resurrect stale values.
        var settings = destination.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var before = settings.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var groups = TestSettings(before, available);
        foreach (var (name, changes) in edits)
        {
            var matches = groups.Where(g => g.Name == name).ToArray();
            if (matches is not [{ Locked: null } group]) throw new UserNoticeException("Mod settings changed. Reopen Mod Settings before testing.");
            var selected = group.Values.Where(v => v.Selected).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var (value, enabled) in changes)
            {
                var item = group.Values.SingleOrDefault(v => v.Name == value);
                if (item is null || item.Locked is not null && item.Locked != "This option's prerequisites are not enabled.")
                    throw new UserNoticeException("A temporary mod setting is no longer available. Reopen Mod Settings.");
                if (!group.Multi && enabled) selected.Clear();
                if (enabled) selected.Add(value); else selected.Remove(value);
            }
            if (!group.Multi && selected.Count != 1) throw new UserNoticeException("Choose one value for this mod setting.");
            settings[name] = group.Values.Where(v => selected.Contains(v.Name)).Select(v => v.Name).ToArray();
        }
        var after = TestSettings(settings, available);
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        foreach (var value in groups[groupIndex].Values)
        {
            var group = groups[groupIndex];
            var next = after[groupIndex].Values.First(v => v.Name == value.Name);
            if ((value.Locked == ProtectedReason && (value.Selected != next.Selected || next.Locked != value.Locked))
                || edits.TryGetValue(group.Name, out var changed) && changed.GetValueOrDefault(value.Name) && next.Locked is not null)
                throw new UserNoticeException("Those settings would interfere with the animation's prerequisites.");
        }
        destination.Clear(); foreach (var p in settings) destination[p.Key] = p.Value;
    }

    internal IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>> CaptureTestSettings(
        Dictionary<string, IReadOnlyList<string>> settings, IReadOnlyDictionary<string, (string[] Options, int Kind)> available,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>> edits)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
        var groups = TestSettings(settings, available);
        foreach (var group in groups.Where(g => g.Locked is null))
        {
            var values = group.Values.Where(v => v.Locked is null && (group.Multi || v.Selected))
                .ToDictionary(v => v.Name, v => v.Selected, StringComparer.Ordinal);
            if (values.Count > 0) result[group.Name] = values;
        }
        foreach (var entry in edits)
        {
            var values = result.TryGetValue(entry.Key, out var prior) ? new Dictionary<string, bool>(prior) : new();
            var matching = groups.Where(g => g.Name == entry.Key).ToArray();
            if (matching is not [{ Locked: null } group]) throw new UserNoticeException("Mod settings changed. Reopen Mod Settings before testing.");
            var multi = group.Multi;
            if (!multi) values.Clear();
            foreach (var p in entry.Value) values[p.Key] = p.Value;
            result[entry.Key] = values;
        }
        return result;
    }
}
