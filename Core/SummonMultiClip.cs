using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record SummonPredictiveClip(int Index, byte[] Source, int Frames);
    private sealed record SummonContainer(byte[] Source, int Info, int Havok, int Timeline, TagReader Reader,
        List<Dictionary<string, object?>> Objects, int[] Bindings);

    private static SummonContainer ReadSummonContainer(byte[] source)
    {
        if (source.Length is < 78 or > 64 * 1024 * 1024 || !source.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(4)) != 0x20001 || source[12] != 3 || source[13] != 0)
            throw new InvalidDataException("Unsupported summon clip container.");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8));
        var info = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(14));
        var hk = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(18));
        var end = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(22));
        if (count is < 1 or > 128 || info < 26 || (long)info + count * 40 > hk || hk >= end || end > source.Length - 12
            || !source.AsSpan(end, 4).SequenceEqual("TMLB"u8)) throw new InvalidDataException("Invalid summon PAP layout.");
        var reader = new TagReader(source[hk..end], valueLimit: 12_000_000, allowPredictivePadding: true, diagnosticNonFiniteTransforms: true);
        var objects = reader.Read();
        if (objects.Count < 4 || objects[0].GetValueOrDefault("$class") as string != "hkRootLevelContainer"
            || objects[1].GetValueOrDefault("$class") as string != "hkaAnimationContainer"
            || objects[0].GetValueOrDefault("namedVariants") is not object?[] { Length: 1 } variants
            || variants[0] is not Dictionary<string, object?> variant || variant.GetValueOrDefault("variant") is not 2
            || variant.GetValueOrDefault("className") as string != "hkaAnimationContainer"
            || objects[1].GetValueOrDefault("bindings") is not object?[] refs || refs.Length != count
            || objects[1].GetValueOrDefault("animations") is not object?[] animations || animations.Length != count)
            throw new InvalidDataException("Unsupported summon clip references.");
        var bindings = refs.Select(Convert.ToInt32).Select(i => i - 1).ToArray();
        var animationRefs = new List<int>();
        foreach (var index in bindings)
        {
            if (index < 2 || index >= objects.Count || objects[index].GetValueOrDefault("$class") as string != "hkaAnimationBinding"
                || objects[index].GetValueOrDefault("animation") is not int reference || reference < 3 || reference > objects.Count)
                throw new InvalidDataException("Unsupported summon clip references.");
            animationRefs.Add(reference);
        }
        if (bindings.Distinct().Count() != count || animationRefs.Distinct().Count() != count
            || !animationRefs.Order().SequenceEqual(animations.Select(Convert.ToInt32).Order())
            || reader.Schemas.Skip(1).Select(c => c!.Name).Distinct(StringComparer.Ordinal).Count() != reader.Schemas.Count - 1)
            throw new InvalidDataException("Unsupported summon clip references.");
        return new(source, info, hk, end, reader, objects, bindings);
    }

    internal static SummonPredictiveClip[] IsolateSummonPredictiveClips(byte[] source, int skeletonBones, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length >= 26 && BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8)) == 1)
            return [new(0, source, SummonPredictiveStoredFrames(source, skeletonBones))];
        var container = ReadSummonContainer(source);
        var result = new List<SummonPredictiveClip>();
        for (var index = 0; index < container.Bindings.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var binding = container.Objects[container.Bindings[index]];
            var animation = container.Objects[Convert.ToInt32(binding["animation"]) - 1];
            if (animation.GetValueOrDefault("$class") as string != "hkaPredictiveCompressedAnimation") continue;
            if (container.Bindings.Length == 1)
            { result.Add(new(index, source, SummonPredictiveStoredFrames(source, skeletonBones))); continue; }
            foreach (var key in new[] { "skeletons", "skins", "attachments" })
                if (container.Objects[1].GetValueOrDefault(key) is object?[] { Length: > 0 })
                    throw new InvalidDataException("Unsupported summon clip references.");
            var root = new Dictionary<string, object?>(container.Objects[0]);
            var local = new Dictionary<string, object?>(container.Objects[1])
            { ["bindings"] = new object?[] { 3 }, ["animations"] = new object?[] { 4 } };
            var isolatedBinding = new Dictionary<string, object?>(binding) { ["animation"] = 4 };
            byte[] hk;
            try
            {
                ValidateSummonPredictiveSchema(container.Reader);
                hk = SerializeSummonObjects(container, [root, local, isolatedBinding, animation], [], token, SummonPredictiveTemplateFor(container.Reader));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                var failure = SummonFailureEvidence(ex, "PredictiveSchemaValidation"); failure["ClipIndex"] = index;
                ex.Data[SummonFailureContext] = failure; throw;
            }
            var timeline = SummonTimelineSlice(container, index);
            var output = new byte[66 + hk.Length + timeline.Length];
            source.AsSpan(0, 26).CopyTo(output);
            source.AsSpan(container.Info + index * 40, 40).CopyTo(output.AsSpan(26));
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(8), 1);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(14), 26);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(18), 66);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22), 66 + hk.Length);
            hk.CopyTo(output, 66); timeline.CopyTo(output, 66 + hk.Length);
            result.Add(new(index, output, SummonPredictiveStoredFrames(output, skeletonBones)));
        }
        if (result.Count == 0) throw new InvalidDataException("No predictive summon clips were found.");
        return result.ToArray();
    }

    private static byte[] SummonTimelineSlice(SummonContainer container, int selected)
    {
        var position = container.Timeline;
        for (var index = 0; index < container.Bindings.Length; index++)
        {
            while (position < container.Source.Length && container.Source[position] == 0) position++;
            if (position > container.Source.Length - 12 || !container.Source.AsSpan(position, 4).SequenceEqual("TMLB"u8))
                throw new InvalidDataException("Invalid summon timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(container.Source.AsSpan(position + 4));
            if (size < 12 || size > container.Source.Length - position) throw new InvalidDataException("Invalid summon timeline size.");
            if (index == selected) return container.Source.AsSpan(position, size).ToArray();
            position += size;
        }
        throw new InvalidDataException("Invalid summon timeline count.");
    }

    internal static byte[] MergeSummonPredictiveClips(byte[] source, IReadOnlyDictionary<int, byte[]> decoded,
        YasMotionTransfer.FaceRig rig, CancellationToken token)
    {
        var clips = IsolateSummonPredictiveClips(source, rig.Names.Length, token);
        if (!clips.Select(c => c.Index).Order().SequenceEqual(decoded.Keys.Order()))
            throw new InvalidDataException("Incomplete predictive summon clip replacement.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8)) == 1)
        {
            ValidateSampledSummonPap(source, decoded[0], rig, clips[0].Frames, token);
            return decoded[0];
        }
        var original = ReadSummonContainer(source);
        var objects = original.Objects.Select(o => new Dictionary<string, object?>(o)).ToList();
        var schemas = new List<TagReader>();
        foreach (var clip in clips)
        {
            token.ThrowIfCancellationRequested();
            var bytes = decoded[clip.Index];
            ValidateSampledSummonPap(clip.Source, bytes, rig, clip.Frames, token);
            var replacement = ReadSummonContainer(bytes); schemas.Add(replacement.Reader);
            var replacementBinding = replacement.Objects[replacement.Bindings[0]];
            var binding = objects[original.Bindings[clip.Index]];
            objects[Convert.ToInt32(binding["animation"]) - 1] = replacement.Objects[Convert.ToInt32(replacementBinding["animation"]) - 1];
            binding["transformTrackToBoneIndices"] = replacementBinding["transformTrackToBoneIndices"];
        }
        var hk = SerializeSummonObjects(original, objects, schemas, token);
        var output = new byte[checked(original.Havok + hk.Length + source.Length - original.Timeline)];
        source.AsSpan(0, original.Havok).CopyTo(output); hk.CopyTo(output, original.Havok);
        source.AsSpan(original.Timeline).CopyTo(output.AsSpan(original.Havok + hk.Length));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22), original.Havok + hk.Length);
        ValidateMultiClipSummonDecode(source, output, rig, token);
        return output;
    }

    internal static void ValidateMultiClipSummonDecode(byte[] source, byte[] decoded, YasMotionTransfer.FaceRig rig, CancellationToken token)
    {
        var a = ReadSummonContainer(source); var b = ReadSummonContainer(decoded);
        if (a.Bindings.Length != b.Bindings.Length || !a.Bindings.SequenceEqual(b.Bindings) || a.Objects.Count != b.Objects.Count
            || !source.AsSpan(0, 22).SequenceEqual(decoded.AsSpan(0, 22))
            || !source.AsSpan(26, a.Havok - 26).SequenceEqual(decoded.AsSpan(26, b.Havok - 26))
            || !source.AsSpan(a.Timeline).SequenceEqual(decoded.AsSpan(b.Timeline)))
            throw new InvalidDataException("Decoded summon dimensions or bindings did not match.");
        var replaced = new HashSet<int>();
        foreach (var bindingIndex in a.Bindings)
        {
            token.ThrowIfCancellationRequested();
            var oldBinding = a.Objects[bindingIndex]; var newBinding = b.Objects[bindingIndex];
            var animationIndex = Convert.ToInt32(oldBinding["animation"]) - 1;
            var oldAnimation = a.Objects[animationIndex]; var newAnimation = b.Objects[animationIndex];
            if (oldAnimation.GetValueOrDefault("$class") as string != "hkaPredictiveCompressedAnimation") continue;
            if (newAnimation.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
                || newBinding.Count != oldBinding.Count
                || !SameSummonValue(oldAnimation.GetValueOrDefault("duration"), newAnimation.GetValueOrDefault("duration"))
                || !((object?[])oldBinding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).Order()
                    .SequenceEqual(((object?[])newBinding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).Order())
                || newAnimation.GetValueOrDefault("transforms") is not object?[] poses
                || poses.Length != checked(Convert.ToInt32(oldAnimation["numFrames"]) * Convert.ToInt32(oldAnimation["numberOfTransformTracks"]))
                || poses.Any(p => p is not float[] { Length: 12 } pose || pose.Any(v => !float.IsFinite(v))))
                throw new InvalidDataException("Decoded summon dimensions or bindings did not match.");
            foreach (var key in oldBinding.Keys.Where(k => k != "transformTrackToBoneIndices"))
                if (!newBinding.TryGetValue(key, out var value) || !SameSummonValue(oldBinding[key], value))
                    throw new InvalidDataException("Decoded summon dimensions or bindings did not match.");
            replaced.Add(bindingIndex); replaced.Add(animationIndex);
        }
        for (var index = 0; index < a.Objects.Count; index++)
            if (!replaced.Contains(index) && !SameSummonValue(a.Objects[index], b.Objects[index]))
                throw new InvalidDataException("An unrelated summon clip changed during decoding.");
        _ = ReadSummonPapWithFallback(decoded, rig, token);
    }

    private static bool SameSummonValue(object? a, object? b) => (a, b) switch
    {
        (float x, float y) => BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y),
        (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
        (float[] x, float[] y) => x.Length == y.Length && x.Zip(y).All(p => SameSummonValue(p.First, p.Second)),
        (object?[] x, object?[] y) => x.Length == y.Length && x.Zip(y).All(p => SameSummonValue(p.First, p.Second)),
        (Dictionary<string, object?> x, Dictionary<string, object?> y) => x.Count == y.Count && x.All(p => y.TryGetValue(p.Key, out var v) && SameSummonValue(p.Value, v)),
        _ => Equals(a, b),
    };

    private static byte[] SerializeSummonObjects(SummonContainer source, IReadOnlyList<Dictionary<string, object?>> objects,
        IReadOnlyList<TagReader> additions, CancellationToken token, SummonSchemaTemplate? trusted = null, string[]? additionRoots = null,
        bool retainExistingSchemas = false)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        if (trusted is not null) stream.Write(trusted.Prefix);
        else stream.Write(source.Source.AsSpan(source.Havok, source.Reader.ObjectStart));
        var schemas = (trusted?.Reader ?? source.Reader).Schemas.ToList();
        int Id(string name) => schemas.FindIndex(c => c?.Name == name);
        void Text(string text) { var bytes = Encoding.UTF8.GetBytes(text); WriteTagInt(writer, bytes.Length); writer.Write(bytes); }
        foreach (var addition in additions)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            void Ensure(string name)
            {
                if (!visited.Add(name)) return;
                var schema = addition.Schemas.SingleOrDefault(c => c?.Name == name) ?? throw new InvalidDataException("Unsupported summon clip schema.");
                var parentName = schema.Parent == 0 ? null : addition.Schemas[schema.Parent]!.Name;
                if (parentName is not null) Ensure(parentName);
                var id = Id(name);
                if (id >= 0)
                {
                    // Combined editing retains the source's native schema for
                    // existing classes. New sampled objects must survive exact
                    // full-object readback against it in MergeCombinedEditing.
                    if(retainExistingSchemas)return;
                    var old = schemas[id]!;
                    if (old.Version != schema.Version || !old.Fields.SequenceEqual(schema.Fields)
                        || (old.Parent == 0 ? null : schemas[old.Parent]!.Name) != parentName)
                        throw new InvalidDataException("Unsupported summon clip schema.");
                }
                else
                {
                    if (schemas.Count > 256) throw new InvalidDataException("Too many classes.");
                    var mapped = schema with { Parent = parentName is null ? 0 : Id(parentName) }; schemas.Add(mapped);
                    WriteTagInt(writer, 2); Text(mapped.Name); WriteTagInt(writer, mapped.Version); WriteTagInt(writer, mapped.Parent); WriteTagInt(writer, mapped.Fields.Count);
                    foreach (var field in mapped.Fields)
                    {
                        Text(field.Name); WriteTagInt(writer, field.Type);
                        if ((field.Type & 32) != 0) WriteTagInt(writer, field.Tuple);
                        if ((field.Type & 15) is 8 or 9) Text(field.Class);
                    }
                }
                foreach (var field in schema.Fields.Where(f => (f.Type & 15) is 8 or 9)) Ensure(field.Class);
            }
            foreach (var name in additionRoots ?? ["hkaInterleavedUncompressedAnimation"]) Ensure(name);
        }
        List<Field> Fields(int id, int depth = 0)
        {
            if (depth > 32 || id < 1 || id >= schemas.Count) throw new InvalidDataException("Invalid class hierarchy.");
            var schema = schemas[id]!;
            return [.. schema.Parent == 0 ? [] : Fields(schema.Parent, depth + 1), .. schema.Fields];
        }
        List<Field> Mask(int id, Dictionary<string, object?> values)
        {
            var fields = Fields(id); var mask = new byte[(fields.Count + 7) / 8];
            for (var i = 0; i < fields.Count; i++) if (values.ContainsKey(fields[i].Name)) mask[i / 8] |= (byte)(1 << (i % 8));
            writer.Write(mask); return fields.Where(f => values.ContainsKey(f.Name)).ToList();
        }
        void Value(Field field, object? value, int depth = 0)
        {
            if (depth > 32) throw new InvalidDataException("Tag complexity limit reached.");
            token.ThrowIfCancellationRequested();
            var type = field.Type & 15;
            if ((field.Type & 16) != 0)
            {
                if (type == 1) { var bytes = (byte[])value!; WriteTagInt(writer, bytes.Length); writer.Write(bytes); return; }
                var array = (object?[])value!; WriteTagInt(writer, array.Length);
                if (type == 2) WriteTagInt(writer, 4);
                if (type == 9)
                {
                    var first = array.Length == 0 ? new Dictionary<string, object?>() : (Dictionary<string, object?>)array[0]!;
                    var fields = Mask(Id(field.Class), first);
                    foreach (var child in fields)
                    {
                        if (child.Type == 2) WriteTagInt(writer, 4);
                        foreach (var item in array) Value(child, ((Dictionary<string, object?>)item!)[child.Name], depth + 1);
                    }
                }
                else foreach (var item in array) Value(field with { Type = type }, item, depth + 1);
                return;
            }
            if ((field.Type & 32) != 0)
            {
                var tuple = (object?[])value!; if (tuple.Length != field.Tuple) throw new InvalidDataException("Unsupported summon clip schema.");
                if (type == 2) WriteTagInt(writer, 4);
                foreach (var item in tuple) Value(field with { Type = type }, item, depth + 1);
                return;
            }
            switch (type)
            {
                case 0: break;
                case 1: writer.Write(Convert.ToByte(value)); break;
                case 2: case 8: WriteTagInt(writer, Convert.ToInt32(value)); break;
                case 3: writer.Write((float)value!); break;
                case >= 4 and <= 7: foreach (var scalar in (float[])value!) writer.Write(scalar); break;
                case 9:
                    var embedded = (Dictionary<string, object?>)value!;
                    foreach (var child in Mask(Id(field.Class), embedded)) Value(child, embedded[child.Name], depth + 1);
                    break;
                case 10: Text((string)value!); break;
                default: throw new InvalidDataException("Unsupported tag field.");
            }
        }
        foreach (var obj in objects)
        {
            token.ThrowIfCancellationRequested();
            var id = Id((string)obj["$class"]!); WriteTagInt(writer, 4); WriteTagInt(writer, id);
            foreach (var field in Mask(id, obj)) Value(field, obj[field.Name]);
            if (stream.Length > 64 * 1024 * 1024) throw new InvalidDataException("The summon exceeds the adjustment size limit.");
        }
        WriteTagInt(writer, 7);
        while ((source.Havok + stream.Length) % 4 != source.Timeline % 4) writer.Write((byte)0);
        return stream.ToArray();
    }
}
