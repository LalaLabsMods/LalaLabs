using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LalaLabs;

internal sealed partial class SupportDiagnostics
{
    internal static JsonObject AnonymiseNames(JsonObject report, IEnumerable<string>? optionNames = null)
    {
        var copy = (JsonObject)report.DeepClone();
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var anonymousSettings = new Dictionary<string, JsonObject>();
        void Add(string? name, string label)
        {
            if (!string.IsNullOrWhiteSpace(name)) replacements.TryAdd(name, label);
        }
        Add(report["Mod"]?.GetValue<string>(), "[Mod]");
        var index = 0;
        foreach (var label in (optionNames ?? []).Prepend(report["Option"]?.GetValue<string>() ?? "").Distinct())
        {
            Add(label, $"[Option {++index}]");
            foreach (var part in label.Split(" / ", StringSplitOptions.RemoveEmptyEntries)) Add(part, $"[Option {index}]");
        }
        foreach (var capture in new[] { "CharacterAtFailedTest", "CharacterAtReportGeneration" })
        {
            if (copy[capture]?["PenumbraSettings"]?["Options"] is not JsonObject options) continue;
            var anonymous = new JsonObject(); var group = 0;
            foreach (var (name, value) in options)
            {
                Add(name, $"[Group {++group}]");
                var values = value as JsonArray ?? [];
                var anonymousValues = new JsonArray();
                foreach (var option in values)
                {
                    var text = option?.GetValue<string>();
                    Add(text, $"[Option {++index}]");
                    anonymousValues.Add(text is null ? null : replacements[text]);
                }
                anonymous[$"Group {group}"] = anonymousValues;
            }
            anonymousSettings[capture] = anonymous;
        }
        var names = replacements.Keys.OrderByDescending(n => n.Length).ToArray();
        // One substitution pass prevents a short option name from altering a placeholder
        // inserted for another name. Walk values, never rewrite technical JSON field names.
        var pattern = names.Length == 0 ? null : new Regex(@"(?<![\p{L}\p{N}_])(?:" + string.Join("|", names.Select(Regex.Escape)) + @")(?![\p{L}\p{N}_])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        void Walk(JsonNode? node)
        {
            if (node is JsonObject obj)
                foreach (var (key, value) in obj.ToArray())
                    if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text)) obj[key] = pattern?.Replace(text, m => replacements[m.Value]) ?? text;
                    else Walk(value);
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++)
                    if (array[i] is JsonValue scalar && scalar.TryGetValue<string>(out var text)) array[i] = pattern?.Replace(text, m => replacements[m.Value]) ?? text;
                    else Walk(array[i]);
        }
        Walk(copy);
        foreach (var (capture, options) in anonymousSettings)
            copy[capture]!["PenumbraSettings"]!["Options"] = options;
        copy["Mod"] = "[Mod]";
        copy["Option"] = "[Selected option]";
        copy["Anonymity"] = new JsonObject { ["ModAndOptionNamesRedacted"] = true,
            ["Scope"] = "Mod name and known option/group names removed; technical skeleton and animation evidence retained. User notes can contain other identifying details." };
        return copy;
    }
}
