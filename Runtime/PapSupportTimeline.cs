using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static JsonArray SupportPapEntries(byte[] bytes)
    {
        if (bytes.Length < 26) throw new InvalidDataException("Truncated PAP header.");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
        var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
        var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
        if (count is < 1 or > 128 || offset < 26 || (long)offset + count * 40 > end || end > bytes.Length)
            throw new InvalidDataException("Invalid PAP animation-info dimensions.");
        var result = new JsonArray();
        for (var index = 0; index < count; index++)
        {
            var entry = bytes.AsSpan(offset + index * 40, 40);
            var name = entry[..32];
            var nul = name.IndexOf((byte)0);
            result.Add(new JsonObject { ["Index"] = index,
                ["Name"] = Encoding.UTF8.GetString(nul >= 0 ? name[..nul] : name),
                ["Category"] = BinaryPrimitives.ReadInt16LittleEndian(entry[32..]),
                ["Unknown16"] = BinaryPrimitives.ReadUInt16LittleEndian(entry[34..]),
                ["ControlWord36"] = BinaryPrimitives.ReadUInt32LittleEndian(entry[36..]),
                ["Evidence"] = "PAP animation-info fields; unknown control meanings are not guessed" });
        }
        return result;
    }

    internal static object[] SupportTimeline(byte[] bytes)
    {
        var position = ExpressionTimelineOffset(bytes);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
        if (count is < 1 or > 128) throw new InvalidDataException("Unsupported timeline count.");
        var timelines = new List<object>();
        for (var index = 0; index < count; index++)
        {
            while (index > 0 && position < bytes.Length && bytes[position] == 0) position++;
            if (position > bytes.Length - 12) throw new InvalidDataException("Truncated timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(position + 4));
            if (size < 12 || size > bytes.Length - position) throw new InvalidDataException("Invalid timeline size.");
            var timeline = bytes.AsSpan(position, size).ToArray();
            var chunks = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) == 0 && size == 12
                ? [] : ExpressionChunks(timeline);
            var decoded = new JsonArray();
            foreach (var chunk in chunks)
            {
                var node = new JsonObject { ["Type"] = chunk.Type, ["Offset"] = chunk.Offset, ["Length"] = chunk.Length };
                decoded.Add(node);
                try
                {
                    var words = Enumerable.Range(0, (chunk.Length - 8) / 4)
                        .Select(i => new { ByteOffset = 8 + i * 4, Value = BinaryPrimitives.ReadUInt32LittleEndian(timeline.AsSpan(chunk.Offset + 8 + i * 4)) }).ToArray();
                    node["PayloadWords"] = JsonSerializer.SerializeToNode(words);
                    node["PayloadEvidence"] = "Numeric timeline fields; unknown flag meanings are not inferred";
                    if (chunk.Type is "C009" or "C010" or "C012" && chunk.Length >= 16)
                    {
                        node["EventId"] = BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(chunk.Offset + 8));
                        node["StartFrame"] = BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(chunk.Offset + 10));
                        node["DurationFrames"] = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk.Offset + 12));
                    }
                    if (chunk.Type == "TMPP" && chunk.Length == 12)
                        node["AnimationLibrary"] = ExpressionString(timeline, chunk.Offset, 8);
                    if (chunk.Type == "C009" && chunk.Length == 24)
                        node["AnimationName"] = ExpressionString(timeline, chunk.Offset, 20);
                    if (chunk.Type == "C010" && chunk.Length == 40)
                    {
                        node["AnimationName"] = ExpressionString(timeline, chunk.Offset, 32);
                        node["ControlWords"] = JsonSerializer.SerializeToNode(words.Where(word => word.ByteOffset is >= 16 and <= 28).ToArray());
                    }
                    if (chunk.Type == "C012" && chunk.Length >= 24)
                        node["EffectPath"] = ExpressionString(timeline, chunk.Offset, 20);
                    if (chunk.Type == "TMAC" && chunk.Length == 28)
                    {
                        node["ActorId"] = BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(chunk.Offset + 8));
                        node["TrackIds"] = JsonSerializer.SerializeToNode(ExpressionIds(timeline, chunk.Offset, 20));
                    }
                    if (chunk.Type == "TMTR" && chunk.Length == 24)
                    {
                        node["TrackId"] = BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(chunk.Offset + 8));
                        node["EventIds"] = JsonSerializer.SerializeToNode(ExpressionIds(timeline, chunk.Offset, 12));
                    }
                    if (chunk.Type == "TMAL" && chunk.Length == 16)
                        node["ActorIds"] = JsonSerializer.SerializeToNode(ExpressionIds(timeline, chunk.Offset, 8));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { node["DecodeUnavailable"] = ex.Message; }
            }
            var strings = new List<string>();
            var stringStart = chunks.Count == 0 ? timeline.Length : chunks[^1].Offset + chunks[^1].Length;
            for (var cursor = stringStart; cursor < timeline.Length;)
            {
                var end = Array.IndexOf(timeline, (byte)0, cursor);
                if (end < 0) break;
                if (end > cursor && end - cursor <= 1024 && timeline.AsSpan(cursor, end - cursor).ToArray().All(b => b is >= 32 and < 127))
                    strings.Add(Encoding.UTF8.GetString(timeline, cursor, end - cursor));
                cursor = end + 1;
            }
            timelines.Add(new JsonObject { ["Index"] = index, ["Bytes"] = size, ["Chunks"] = decoded,
                ["ReferencedStrings"] = JsonSerializer.SerializeToNode(strings.Distinct().ToArray()) });
            position += size;
        }
        return timelines.ToArray();
    }
}
