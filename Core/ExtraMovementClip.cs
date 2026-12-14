using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Known movement table semantics, never file hashes or arbitrary truncation.
    // The unnamed eighth pair is removed only from a closed, uncompressed graph.
    private static readonly string[] MovementClipNames =
        ["cbnm_01b_lp0", "cbnm_01f_lp0", "cbnm_02f_lp0", "cbnm_jump_1", "cbnm_jump_2", "cbnm_jump_3", "cbnm_sprint_lp0"];

    private static byte[]? RepairExtraMovementClip(byte[] source, TagReader reader,
        List<Dictionary<string, object?>> objects, Dictionary<string, object?> container, CancellationToken token)
    {
        var info = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(14));
        var hk = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(18));
        var end = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(22));
        if (source[12] != 0 || source[13] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8)) != 7
            || objects.Count != 18 || objects[0].GetValueOrDefault("$class") as string != "hkRootLevelContainer"
            || !ReferenceEquals(objects[1], container)
            || objects[0].Keys.Except(["$class", "namedVariants"]).Any()
            || objects[0].GetValueOrDefault("namedVariants") is not object?[] { Length: 1 } variants
            || variants[0] is not Dictionary<string, object?> variant || variant.GetValueOrDefault("variant") is not 2
            || variant.GetValueOrDefault("className") as string != "hkaAnimationContainer"
            || variant.Keys.Except(["$class", "name", "className", "variant"]).Any()
            || container.Keys.Except(["$class", "animations", "bindings", "skeletons", "attachments", "skins"]).Any()
            || new[] { "skeletons", "attachments", "skins" }.Any(k => container.GetValueOrDefault(k) is not null and not object?[] { Length: 0 })
            || container.GetValueOrDefault("bindings") is not object?[] { Length: 8 } bindingRefs
            || container.GetValueOrDefault("animations") is not object?[] { Length: 8 } motionRefs
            || bindingRefs.Distinct().Count() != 8 || motionRefs.Distinct().Count() != 8) return null;
        for (var i = 0; i < 7; i++)
        {
            var entry = source.AsSpan(info + i * 40, 40);
            var name = Encoding.ASCII.GetBytes(MovementClipNames[i]);
            if (!entry[..name.Length].SequenceEqual(name) || entry[name.Length..32].IndexOfAnyExcept((byte)0) >= 0
                || BinaryPrimitives.ReadInt16LittleEndian(entry[32..]) != 0
                || BinaryPrimitives.ReadInt16LittleEndian(entry[34..]) != i
                || BinaryPrimitives.ReadInt32LittleEndian(entry[36..]) != 0) return null;
        }
        if (!IndependentMovementTimelines(source, end)) return null;
        var used = new HashSet<int> { 0, 1 };
        var rebuilt = new List<Dictionary<string, object?>> { objects[0], new(container) };
        for (var i = 0; i < 8; i++)
        {
            token.ThrowIfCancellationRequested();
            if (bindingRefs[i] is not int b || motionRefs[i] is not int a || b < 3 || b > objects.Count || a < 3 || a > objects.Count
                || !used.Add(b - 1) || !used.Add(a - 1)) return null;
            var binding = objects[b - 1]; var motion = objects[a - 1];
            if (binding.GetValueOrDefault("$class") as string != "hkaAnimationBinding" || !Equals(binding.GetValueOrDefault("animation"), a)
                || binding.Keys.Except(["$class", "originalSkeletonName", "animation", "transformTrackToBoneIndices", "blendHint"]).Any()
                || motion.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
                || motion.Keys.Except(["$class", "type", "duration", "numberOfTransformTracks", "transforms", "numberOfFloatTracks", "floats", "annotationTracks", "extractedMotion"]).Any()
                || Convert.ToInt32(motion.GetValueOrDefault("extractedMotion")) != 0
                || Convert.ToInt32(motion.GetValueOrDefault("numberOfFloatTracks")) != 0
                || motion.GetValueOrDefault("floats") is object?[] { Length: > 0 }
                || motion.GetValueOrDefault("annotationTracks") is object?[] { Length: > 0 }) return null;
            if (i == 7) continue;
            rebuilt.Add(new(binding) { ["animation"] = rebuilt.Count + 2 });
            rebuilt.Add(motion);
        }
        if (used.Count != objects.Count) return null;
        rebuilt[1]["bindings"] = Enumerable.Range(0, 7).Select(i => (object?)(3 + i * 2)).ToArray();
        rebuilt[1]["animations"] = Enumerable.Range(0, 7).Select(i => (object?)(4 + i * 2)).ToArray();
        var original = new SummonContainer(source, info, hk, end, reader, objects, []);
        var payload = SerializeSummonObjects(original, rebuilt, [], token);
        var result = new byte[checked(hk + payload.Length + source.Length - end)];
        source.AsSpan(0, hk).CopyTo(result); payload.CopyTo(result, hk);
        source.AsSpan(end).CopyTo(result.AsSpan(hk + payload.Length));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22), hk + payload.Length);
        var verified = new TagReader(payload, valueLimit: AnimationEditValueLimit).Read();
        if (verified.Count != rebuilt.Count || rebuilt.Where((o, i) => !SameSummonValue(o, verified[i])).Any()
            || !source.AsSpan(0, 22).SequenceEqual(result.AsSpan(0, 22))
            || !source.AsSpan(26, hk - 26).SequenceEqual(result.AsSpan(26, hk - 26))
            || !source.AsSpan(end).SequenceEqual(result.AsSpan(hk + payload.Length)))
            throw new InvalidDataException("Movement container repair changed retained data.");
        return result;
    }

    private static bool IndependentMovementTimelines(byte[] bytes, int start)
    {
        var at = start;
        for (var slot = 0; slot < 7; slot++)
        {
            while (slot > 0 && at < bytes.Length && bytes[at] == 0) at++;
            if (at > bytes.Length - 12 || !bytes.AsSpan(at, 4).SequenceEqual("TMLB"u8)) return false;
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 4));
            if (size < 12 || size > bytes.Length - at) return false;
            var timeline = bytes.AsSpan(at, size).ToArray();
            if (size != 12 || BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) != 0)
            {
                var chunks = ExpressionChunks(timeline);
                if (chunks.Any(c => c.Type is not ("TMDH" or "TMAL" or "TMAC" or "TMTR" or "C009" or "C010" or "C042"))
                    || chunks.Where(c => c.Type == "C009").ToArray() is not [{ Length: 24 } body]
                    || ExpressionString(timeline, body.Offset, 20) != MovementClipNames[slot]) return false;
                foreach (var facial in chunks.Where(c => c.Type == "C010"))
                    if (facial.Length != 40 || ExpressionString(timeline, facial.Offset, 32) is not { } name
                        || !(name.StartsWith("cfxf_", StringComparison.Ordinal) || name.StartsWith("cfxl_", StringComparison.Ordinal))) return false;
            }
            at += size;
        }
        return bytes.AsSpan(at).IndexOfAnyExcept((byte)0) < 0;
    }
}
