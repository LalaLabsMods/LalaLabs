using System.Text.Json;
using System.Text.Json.Nodes;

namespace LalaLabs;

internal static class SupportMappingData
{
    internal static JsonObject Decode(byte[] simple, byte[] chains, int simpleStride = 0x34, int chainStride = 0x68)
    {
        if ((simpleStride, chainStride) is not ((0x34, 0x68) or (0x40, 0x70))
            || simple.Length % simpleStride != 0 || chains.Length % chainStride != 0) throw new InvalidDataException("Invalid mapper dimensions.");
        JsonNode? Transform(byte[] bytes, int offset)
        {
            var values = Enumerable.Range(0, 12).Select(i => BitConverter.ToSingle(bytes, offset + i * 4)).ToArray();
            if (values.Any(value => !float.IsFinite(value))) throw new InvalidDataException("Non-finite mapper transform.");
            return JsonSerializer.SerializeToNode(values);
        }
        var mapped = new JsonArray();
        for (var offset = 0; offset < simple.Length; offset += simpleStride)
            mapped.Add(new JsonObject { ["SourceBone"] = BitConverter.ToInt16(simple, offset), ["TargetBone"] = BitConverter.ToInt16(simple, offset + 2),
                ["Transform"] = Transform(simple, offset + (simpleStride == 0x40 ? 16 : 4)) });
        var chainData = new JsonArray();
        for (var offset = 0; offset < chains.Length; offset += chainStride)
            chainData.Add(new JsonObject { ["SourceStart"] = BitConverter.ToInt16(chains, offset), ["SourceEnd"] = BitConverter.ToInt16(chains, offset + 2),
                ["TargetStart"] = BitConverter.ToInt16(chains, offset + 4), ["TargetEnd"] = BitConverter.ToInt16(chains, offset + 6),
                ["StartTransform"] = Transform(chains, offset + (chainStride == 0x70 ? 16 : 8)),
                ["EndTransform"] = Transform(chains, offset + (chainStride == 0x70 ? 64 : 56)) });
        return new() { ["SimpleStride"] = simpleStride, ["ChainStride"] = chainStride, ["Simple"] = mapped, ["Chains"] = chainData };
    }

    internal static bool Valid(JsonObject mappings, int sourceBones, int targetBones)
    {
        bool Bone(JsonObject entry, string key, int count) => entry[key]?.Deserialize<int>() is { } index && index >= 0 && index < count;
        bool Transform(JsonObject entry, string key)
        {
            var pose = entry[key]?.Deserialize<float[]>();
            if (pose is not { Length: 12 } || pose.Any(value => !float.IsFinite(value))) return false;
            var rotationLength = pose[4] * pose[4] + pose[5] * pose[5] + pose[6] * pose[6] + pose[7] * pose[7];
            return rotationLength is > .9f and < 1.1f;
        }
        return (mappings["Simple"] as JsonArray ?? []).OfType<JsonObject>().All(entry =>
                Bone(entry, "SourceBone", sourceBones) && Bone(entry, "TargetBone", targetBones) && Transform(entry, "Transform"))
            && (mappings["Chains"] as JsonArray ?? []).OfType<JsonObject>().All(entry =>
                Bone(entry, "SourceStart", sourceBones) && Bone(entry, "SourceEnd", sourceBones)
                && Bone(entry, "TargetStart", targetBones) && Bone(entry, "TargetEnd", targetBones)
                && Transform(entry, "StartTransform") && Transform(entry, "EndTransform"));
    }
}
