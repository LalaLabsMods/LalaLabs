using System.Text.Json;
using System.Text.Json.Serialization;
using LalaTrainer.Core;

namespace LalaLabs;

// Lock each mutable playback row only while that row is copied. A large review
// never holds every animation lock while serializing the whole queue.
internal static class SnapshotJson
{
    internal static readonly JsonSerializerOptions Options = Create();
    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonData.Options);
        options.Converters.Insert(0, new AnimationSnapshotConverter());
        return options;
    }
    private sealed class AnimationSnapshotConverter : JsonConverter<AnimationCase>
    {
        public override AnimationCase? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => JsonSerializer.Deserialize<AnimationCase>(ref reader, JsonData.Options);
        public override void Write(Utf8JsonWriter writer, AnimationCase value, JsonSerializerOptions options)
        {
            lock (value) JsonSerializer.Serialize(writer, value, JsonData.Options);
        }
    }
}
