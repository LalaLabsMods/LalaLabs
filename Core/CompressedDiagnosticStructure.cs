using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Managed inspection only. Unknown compressed payloads never enter the native loader.
    internal static JsonObject CompressedDiagnosticStructure(byte[] bytes, DiagnosticPap info, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > 32 * 1024 * 1024 || info.HavokOffset < 26
            || info.TimelineOffset <= info.HavokOffset || info.TimelineOffset > bytes.Length)
            throw new InvalidDataException("Invalid compressed diagnostic container bounds.");
        var reader = new TagReader(bytes[info.HavokOffset..info.TimelineOffset], valueLimit: 8_000_000, allowPredictivePadding: true);
        var objects = reader.Read();
        var schemas = new JsonArray();
        foreach (var s in reader.Schemas.Where(s => s is not null))
            schemas.Add(new JsonObject { ["Name"] = s!.Name, ["Version"] = s.Version,
                ["Parent"] = s.Parent == 0 ? null : reader.Schemas[s.Parent]?.Name,
                ["Fields"] = System.Text.Json.JsonSerializer.SerializeToNode(s.Fields) });
        var graph = new JsonArray();
        for (var index = 0; index < objects.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var item = objects[index];
            var fields = new JsonObject();
            foreach (var (key, value) in item.Where(pair => pair.Key != "$class"))
                fields[key] = SummarizeDiagnosticValue(value);
            var entry = new JsonObject { ["ObjectId"] = index + 1, ["Class"] = item.GetValueOrDefault("$class") as string, ["Fields"] = fields };
            if (item.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation")
                entry["PredictiveChannels"] = PredictiveChannelEvidence(item, token);
            if (item.GetValueOrDefault("$class") as string == "hkaQuantizedAnimation" && item.GetValueOrDefault("data") is byte[] data)
            {
                // A bounded numeric header, not the animation's compressed motion bytes.
                // Meanings not yet validated for this exporter remain explicitly unknown.
                entry["QuantizedHeader"] = new JsonObject { ["PayloadBytes"] = data.Length,
                    ["HeaderWords16"] = System.Text.Json.JsonSerializer.SerializeToNode(
                        Enumerable.Range(0, Math.Min(20, data.Length / 2)).Select(i => new { ByteOffset = i * 2, Value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i * 2)) })),
                    ["Evidence"] = "First 40 bytes interpreted as little-endian 16-bit header words; field meanings and decoding compatibility are not assumed" };
                if (data.Length >= 40)
                {
                    var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
                    if (count <= 1024 && data.Length >= 40 + count)
                        entry["QuantizedHeader"]!["BoneWeights"] = System.Text.Json.JsonSerializer.SerializeToNode(data.AsSpan(40, count).ToArray().Select(value => (int)value));
                    var header = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0));
                    var frames = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
                    var stride = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(28));
                    var end = (long)header + (long)frames * stride;
                    entry["QuantizedHeader"]!["FrameDataBounds"] = new JsonObject
                    {
                        ["Start"] = header, ["Frames"] = frames, ["Stride"] = stride, ["End"] = end,
                        ["FitsPayload"] = end <= data.Length, ["TrailingBytes"] = data.Length - end,
                        ["PayloadAlignedTo64Bytes"] = data.Length % 64 == 0,
                    };
                    foreach (var table in new[] { (Name: "StaticRotationElements", At: 30, Scalars: 12, Rotations: 14),
                        (Name: "DynamicRotationElements", At: 32, Scalars: 20, Rotations: 22) })
                    {
                        var start = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(table.At))
                            + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(table.Scalars)) * 2;
                        var length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(table.Rotations));
                        if (length <= 1024 && header <= data.Length && start >= 40 && start <= header - length * 2)
                            entry["QuantizedHeader"]![table.Name] = System.Text.Json.JsonSerializer.SerializeToNode(
                                Enumerable.Range(0, length).Select(i => (int)BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + i * 2))));
                    }
                }
            }
            graph.Add(entry);
        }
        return new() { ["Schemas"] = schemas, ["Objects"] = graph,
            ["EmbeddedSkeletons"] = DiagnosticSkeletonObjects(objects, token),
            ["Evidence"] = "Parsed reflected container metadata and bounded numeric summaries; no raw compressed motion payload is exported and no native sampling is attempted" };
    }

    private static JsonNode? SummarizeDiagnosticValue(object? value, int depth = 0) => value switch
    {
        null => null,
        string text => JsonValue.Create(text.Length <= 256 ? text : text[..256]),
        int number => JsonValue.Create(number),
        short number => JsonValue.Create(number),
        byte number => JsonValue.Create(number),
        bool boolean => JsonValue.Create(boolean),
        float number => float.IsFinite(number) ? JsonValue.Create(number) : JsonValue.Create("Non-finite"),
        byte[] bytes => new JsonObject { ["Bytes"] = bytes.Length, ["PayloadOmitted"] = true },
        float[] values => new JsonObject { ["Count"] = values.Length,
            ["Values"] = new JsonArray(values.Take(16).Select(v => float.IsFinite(v) ? (JsonNode?)JsonValue.Create(v) : JsonValue.Create("Non-finite")).ToArray()),
            ["Omitted"] = Math.Max(0, values.Length - 16) },
        object?[] array => new JsonObject { ["Count"] = array.Length,
            ["Values"] = depth >= 3 ? null : new JsonArray(array.Take(512).Select(v => SummarizeDiagnosticValue(v, depth + 1)).ToArray()),
            ["Omitted"] = depth >= 3 ? array.Length : Math.Max(0, array.Length - 512) },
        Dictionary<string, object?> fields => depth >= 3 ? JsonValue.Create("Nested structure omitted")
            : new JsonObject(fields.Take(64).Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, SummarizeDiagnosticValue(pair.Value, depth + 1)))),
        _ => JsonValue.Create("Unsupported metadata type"),
    };

    internal static JsonObject DiagnosticSkeletonDefinitions(byte[] bytes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length is < 16 or > 2 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("blks"u8))
            throw new InvalidDataException("Unsupported diagnostic skeleton header.");
        var offset = bytes.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        if (offset < 16) throw new InvalidDataException("Unsupported diagnostic skeleton container.");
        var objects = new TagReader(bytes[offset..], valueLimit: 2_000_000).Read();
        return new() { ["Hash"] = ModScanner.Hash(bytes), ["Skeletons"] = DiagnosticSkeletonObjects(objects, token),
            ["ContainerSkeletonReferences"] = System.Text.Json.JsonSerializer.SerializeToNode(objects
                .Where(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer")
                .Select(o => o.GetValueOrDefault("skeletons"))),
            ["Evidence"] = "All parsed skeleton definitions are exported separately; no primary rig or compatibility is guessed" };
    }

    private static JsonArray DiagnosticSkeletonObjects(List<Dictionary<string, object?>> objects, CancellationToken token)
    {
        var result = new JsonArray();
        foreach (var (item, index) in objects.Select((item, index) => (item, index))
            .Where(pair => pair.item.GetValueOrDefault("$class") as string == "hkaSkeleton").Take(16))
        {
            token.ThrowIfCancellationRequested();
            var names = (item.GetValueOrDefault("bones") as object?[] ?? []).Select(b => (b as Dictionary<string, object?>)?.GetValueOrDefault("name") as string ?? "").ToArray();
            var parents = (item.GetValueOrDefault("parentIndices") as object?[] ?? []).Select(Convert.ToInt32).ToArray();
            var rest = (item.GetValueOrDefault("referencePose") as object?[] ?? []).OfType<float[]>().ToArray();
            var valid = names.Length is > 0 and <= 1024 && parents.Length == names.Length && rest.Length == names.Length
                && parents.Select((p, i) => p >= -1 && p < i).All(v => v)
                && rest.All(t => t.Length == 12 && t.All(float.IsFinite));
            result.Add(new JsonObject { ["ObjectId"] = index + 1, ["BoneCount"] = names.Length, ["LayoutValid"] = valid,
                ["Name"] = item.GetValueOrDefault("name") as string,
                ["Names"] = System.Text.Json.JsonSerializer.SerializeToNode(names.Take(1024)),
                ["Parents"] = System.Text.Json.JsonSerializer.SerializeToNode(parents.Take(1024)),
                ["ReferenceTransforms"] = new JsonArray(rest.Take(1024).Select(t => (JsonNode)new JsonArray(t.Take(16)
                    .Select(v => float.IsFinite(v) ? (JsonNode?)JsonValue.Create(v) : null).ToArray())).ToArray()),
                ["BonesOmitted"] = Math.Max(0, names.Length - 1024) });
        }
        return result;
    }
}
