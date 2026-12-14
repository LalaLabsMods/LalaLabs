using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class EmoteModIndex
{
    private sealed record DocumentStamp(string Name, long Length, DateTime ModifiedUtc);
    private sealed record Entry(DocumentStamp[] Files, bool HasRedirects);
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };
    private readonly Dictionary<string, Entry> cache = new(StringComparer.OrdinalIgnoreCase);

    public bool ContainsEmote(string directory, bool force, CancellationToken token)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
            var files = ModScanner.RedirectDocuments(directory).Select(path => new FileInfo(path)).ToArray();
            if (files.Any(file => (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > ModScanner.MaxDocumentBytes)) return false;
            var stamps = files.Select(file => new DocumentStamp(file.Name, file.Length, file.LastWriteTimeUtc)).ToArray();
            if (!force && cache.TryGetValue(directory, out var cached) && cached.Files.SequenceEqual(stamps))
                return cached.HasRedirects;

            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                using var input = file.OpenRead();
                // Enumerate the read-only document directly. A repeated property name must not
                // fail the presence check by trying to populate a dictionary of object members.
                using var document = JsonDocument.Parse(input, DocumentOptions);
                if (!HasRedirect(document.RootElement)) continue;
                cache[directory] = new Entry(stamps, true);
                return true;
            }
            cache[directory] = new Entry(stamps, false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            // A missing or unreadable document can be tried again on the next refresh.
            cache.Remove(directory);
        }
        return false;
    }

    private static bool HasRedirect(JsonElement root) =>
        HasPapFiles(root) || HasPapFiles(Property(root, "DefaultData")) || HasPapOptions(root)
        || ArrayProperty(root, "Groups").Any(HasPapOptions);

    private static bool HasPapFiles(JsonElement option) => Property(option, "Files") is { ValueKind: JsonValueKind.Object } files
        && files.EnumerateObject().Any(pair => pair.Value.ValueKind == JsonValueKind.String && ModScanner.IsAnimationRedirect(pair.Name));

    private static bool HasPapOptions(JsonElement group) =>
        ArrayProperty(group, "Options").Any(HasPapFiles) || ArrayProperty(group, "DataContainers").Any(HasPapFiles);

    private static JsonElement Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static IEnumerable<JsonElement> ArrayProperty(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];
}
