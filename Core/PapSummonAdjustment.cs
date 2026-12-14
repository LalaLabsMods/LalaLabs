using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record SummonReference(int Model, int Body, int Variant);

    internal static SummonReference[] SummonTimelineReferences(byte[] bytes, int count)
    {
        if (count is < 1 or > 128) throw new InvalidDataException("Invalid summon timeline count.");
        var result = new HashSet<SummonReference>();
        var position = 0;
        for (var index = 0; index < count; index++)
        {
            while (index > 0 && position < bytes.Length && bytes[position] == 0) position++;
            if (position > bytes.Length - 12 || !bytes.AsSpan(position, 4).SequenceEqual("TMLB"u8))
                throw new InvalidDataException("Invalid summon timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(position + 4));
            if (size < 12 || size > bytes.Length - position) throw new InvalidDataException("Invalid summon timeline size.");
            var timeline = bytes.AsSpan(position, size).ToArray();
            var chunks = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8));
            if (chunks is < 0 or > 4096) throw new InvalidDataException("Invalid summon timeline item count.");
            var offset = 12;
            for (var item = 0; item < chunks; item++)
            {
                if (offset > size - 8) throw new InvalidDataException("Truncated summon timeline item.");
                var length = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(offset + 4));
                if (length < 8 || length > size - offset) throw new InvalidDataException("Invalid summon timeline item size.");
                if (timeline.AsSpan(offset, 4).SequenceEqual("C198"u8))
                {
                    if (length != 40) throw new InvalidDataException("Unsupported summon instruction.");
                    var model = BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(offset + 32));
                    var body = BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(offset + 34));
                    var variant = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(offset + 36));
                    if (model > 0 && body > 0) result.Add(new(model, body, variant));
                }
                offset += length;
            }
            position += size;
        }
        return result.ToArray();
    }

    private sealed record SummonClip(int[] Bones, object?[] Poses, int Frames,
        Dictionary<string, ByteSpan> BindingFields, Dictionary<string, ByteSpan> AnimationFields,
        Dictionary<string, object?>? Spline = null);
    private sealed record SummonPap(int Havok, int Timeline, TagReader Reader, SummonClip[] Clips, int[] RepairedBones);

    private static int[] SummonRoots(YasMotionTransfer.FaceRig rig)
    {
        if (rig.Names.Length is < 2 or > 512 || rig.Parents.Length != rig.Names.Length || rig.Rest.Length != rig.Names.Length
            || rig.Names.Distinct(StringComparer.Ordinal).Count() != rig.Names.Length)
            throw new InvalidDataException("The summon skeleton has an invalid bone layout.");
        var roots = Enumerable.Range(0, rig.Names.Length).Where(b => rig.Parents[b] == -1).ToArray();
        var named = Array.IndexOf(rig.Names, "n_root");
        if (roots.Length == 0 || named >= 0 && !roots.Contains(named))
            throw new InvalidDataException("The summon has no valid root hierarchy.");
        var rootSet = roots.ToHashSet();
        foreach (var bone in Enumerable.Range(0, rig.Names.Length))
        {
            var current = bone;
            var steps = 0;
            while (!rootSet.Contains(current))
            {
                if (current < 0 || current >= rig.Names.Length || ++steps > rig.Names.Length)
                    throw new InvalidDataException("The summon hierarchy contains invalid parents or cycles.");
                current = rig.Parents[current];
            }
        }
        // Prefer the named/single root as before. If neither covers the whole
        // skeleton, a validated forest can still be resized as one coordinated change.
        return roots;
    }

    private static SummonPap ReadSummonPap(byte[] bytes, YasMotionTransfer.FaceRig rig)
        => ReadSummonPapWithFallback(bytes, rig, default);

    private static SummonPap ReadSummonPapWithFallback(byte[] bytes, YasMotionTransfer.FaceRig rig, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return ReadSummonPapCore(bytes, rig, false, token); }
        catch (InvalidDataException ex) when (SummonFailureEvidence(ex, "SummonValidation")["Code"]?.GetValue<string>() == "NonFiniteFloat")
        { return ReadSummonPapCore(bytes, rig, true, token); }
    }

    private static SummonPap ReadSummonPapCore(byte[] bytes, YasMotionTransfer.FaceRig rig, bool repairInvalidLeaves, CancellationToken token)
    {
        _ = SummonRoots(rig);
        if (bytes.Length is < 78 or > 64 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001 || bytes[12] != 3 || bytes[13] != 0)
            throw new InvalidDataException("This summon needs a supported weapon animation format.");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
        var info = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
        var hk = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
        var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
        if (count is < 1 or > 128 || info < 26 || (long)info + count * 40 > hk || hk > end || end > bytes.Length - 12
            || !bytes.AsSpan(end, 4).SequenceEqual("TMLB"u8)) throw new InvalidDataException("Invalid summon PAP layout.");
        var reader = new TagReader(bytes.AsSpan(hk, end - hk).ToArray(), valueLimit: 12_000_000,
            diagnosticNonFiniteTransforms: repairInvalidLeaves);
        var objects = reader.Read();
        var bindings = objects.Select((value, index) => (value, index))
            .Where(o => o.value.GetValueOrDefault("$class") as string == "hkaAnimationBinding").ToArray();
        if (bindings.Length != count || objects.Count(o => o.ContainsKey("duration")) != count)
            throw new InvalidDataException("The summon clips do not match their skeleton or PAP header.");
        var clips = new List<SummonClip>(); var seen = new HashSet<int>(); var repaired = new HashSet<int>(); long total = 0;
        foreach (var (binding, index) in bindings)
        {
            token.ThrowIfCancellationRequested();
            var reference = Convert.ToInt32(binding.GetValueOrDefault("animation") ?? 0) - 1;
            if (reference < 0 || reference >= objects.Count || !seen.Add(reference))
                throw new InvalidDataException("Ambiguous summon animation references.");
            var animation = objects[reference];
            var spline = animation.GetValueOrDefault("$class") as string == "hkaSplineCompressedAnimation";
            if (animation.GetValueOrDefault("$class") as string is not ("hkaInterleavedUncompressedAnimation" or "hkaSplineCompressedAnimation")
                || Convert.ToInt32(binding.GetValueOrDefault("blendHint") ?? 0) != 0
                || Convert.ToInt32(animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0
                || animation.GetValueOrDefault("extractedMotion") is int extracted && extracted != 0
                || animation.GetValueOrDefault("annotationTracks") is object?[] { Length: > 0 })
                throw new InvalidDataException("This summon animation layout is not supported yet.");
            var bones = (binding.GetValueOrDefault("transformTrackToBoneIndices") as object?[] ?? []).Select(Convert.ToInt32).ToArray();
            var poses = animation.GetValueOrDefault("transforms") as object?[] ?? [];
            var frames = spline ? Convert.ToInt32(animation.GetValueOrDefault("numFrames") ?? 0) : bones.Length == 0 ? 0 : poses.Length / bones.Length;
            if (bones.Length == 0 || bones.Length != Convert.ToInt32(animation.GetValueOrDefault("numberOfTransformTracks") ?? 0)
                || bones.Distinct().Count() != bones.Length || bones.Any(b => b < 0 || b >= rig.Names.Length)
                || frames is < 1 or > 7201 || !spline && (poses.Length == 0 || poses.Length % bones.Length != 0)
                || string.IsNullOrWhiteSpace(binding.GetValueOrDefault("originalSkeletonName") as string)
                || poses.Any(p => p is not float[] { Length: 12 }))
                throw new InvalidDataException("The summon animation does not safely match its skeleton.");
            total += (long)(bones.Length + rig.Names.Length) * frames;
            if (total > 500_000) throw new InvalidDataException("The summon exceeds the adjustment size limit.");
            if (!spline && repairInvalidLeaves)
                foreach (var bone in RepairInvalidSummonLeaves(poses, bones, frames, rig, token)) repaired.Add(bone);
            if (poses.Any(p => ((float[])p!).Any(v => !float.IsFinite(v))))
                throw new InvalidDataException("The summon animation does not safely match its skeleton.");
            if (spline) _ = RewriteSummonSpline(animation, bones, bones, rig, false, new HashSet<int>(), default, token);
            clips.Add(new(bones, poses, frames, reader.PerObjectFields[index], reader.PerObjectFields[reference], spline ? animation : null));
        }
        return new(hk, end, reader, clips.ToArray(), repaired.Order().ToArray());
    }

    private static int[] RepairInvalidSummonLeaves(object?[] poses, int[] bones, int frames,
        YasMotionTransfer.FaceRig rig, CancellationToken token)
    {
        var repaired = new List<int>();
        for (var track = 0; track < bones.Length; track++)
        {
            token.ThrowIfCancellationRequested();
            var invalid = false;
            for (var frame = 0; frame < frames; frame++)
                if (((float[])poses[frame * bones.Length + track]!).Any(v => !float.IsFinite(v))) { invalid = true; break; }
            if (!invalid) continue;
            var bone = bones[track]; var rest = rig.Rest[bone];
            if (rig.Parents[bone] < 0 || rig.Parents.Contains(bone) || rest.Length != 12 || rest.Any(v => !float.IsFinite(v))
                || Math.Abs(rest.Skip(4).Take(4).Sum(v => (double)v * v) - 1) > .001
                || rest.Skip(8).Take(3).Any(v => Math.Abs(v) < .00001f))
                throw new InvalidDataException("The invalid summon track cannot use a leaf reference-pose fallback.");
            // Only a completely unusable track qualifies. Never overwrite good
            // authored frames, isolated bad channels, roots or parent motion.
            for (var frame = 0; frame < frames; frame++)
            {
                if ((frame & 255) == 0) token.ThrowIfCancellationRequested();
                var pose = (float[])poses[frame * bones.Length + track]!;
                if (!float.IsFinite(pose[3]) || !float.IsFinite(pose[11])
                    || Enumerable.Range(0, 12).Any(c => c is not (3 or 11) && float.IsFinite(pose[c])))
                    throw new InvalidDataException("The invalid summon track is not consistently unusable across all motion components and frames.");
            }
            for (var frame = 0; frame < frames; frame++) poses[frame * bones.Length + track] = rest.ToArray();
            repaired.Add(bone);
        }
        return repaired.ToArray();
    }

    internal static void ValidateSummonAdjustment(byte[] bytes, YasMotionTransfer.FaceRig rig) => ReadSummonPap(bytes, rig);

    internal static byte[] AdjustSummon(byte[] original, YasMotionTransfer.FaceRig rig, bool sizing, bool position,
        CancellationToken token = default, bool position2 = false, Action<int>? referencePoseRepaired = null,
        float sizeFactor = .5f, System.Numerics.Vector3? positionOffset = null)
    {
        var offset = positionOffset ?? new System.Numerics.Vector3(.5f, .5f, 0);
        SummonAdjustmentLimits.Validate(sizeFactor, offset);
        var pap = ReadSummonPapWithFallback(original, rig, token);
        if (!sizing && !position && !position2) return original.ToArray();
        var roots = SummonRoots(rig);
        if (roots.Length != 1 && (position || position2))
            throw new InvalidDataException("This multi-root summon supports sizing only; position adjustments need one shared root.");
        var rootBone = roots[0];
        // A desk/prop may have siblings of n_hara. Move every immediate branch
        // once so none of the separate pieces are left behind or double shifted.
        var branches = Enumerable.Range(0, rig.Names.Length).Where(b => rig.Parents[b] == rootBone).ToHashSet();
        var branchOffset = System.Numerics.Vector3.Zero;
        if (position2)
        {
            // Anchor the alternative offset to the reference root axes. It then
            // follows the authored root rotation without decoding/recompressing
            // spline quaternions or introducing discontinuities between clips.
            var root = rig.Rest[rootBone];
            var q = new System.Numerics.Quaternion(root[4], root[5], root[6], root[7]);
            if (Math.Abs(q.LengthSquared() - 1) > .001f || root.Skip(8).Take(3).Any(v => Math.Abs(v) < .00001f))
                throw new InvalidDataException("Position 2 cannot resolve this summon reference root transform.");
            branchOffset = System.Numerics.Vector3.Transform(new(.5f, .5f, 0), System.Numerics.Quaternion.Inverse(q))
                / new System.Numerics.Vector3(root[8], root[9], root[10]);
        }
        var edits = new List<Replacement>();
        foreach (var clip in pap.Clips)
        {
            var bones = clip.Bones.Concat(position ? new[] { rootBone } : []).Concat(position2 ? branches.Order() : []).Distinct().ToArray();
            var tracks = bones.Select(b => Array.IndexOf(clip.Bones, b)).ToArray();
            edits.Add(new(clip.BindingFields["transformTrackToBoneIndices"], Encode(w =>
            {
                WriteTagInt(w, bones.Length); WriteTagInt(w, 4);
                foreach (var bone in bones) WriteTagInt(w, bone);
            })));
            edits.Add(new(clip.AnimationFields["numberOfTransformTracks"], Encode(w => WriteTagInt(w, bones.Length))));
            if (clip.Spline is { } spline)
            {
                var shifted = position2 ? branches : position ? new HashSet<int> { rootBone } : [];
                var output = RewriteSummonSpline(spline, clip.Bones, bones, rig, sizing, shifted,
                    position2 ? branchOffset : offset, token, sizeFactor: sizeFactor);
                edits.Add(new(clip.AnimationFields["data"], Encode(w => { WriteTagInt(w, output.Data.Length); w.Write(output.Data); })));
                edits.Add(new(clip.AnimationFields["maskAndQuantizationSize"], Encode(w => WriteTagInt(w, bones.Length * 4))));
                foreach (var (key, values) in new[] { ("blockOffsets", output.BlockOffsets), ("floatBlockOffsets", output.FloatOffsets) })
                    edits.Add(new(clip.AnimationFields[key], Encode(w => { WriteTagInt(w, values.Length); WriteTagInt(w, 4); foreach (var value in values) WriteTagInt(w, value); })));
                continue;
            }
            edits.Add(new(clip.AnimationFields["transforms"], Encode(w =>
            {
                WriteTagInt(w, checked(bones.Length * clip.Frames));
                for (var frame = 0; frame < clip.Frames; frame++)
                {
                    token.ThrowIfCancellationRequested();
                    for (var track = 0; track < bones.Length; track++)
                    {
                        var bone = bones[track];
                        var pose = tracks[track] < 0 ? rig.Rest[bone] : (float[])clip.Poses[frame * clip.Bones.Length + tracks[track]]!;
                        for (var component = 0; component < 12; component++)
                        {
                            var value = pose[component];
                            // Geometry and reference poses are scaled separately; never multiply root scale as well.
                            if (sizing && component < 3) value *= sizeFactor;
                            if (position && bone == rootBone && component < 3)
                                value += component == 0 ? offset.X : component == 1 ? offset.Y : offset.Z;
                            if (position2 && branches.Contains(bone) && component < 3) value += component == 0 ? branchOffset.X : component == 1 ? branchOffset.Y : branchOffset.Z;
                            w.Write(value);
                        }
                    }
                }
            })));
        }
        using var hk = new MemoryStream(); var cursor = 0;
        foreach (var edit in edits.OrderBy(e => e.Span.Offset))
        {
            if (edit.Span.Offset < cursor || edit.Span.Offset + edit.Span.Length > pap.Reader.TagEnd)
                throw new InvalidDataException("Overlapping summon animation fields.");
            hk.Write(original.AsSpan(pap.Havok + cursor, edit.Span.Offset - cursor)); hk.Write(edit.Data);
            cursor = edit.Span.Offset + edit.Span.Length;
        }
        hk.Write(original.AsSpan(pap.Havok + cursor, pap.Reader.TagEnd - cursor));
        while ((pap.Havok + hk.Length) % 4 != pap.Timeline % 4) hk.WriteByte(0);
        var timeline = checked(pap.Havok + (int)hk.Length);
        var result = new byte[checked(timeline + original.Length - pap.Timeline)];
        original.AsSpan(0, pap.Havok).CopyTo(result); hk.ToArray().CopyTo(result, pap.Havok);
        original.AsSpan(pap.Timeline).CopyTo(result.AsSpan(timeline));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22), timeline);
        token.ThrowIfCancellationRequested();
        var verified = ReadSummonPapCore(result, rig, false, token);
        if (verified.Clips.Length != pap.Clips.Length || verified.Clips.Where((c, i) => c.Frames != pap.Clips[i].Frames).Any())
            throw new InvalidDataException("The adjusted summon failed validation.");
        foreach (var bone in pap.RepairedBones) referencePoseRepaired?.Invoke(bone);
        return result;
    }

    internal static byte[] ResizeSummonSkeleton(byte[] original, CancellationToken token = default, float sizeFactor = .5f)
    {
        SummonAdjustmentLimits.Validate(sizeFactor, default);
        var rig = ReadSummonRig(original);
        var offset = original.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        var reader = new TagReader(original.AsSpan(offset).ToArray()); reader.Read();
        if (!reader.ObjectFields.TryGetValue("hkaSkeleton.referencePose", out var field) || field.Offset < 0
            || field.Length < rig.Rest.Length * 48)
            throw new InvalidDataException("The summon reference pose cannot be resized safely.");
        var start = offset + field.Offset + field.Length - rig.Rest.Length * 48;
        var result = original.ToArray();
        for (var bone = 0; bone < rig.Rest.Length; bone++)
        {
            token.ThrowIfCancellationRequested();
            for (var axis = 0; axis < 3; axis++)
                BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(start + bone * 48 + axis * 4), rig.Rest[bone][axis] * sizeFactor);
        }
        var after = ReadSummonRig(result);
        if (!after.Names.SequenceEqual(rig.Names) || after.Rest.Where((pose, b) => pose.Where((v, c) => v != rig.Rest[b][c] * (c < 3 ? sizeFactor : 1)).Any()).Any())
            throw new InvalidDataException("The resized summon skeleton failed validation.");
        return result;
    }
}
