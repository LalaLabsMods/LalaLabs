using System.Numerics;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record WindowSizeSettings(float Width = 384, float Height = 510)
{
    internal Vector2 Size => new(Width, Height);
    internal static WindowSizeSettings Clamp(float width, float height) =>
        new(float.IsFinite(width) ? Math.Clamp(width, 355, 620) : 384,
            float.IsFinite(height) ? Math.Clamp(height, 510, 1050) : 510);
    internal static WindowSizeSettings Load(string path)
    {
        if (!File.Exists(path)) return new();
        var saved = JsonSerializer.Deserialize<WindowSizeSettings>(File.ReadAllText(path));
        return saved is null ? new() : Clamp(saved.Width, saved.Height);
    }
    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Storage.AtomicText(path, JsonSerializer.Serialize(this));
    }
}
