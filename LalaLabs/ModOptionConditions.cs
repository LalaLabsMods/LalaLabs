using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class ModOptionConditions(ModSession session)
{
    private sealed record Group(JsonObject Node, string Name, string Type)
    {
        public bool IsMulti => Type is "Multi" or "Combining";
        public JsonNode? Condition => Node["Condition"];
        public IEnumerable<JsonObject> Options => new[] { Node["Options"], Node["DataContainers"] }
            .OfType<JsonArray>().SelectMany(options => options.OfType<JsonObject>());
    }

    private sealed record Choice(Group Group, JsonObject Node, string Name)
    {
        public string Label => $"{Group.Name} → {Name}";
    }

    private sealed record Rule(string Type, Choice? Choice, Rule[] Children);

    private const int SearchLimit = 4096;
    private readonly Dictionary<Guid, Choice> choices = ReadChoices(session);
    private readonly Dictionary<TestOption, string?> descriptions = [];

    public string? Describe(TestOption option)
    {
        if (descriptions.TryGetValue(option, out var description)) return description;
        if (Target(option) is { } target && HasCondition(target))
        {
            try { description = "Requires " + DescribeRule(Requirements(target)); }
            catch (InvalidDataException) { description = "Requires conditional settings in Penumbra"; }
        }
        descriptions[option] = description;
        return description;
    }

    public void Isolate(TestOption option, Dictionary<string, IReadOnlyList<string>> settings,
        IReadOnlyDictionary<string, (string[] Options, int Kind)> available, IEnumerable<string> targetPaths)
    {
        var paths = targetPaths.Select(ModScanner.Normalize).ToHashSet(StringComparer.Ordinal);
        var target = Target(option);
        foreach (var group in session.Options.Select(Target).OfType<Choice>().Select(choice => choice.Group)
                     .DistinctBy(group => group.Node))
        {
            if (group.Name == target?.Group.Name || !available.TryGetValue(group.Name, out var offered)) continue;
            var conflicting = group.Options.Where(node => new[] { node["Files"], node["FileSwaps"] }
                    .OfType<JsonObject>().Any(files => files.Any(pair => paths.Contains(ModScanner.Normalize(pair.Key)))))
                .Select(Name).ToHashSet(StringComparer.Ordinal);
            var selected = ReadSelection(group, settings, available);
            if (!selected.Any(conflicting.Contains)) continue;
            if (group.IsMulti) settings[group.Name] = selected.Where(name => !conflicting.Contains(name)).ToArray();
            else if (offered.Options.FirstOrDefault(name => !conflicting.Contains(name)) is { } alternative)
                settings[group.Name] = [alternative];
        }
    }

    public void Apply(TestOption option, Dictionary<string, IReadOnlyList<string>> settings,
        IReadOnlyDictionary<string, (string[] Options, int Kind)> available)
    {
        if (Target(option) is not { } target) return;
        if (string.IsNullOrWhiteSpace(target.Group.Name) || string.IsNullOrWhiteSpace(target.Name))
            throw new UserNoticeException("Select this option manually in Penumbra.");
        if (!available.TryGetValue(target.Group.Name, out var group) || !group.Options.Contains(target.Name, StringComparer.Ordinal))
            throw new UserNoticeException("Penumbra could not select this option. Test it manually.");
        if (group.Options.Count(name => name == target.Name) > 1)
            throw new UserNoticeException("More than one option has this name. Select the correct one in Penumbra and test it manually.");

        if (!HasCondition(target))
        {
            settings[target.Group.Name] = [target.Name];
            return;
        }

        Rule requirement;
        try
        {
            requirement = Requirements(target);
        }
        catch (InvalidDataException ex)
        {
            throw new UserNoticeException("Set this option’s prerequisites in Penumbra before testing manually.", ex);
        }
        var dependencies = ReferencedChoices(requirement).Distinct().ToArray();

        // Keep selected siblings that are referenced by the condition. Other siblings
        // can redirect the same animation and interfere with isolating the test option.
        var targetDependencies = dependencies.Where(choice => choice.Group == target.Group)
            .Select(choice => choice.Name).ToHashSet(StringComparer.Ordinal);
        var existing = ReadSelection(target.Group, settings, available);
        settings[target.Group.Name] = target.Group.IsMulti
            ? existing.Where(targetDependencies.Contains).Append(target.Name).Distinct(StringComparer.Ordinal).ToArray()
            : [target.Name];

        foreach (var choice in dependencies)
        {
            var owner = choice.Group;
            if (!available.TryGetValue(owner.Name, out var external) || !external.Options.Contains(choice.Name, StringComparer.Ordinal))
                throw new UserNoticeException($"Penumbra could not find the required setting {choice.Label}.");
            if (external.Options.Count(name => name == choice.Name) > 1)
                throw new UserNoticeException($"More than one option matches {choice.Label}. Check the settings in Penumbra and test manually.");
            if (!settings.ContainsKey(owner.Name)) settings[owner.Name] = ReadSelection(owner, settings, available);
        }

        var groups = dependencies.GroupBy(choice => choice.Group.Name, StringComparer.Ordinal).ToArray();
        var search = new Dictionary<string, IReadOnlyList<string>>(settings, StringComparer.Ordinal);
        Dictionary<string, IReadOnlyList<string>>? best = null;
        var bestCost = int.MaxValue;
        var ambiguous = false;
        var visited = 0;

        void Find(int index, int cost)
        {
            if (++visited > SearchLimit) throw new InvalidDataException("Too many prerequisite combinations.");
            if (cost > bestCost) return;
            if (index == groups.Length)
            {
                if (!Evaluate(requirement, search)) return;
                if (cost == bestCost) { ambiguous = true; return; }
                bestCost = cost;
                ambiguous = false;
                best = new(search, StringComparer.Ordinal);
                return;
            }

            var entries = groups[index];
            var owner = entries.First().Group;
            var old = settings[entries.Key];
            var keep = owner.Name == target.Group.Name ? target.Name : null;
            foreach (var selection in Alternatives(owner, available[owner.Name].Options, old, entries.Select(choice => choice.Name), keep))
            {
                search[owner.Name] = selection;
                var changes = owner.IsMulti ? old.Except(selection).Count() + selection.Except(old).Count()
                    : old.SequenceEqual(selection) ? 0 : 1;
                Find(index + 1, cost + changes);
            }
        }

        try
        {
            if (Evaluate(requirement, settings)) return;
            Find(0, 0);
        }
        catch (InvalidDataException ex)
        {
            throw new UserNoticeException("Choose the required settings in Penumbra, then press Test again.", ex);
        }
        if (best is null || ambiguous)
            throw new UserNoticeException($"Choose the required settings in Penumbra, then press Test again. {Describe(option)}.");
        foreach (var (name, selection) in best) settings[name] = selection;
    }

    internal static bool CanCombine(ModSession session, TestOption first, TestOption second)
    {
        var a = ReadTarget(session, first); var b = ReadTarget(session, second);
        return a is null || b is null || !ReferenceEquals(a.Group.Node, b.Group.Node)
            || ReferenceEquals(a.Node, b.Node) || a.Group.IsMulti;
    }

    internal void ApplyPreview(TestOption[] options, Dictionary<string, IReadOnlyList<string>> settings,
        IReadOnlyDictionary<string, (string[] Options, int Kind)> available, IEnumerable<string> targetPaths)
    {
        var paths = targetPaths.ToArray();
        foreach (var option in options) Isolate(option, settings, available, paths);
        foreach (var option in options) Apply(option, settings, available);
        foreach (var group in options.Select(Target).OfType<Choice>().Where(choice => choice.Group.IsMulti).GroupBy(choice => choice.Group.Node))
        {
            var owner = group.First().Group;
            settings[owner.Name] = ReadSelection(owner, settings, available).Concat(group.Select(choice => choice.Name))
                .Distinct(StringComparer.Ordinal).ToArray();
        }
        foreach (var option in options)
            if (Target(option) is { } target && (!ReadSelection(target.Group, settings, available).Contains(target.Name)
                || HasCondition(target) && !Evaluate(Requirements(target), settings)))
                throw new UserNoticeException("The lip sync and connected animation require conflicting options. Test the animation directly.");
    }

    private Choice? Target(TestOption option) => ReadTarget(session, option);
    private static Choice? ReadTarget(ModSession session, TestOption option)
    {
        if (option.NodePath.Length < 2 || option.NodePath[^2] is not ("Options" or "DataContainers")) return null;
        JsonNode? group = session.Documents[option.Document].Root;
        foreach (var segment in option.NodePath[..^2])
            group = group is JsonArray array ? array[int.Parse(segment)] : group?[segment];
        if (group is not JsonObject node) return null;
        var target = ModScanner.OptionNode(session, option);
        return new Choice(new Group(node, Name(node), StringValue(node["Type"])), target, Name(target));
    }

    private static Dictionary<Guid, Choice> ReadChoices(ModSession session)
    {
        var result = new Dictionary<Guid, Choice>();
        var duplicateIds = new HashSet<Guid>();
        foreach (var document in session.Documents)
        {
            var groups = document.Root["Groups"] is JsonArray combined ? combined.OfType<JsonObject>() : [document.Root];
            foreach (var node in groups)
            {
                var group = new Group(node, Name(node), StringValue(node["Type"]));
                foreach (var option in group.Options)
                    if (Guid.TryParse(StringValue(option["Id"]), out var id) && id != Guid.Empty
                        && !result.TryAdd(id, new Choice(group, option, Name(option)))) duplicateIds.Add(id);
            }
        }
        foreach (var duplicate in duplicateIds) result.Remove(duplicate);
        return result;
    }

    private static string StringValue(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    private static string Name(JsonObject node) => StringValue(node["Name"]);
    private static bool HasCondition(Choice choice) => choice.Group.Condition is not null || choice.Node["Condition"] is not null;

    private Rule Requirements(Choice choice)
    {
        var rules = new[] { choice.Group.Condition, choice.Node["Condition"] }.OfType<JsonNode>().Select(ReadRule).ToArray();
        return rules.Length == 1 ? rules[0] : new Rule("And", null, rules);
    }

    private Rule ReadRule(JsonNode node)
    {
        if (node is not JsonObject condition) throw new InvalidDataException("Invalid Penumbra condition.");
        var type = StringValue(condition["Type"]);
        return type switch
        {
            "Setting" when Guid.TryParse(StringValue(condition["Setting"]), out var id) && choices.TryGetValue(id, out var choice)
                => new Rule(type, choice, []),
            "True" or "False" => new Rule(type, null, []),
            "Not" when condition["Condition"] is { } child => new Rule(type, null, [ReadRule(child)]),
            "And" or "Or" when condition["Conditions"] is JsonArray children
                => new Rule(type, null, children.Select(child => ReadRule(child ?? throw new InvalidDataException("Empty condition."))).ToArray()),
            _ => throw new InvalidDataException("Unrecognized or missing Penumbra prerequisite."),
        };
    }

    private static IEnumerable<Choice> ReferencedChoices(Rule rule) => rule.Choice is { } choice
        ? [choice] : rule.Children.SelectMany(ReferencedChoices);

    // Penumbra's Setting condition checks the referenced option's selected index or bit.
    private static bool Evaluate(Rule rule, Dictionary<string, IReadOnlyList<string>> settings) => rule.Type switch
    {
        "True" => true,
        "False" => false,
        "And" => rule.Children.All(child => Evaluate(child, settings)),
        "Or" => rule.Children.Any(child => Evaluate(child, settings)),
        "Not" => !Evaluate(rule.Children[0], settings),
        _ => settings.TryGetValue(rule.Choice!.Group.Name, out var selected) && selected.Contains(rule.Choice.Name, StringComparer.Ordinal),
    };

    private static string DescribeRule(Rule rule) => rule.Type switch
    {
        "Setting" => rule.Choice!.Label,
        "Not" => $"excluding {DescribeRule(rule.Children[0])}",
        "And" or "Or" => $"({string.Join(rule.Type == "And" ? " and " : " or ", rule.Children.Select(DescribeRule))})",
        "False" => "an unavailable Penumbra setting",
        _ => "Penumbra settings",
    };

    private static IReadOnlyList<string> ReadSelection(Group group, Dictionary<string, IReadOnlyList<string>> settings,
        IReadOnlyDictionary<string, (string[] Options, int Kind)> available)
    {
        if (settings.TryGetValue(group.Name, out var selected)) return selected;
        if (!available.TryGetValue(group.Name, out var data) || data.Options.Length == 0) return [];
        var defaults = group.Node["DefaultSettings"] is JsonValue value && value.TryGetValue<ulong>(out var bits) ? bits : 0;
        if (!group.IsMulti) return [data.Options[(int)Math.Min(defaults, (ulong)data.Options.Length - 1)]];
        return data.Options.Where((_, index) => index < 64 && (defaults & (1UL << index)) != 0).ToArray();
    }

    private static IEnumerable<string[]> Alternatives(Group group, string[] available, IReadOnlyList<string> current,
        IEnumerable<string> referenced, string? keep)
    {
        if (!group.IsMulti)
        {
            foreach (var name in current.Concat(available).Distinct(StringComparer.Ordinal))
                if (keep is null || keep == name) yield return [name];
            yield break;
        }

        var toggles = referenced.Where(name => name != keep).Distinct(StringComparer.Ordinal).ToArray();
        if (toggles.Length > 12) throw new InvalidDataException("Too many prerequisite settings.");
        for (var mask = 0; mask < 1 << toggles.Length; mask++)
        {
            var selected = new HashSet<string>(current, StringComparer.Ordinal);
            for (var index = 0; index < toggles.Length; index++)
                if ((mask & (1 << index)) != 0 && !selected.Remove(toggles[index])) selected.Add(toggles[index]);
            yield return available.Where(selected.Contains).ToArray();
        }
    }
}
