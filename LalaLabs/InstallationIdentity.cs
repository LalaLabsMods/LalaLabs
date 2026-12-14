using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class InstallationIdentity
{
    private static readonly object Gate = new();
    internal static Guid Load(string directory)
    {
        lock (Gate)
        {
            var path = Path.Combine(directory, "installation-id.json");
            Guid id = default;
            var legacy = Path.Combine(directory, "community-conversions.json");
            try
            {
                if (File.Exists(legacy))
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(legacy));
                    if (json.RootElement.TryGetProperty("InstallationId", out var value)) value.TryGetGuid(out id);
                }
            }
            catch (JsonException) { }
            if (id == Guid.Empty)
            {
                try { if (File.Exists(path)) id = JsonSerializer.Deserialize<Guid>(File.ReadAllText(path)); }
                catch (JsonException) { }
            }
            if (id == Guid.Empty) id = Guid.NewGuid();
            Directory.CreateDirectory(directory);
            Storage.AtomicText(path, JsonSerializer.Serialize(id));
            return id;
        }
    }
}
