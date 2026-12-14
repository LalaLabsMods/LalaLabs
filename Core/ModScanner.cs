using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LalaTrainer.Core;

public static partial class ModScanner
{
    internal const string NoEmoteAnimationsMessage = "Unsupported: No emote animations were found.";
    internal const int MaxDocumentBytes = 32 * 1024 * 1024;
    public static readonly string[] Priority = ["C0101", "C0301", "C0701", "C1701", "C0501", "C1301", "C0201", "C0801", "C1801", "C0601", "C1401"];

    [GeneratedRegex(@"(?i)(?<=chara[/\\]human[/\\])c\d{4}(?=[/\\])")]
    private static partial Regex RacePattern();
    public static string? Race(string key) => RacePattern().Match(key) is { Success: true } m ? m.Value.ToUpperInvariant() : null;
    public static string LalaKey(string key) => RacePattern().Replace(key, "c1101", 1);
    public static bool Pap(string key) => key.EndsWith(".pap", StringComparison.OrdinalIgnoreCase);
    public static string Normalize(string key) => key.Replace('\\', '/').ToLowerInvariant();
    internal static bool IsAnimationRedirect(string key) =>
        Pap(key) && !Normalize(key).Contains("/chara/human/", StringComparison.Ordinal);
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    public static string Identity(string directory) => Hash(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(directory).ToLowerInvariant()));

    internal static IEnumerable<string> RedirectDocuments(string directory) =>
        new[] { Path.Combine(directory, "meta.json") }.Concat(Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetFileName(path).Equals("default_mod.json", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(path).StartsWith("group_", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase));

    internal static byte[] ReadDocument(string path)
    {
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        if (length > MaxDocumentBytes) throw new IOException($"{Path.GetFileName(path)} exceeds the mod JSON size limit.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public static ModSession Scan(string directory, string name, int id, CancellationToken token = default,
        bool scanCompanionFiles = true, bool validateRedirectFormat = false)
    {
        directory = Path.GetFullPath(directory);
        var session = new ModSession { ModId = id, Directory = directory, DisplayName = name };
        var meta = Path.Combine(directory, "meta.json");
        if (!File.Exists(meta)) throw new InvalidDataException("The selected directory has no meta.json.");
        long totalBytes = 0;
        foreach (var file in RedirectDocuments(directory))
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked JSON files are not supported.");
            var bytes = ReadDocument(file);
            totalBytes += bytes.Length;
            if (totalBytes > 4L * MaxDocumentBytes) throw new IOException("The mod JSON exceeds the combined size limit.");
            using var reader = new StreamReader(new MemoryStream(bytes));
            var json = reader.ReadToEnd();
            using (var document = JsonDocument.Parse(json, new JsonDocumentOptions
                   { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
                ValidateKeys(document.RootElement, Path.GetFileName(file), token);
            session.Documents.Add(new ModDocument { Path = file, DiskHash = Hash(bytes), Root = JsonData.Parse(json) });
            var index = session.Documents.Count - 1;
            var root = session.Documents[index].Root;
            if (validateRedirectFormat) ValidateRedirectFormat(root, Path.GetFileName(file));
            // V4 combined meta.json, and legacy separate default/group files.
            if (root["DefaultData"] is JsonObject data) AddOption(session, index, ["DefaultData"], data, "Default / Always active");
            if (root["Files"] is JsonObject) AddOption(session, index, [], root, "Default / Always active");
            if (root["Groups"] is JsonArray groups)
                for (var g = 0; g < groups.Count; ++g)
                    if (groups[g] is JsonObject group) ReadGroup(session, index, ["Groups", g.ToString()], group);
            if (root["Options"] is JsonArray || root["DataContainers"] is JsonArray) ReadGroup(session, index, [], root);
        }
        if (session.Options.Count == 0) throw new InvalidDataException(NoEmoteAnimationsMessage);
        session.HadExistingLala = session.Options.Any(o => o.HadExistingLala);
        var formats = new HashSet<string>(session.Options.SelectMany(o => o.Formats), StringComparer.OrdinalIgnoreCase);
        // Include non-animation options and unreferenced companion files as presence flags.
        foreach (var doc in session.Documents) CollectFormats(doc.Root, formats);
        if (scanCompanionFiles)
        foreach (var file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }))
        {
            token.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension.Length > 0) formats.Add(extension);
        }
        session.Formats = formats.Order().ToList();
        return session;
    }

    internal static void ValidateRedirectFormat(JsonObject root, string document)
    {
        InvalidDataException Invalid(string field) => new($"Unsupported Penumbra format in {document} ({field}).");

        void CheckRedirects(JsonObject option, string field)
        {
            foreach (var key in new[] { "Files", "FileSwaps" })
            {
                if (option[key] is not { } item) continue;
                if (item is not JsonObject files) throw Invalid($"{field}.{key}");
                foreach (var (path, target) in files)
                    if (Pap(path) && (target is not JsonValue value || !value.TryGetValue<string>(out var destination)
                        || string.IsNullOrWhiteSpace(destination))) throw Invalid($"{field}.{key}");
            }
        }

        void CheckGroup(JsonObject group, string field)
        {
            foreach (var key in new[] { "Options", "DataContainers" })
            {
                if (group[key] is not { } item) continue;
                if (item is not JsonArray options) throw Invalid($"{field}.{key}");
                foreach (var option in options)
                    if (option is JsonObject data)
                    {
                        if (data["Files"] is JsonObject files && files.Any(entry => Pap(entry.Key))
                            && group["Type"] is { } type && type.ToString() is not ("Single" or "Multi"))
                            throw Invalid($"{field}.Type");
                        CheckRedirects(data, $"{field}.{key}");
                    }
                    else throw Invalid($"{field}.{key}");
            }
        }

        if (document.Equals("meta.json", StringComparison.OrdinalIgnoreCase)
            && root.TryGetPropertyValue("FileVersion", out var format)
            && (format is not JsonValue value || !value.TryGetValue<int>(out var number) || number is < 0 or > 4))
            throw Invalid("FileVersion");
        CheckRedirects(root, "root");
        if (root["DefaultData"] is JsonObject defaults) CheckRedirects(defaults, "DefaultData");
        else if (root["DefaultData"] is not null) throw Invalid("DefaultData");
        if (root["Groups"] is JsonArray groups)
            foreach (var group in groups)
                if (group is JsonObject data) CheckGroup(data, "Groups");
                else throw Invalid("Groups");
        else if (root["Groups"] is not null) throw Invalid("Groups");
        CheckGroup(root, "root");
    }

    private static void ValidateKeys(JsonElement node, string location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in node.EnumerateArray()) ValidateKeys(element, location, token);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;
        if (node.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String)
            location += $" / {name.GetString()}";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in node.EnumerateObject())
            if (!names.Add(property.Name))
                throw new InvalidDataException($"Duplicate entry in {location}: {property.Name}. Remove the duplicate in Penumbra and scan again.");
            else if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                ValidateKeys(property.Value, location, token);
    }

    private static void ReadGroup(ModSession session, int doc, string[] path, JsonObject group)
    {
        var groupName = group["Name"]?.ToString() ?? "Group";
        foreach (var property in new[] { "Options", "DataContainers" })
        {
            if (group[property] is not JsonArray options) continue;
            for (var i = 0; i < options.Count; ++i)
            {
                if (options[i] is not JsonObject option) continue;
                var label = $"{groupName} / {option["Name"]?.ToString() ?? $"Option {i + 1}"}";
                AddOption(session, doc, [.. path, property, i.ToString()], option, label);
            }
        }
    }

    private static void AddOption(ModSession session, int doc, string[] path, JsonObject node, string label)
    {
        if (node["Files"] is not JsonObject files) return;
        var redirects = files.Where(kv => IsAnimationRedirect(kv.Key) && kv.Value is JsonValue v && v.TryGetValue<string>(out _))
            .Select(kv => (Key: kv.Key, Destination: kv.Value!.GetValue<string>())).ToArray();
        if (redirects.Length == 0) return;
        var formats = new HashSet<string>();
        CollectFormats(node, formats);
        var option = new TestOption
        {
            Id = session.Options.Count + 1, Label = label, Document = doc, NodePath = path,
            Formats = formats.Order().ToList(), HadExistingLala = redirects.Any(r => Race(r.Key) == "C1101"),
        };
        // First identify the game animation being replaced, independent of source race.
        // Distinct race-specific local PAPs are alternatives for one target, not collisions.
        var families = redirects.GroupBy(r => Race(r.Key) is null ? Normalize(r.Key) : Normalize(LalaKey(r.Key)))
            .Select(group => group.ToArray()).ToArray();
        // Keep shared aliases together only when every race has the same destination vector.
        // A start/loop with different local files (or different available races) stays separate.
        var batches = families.GroupBy(family => System.Text.Json.JsonSerializer.Serialize(
            family.OrderBy(r => Race(r.Key) ?? r.Key, StringComparer.OrdinalIgnoreCase)
                .Select(r => new[] { Race(r.Key) ?? Normalize(r.Key), Normalize(r.Destination) }).ToArray()));
        foreach (var batch in batches)
        {
            var rows = batch.SelectMany(family => family).ToArray();
            var animation = new AnimationCase
            {
                Id = option.Animations.Count + 1,
                Destination = rows.FirstOrDefault(r => Race(r.Key) != "C1101").Destination ?? rows[0].Destination,
                PresentRaceCodes = rows.Select(r => Race(r.Key)).OfType<string>().Distinct().Order().ToList(),
                TargetKeys = rows.Where(r => Race(r.Key) is not null).Select(r => LalaKey(r.Key))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                HadExistingLala = rows.Any(r => Race(r.Key) == "C1101"),
            };
            foreach (var race in Priority)
            {
                var keys = rows.Where(r => Race(r.Key) == race).Select(r => r.Key).ToList();
                if (keys.Count > 0) animation.Candidates.Add(new Candidate { Race = race, SourceKeys = keys });
            }
            option.Animations.Add(animation);
        }
        session.Options.Add(option);
    }

    private static void CollectFormats(JsonNode? node, HashSet<string> formats)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                if ((key == "Files" || key == "FileSwaps") && value is JsonObject redirects)
                    foreach (var (gamePath, target) in redirects)
                        foreach (var path in new[] { gamePath, target?.ToString() ?? "" })
                        {
                            var extension = Path.GetExtension(path.Replace('\\', '/')).ToLowerInvariant();
                            if (extension.Length > 0) formats.Add(extension);
                        }
                else CollectFormats(value, formats);
            }
        }
        else if (node is JsonArray array) foreach (var child in array) CollectFormats(child, formats);
    }

    public static JsonObject OptionNode(ModSession session, TestOption option)
    {
        JsonNode node = session.Documents[option.Document].Root;
        foreach (var part in option.NodePath)
            node = node is JsonArray array ? array[int.Parse(part)]! : node[part]!;
        return (JsonObject)node;
    }

    public static JsonObject Files(ModSession session, TestOption option) => (JsonObject)OptionNode(session, option)["Files"]!;
}

