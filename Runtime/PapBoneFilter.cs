using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal const int AnimationEditTransformLimit = 1_000_000;
    internal const int AnimationEditFrameLimit = 18001;
    internal const int AnimationEditValueLimit = 16_000_000;
    internal const int AnimationEditByteLimit = 64 * 1024 * 1024;
    internal static YasMotionTransfer.FaceRig ReadBoneFilterRig(byte[] bytes) => ReadSkeletonRig(bytes, primary: false);
    internal static YasMotionTransfer.FaceRig ReadEditingRig(byte[] bytes, string binding, string model)
        => ReadSkeletonRig(bytes, primary: false, binding: binding, model: model);

    internal static byte[] PrepareEditingSkeleton(byte[] bytes, string binding, string model)
    {
        var rig = ReadEditingRig(bytes, binding, model);
        var offset = bytes.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        var reader = new TagReader(bytes[offset..]); var objects = reader.Read();
        bool Matches(Dictionary<string, object?> value) => value.GetValueOrDefault("$class") as string == "hkaSkeleton"
            && value.GetValueOrDefault("bones") is object?[] bones
            && bones.Select(b => (string)((Dictionary<string, object?>)b!)["name"]!).SequenceEqual(rig.Names)
            && ((object?[])value["parentIndices"]!).Select(Convert.ToInt32).SequenceEqual(rig.Parents)
            && ((object?[])value["referencePose"]!).Cast<float[]>().SelectMany(p => p).SequenceEqual(rig.Rest.SelectMany(p => p));
        var container = objects.FindIndex(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer");
        // Managed editing also accepts standalone single-rig skeleton definitions.
        if (container < 0 && objects.Count(o => o.GetValueOrDefault("$class") as string == "hkaSkeleton") == 1) return bytes;
        if (container < 0 || objects[container].GetValueOrDefault("skeletons") is not object?[] references)
            throw new InvalidDataException("The reference skeleton container is unavailable.");
        if (references.Any(r => Convert.ToInt32(r) > 0 && Convert.ToInt32(r) <= objects.Count && Matches(objects[Convert.ToInt32(r) - 1]))) return bytes;
        var selected = objects.FindIndex(Matches);
        if (selected < 0 || selected + 1 >= 64 || references.Length != 1
            || !reader.PerObjectFields[container].TryGetValue("skeletons", out var field) || field.Length != 2
            || bytes[offset + field.Offset] != 2)
            throw new InvalidDataException("The matching auxiliary rig cannot be selected safely in this skeleton container.");
        // Change only the private sampling copy's object reference, never the game or mod skeleton.
        var copy = bytes.ToArray(); copy[offset + field.Offset + 1] = (byte)((selected + 1) * 2); return copy;
    }
    internal static YasMotionTransfer.FaceRig ReadSummonRig(byte[] bytes) => ReadSkeletonRig(bytes, primary: false, allowMultipleRoots: true);

    internal static YasMotionTransfer.FaceRig ReadBoneSamplingRig(byte[] bytes, bool face)
    {
        // Body skeletons vary by race. Use their reviewed dimensions rather than
        // requiring the 167-bone retarget reference for every animation.
        var rig = ReadBoneFilterRig(bytes);
        if (face && rig.Names.Length != 80)
            throw new InvalidDataException("This compressed face skeleton layout cannot currently be sampled.");
        return rig;
    }

    // Pinned body references can contain auxiliary rigs. Match the native sampler's
    // Skeletons[0] explicitly; ordinary bone filtering still requires one rig.
    internal static YasMotionTransfer.FaceRig ReadPrimaryBodyRig(byte[] bytes) => ReadSkeletonRig(bytes, primary: true);
    internal static YasMotionTransfer.FaceRig ReadSamplingSafetyRig(byte[] bytes) => ReadSkeletonRig(bytes, primary: true, allowMultipleRoots: true);

    internal static int EditingFrameCount(byte[] bytes, DiagnosticPap info, YasMotionTransfer.FaceRig rig, bool face, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var motion = info.Motions.Single();
        int frames;
        if (motion.Codec == "hkaSplineCompressedAnimation")
        {
            if (!face && IsReportedSparseSplineEditing(info))
            {
                var expected=CompactBodyEditingRig(info.DeclaredModel);
                if (!rig.Names.SequenceEqual(expected.Names)||!rig.Parents.SequenceEqual(expected.Parents)
                    ||!rig.Rest.SelectMany(p=>p).SequenceEqual(expected.Rest.SelectMany(p=>p)))
                    throw new InvalidDataException("This sparse spline requires its verified C0101 editing reference.");
            }
            frames = SplineBodyFrameCount(bytes, info, token, rig.Names.Length);
        }
        else if (motion.Codec == "hkaPredictiveCompressedAnimation")
        {
            if (face && rig.Names.Length != 80) throw new InvalidDataException("This facial skeleton layout is not supported for compressed animation editing yet.");
            if (!face && IsCompactBodyEditing(info))
            {
                var expected = CompactBodyEditingRig(info.DeclaredModel);
                if (!rig.Names.SequenceEqual(expected.Names) || !rig.Parents.SequenceEqual(expected.Parents)
                    || !rig.Rest.SelectMany(p => p).SequenceEqual(expected.Rest.SelectMany(p => p)))
                    throw new InvalidDataException($"The compact animation requires its verified {info.DeclaredModel} body reference.");
                frames = PrepareCompactBodyEditing(bytes, token).Frames;
            }
            else frames = face ? PredictiveFaceFrameCount(bytes, info) : PredictiveRigFrameCount(bytes, info, rig.Names.Length);
        }
        else
        {
            var pap = ReadYasPap(bytes, AnimationEditValueLimit);
            var poses = pap.Animation.GetValueOrDefault("transforms") as object?[];
            if (pap.Blend != 0 || poses is null || pap.Indices.Length == 0 || poses.Length == 0 || poses.Length % pap.Indices.Length != 0
                || pap.Indices.Distinct().Count() != pap.Indices.Length || pap.Indices.Any(b => b < 0)
                || Convert.ToInt32(pap.Animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0)
                throw new InvalidDataException("This animation contains unsupported transform or float tracks.");
            frames = poses.Length / pap.Indices.Length;
            if (poses.Any(p => p is not float[] { Length: 12 } values || values.Any(v => !float.IsFinite(v))))
                throw new InvalidDataException("This animation contains invalid bone transforms.");
        }
        if (frames > AnimationEditFrameLimit || (long)frames * motion.Tracks > AnimationEditTransformLimit)
            throw new InvalidDataException("This animation exceeds the editing sampling limit.");
        return frames;
    }

    private static YasMotionTransfer.FaceRig ReadSkeletonRig(byte[] bytes, bool primary, bool allowMultipleRoots = false,
        string? binding = null, string? model = null)
    {
        if (bytes.Length is < 16 or > 2 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("blks"u8))
            throw new InvalidDataException("Unsupported animation skeleton.");
        var offset = bytes.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        if (offset < 16) throw new InvalidDataException("Unsupported skeleton encoding.");
        var objects = new TagReader(bytes.AsSpan(offset).ToArray()).Read();
        var skeletons = objects.Where(item => item.GetValueOrDefault("$class") as string == "hkaSkeleton").ToArray();
        Dictionary<string, object?> skeleton;
        if (primary)
        {
            var container = objects.Single(item => item.GetValueOrDefault("$class") as string == "hkaAnimationContainer");
            var references = container.GetValueOrDefault("skeletons") as object?[] ?? [];
            var index = references.Length > 0 ? Convert.ToInt32(references[0]) - 1 : -1;
            if (index < 0 || index >= objects.Count || objects[index].GetValueOrDefault("$class") as string != "hkaSkeleton")
                throw new InvalidDataException("The primary body skeleton could not be identified.");
            skeleton = objects[index];
        }
        else
        {
            var candidates = skeletons;
            if (candidates.Length > 1 && binding is not null)
            {
                var named = candidates.Where(s => string.Equals(s.GetValueOrDefault("name") as string, binding, StringComparison.Ordinal)).ToArray();
                if (named.Length == 0 && model is not null)
                    named = candidates.Where(s => string.Equals(s.GetValueOrDefault("name") as string, model, StringComparison.OrdinalIgnoreCase)).ToArray();
                var namedRigMatch = named.Length > 0;
                // Human exports can name the binding after the model/root rather
                // than the rig. Require that exact convention and the container's
                // unique active skeleton; never infer this from track/bone counts.
                var modelRootBinding = named.Length == 0 && model is {Length:5}
                    && (model[0] is 'c' or 'C') && ushort.TryParse(model.AsSpan(1),out var humanModel)
                    && humanModel is >=101 and <=1801 && humanModel%100==1
                    && binding.Equals($"{model}_0:mdl:n_root",StringComparison.OrdinalIgnoreCase);
                // Native emotes use n_root; human animation exports also use
                // Reference as an unqualified body binding. The
                // supplied human-model skeleton must explicitly identify one
                // active matching body rig; root names or dimensions alone do
                // not establish which mapper/reference rig should be edited.
                var genericRootBinding = named.Length == 0 && binding is "n_root" or "Reference" && model is {Length:5}
                    && (model[0] is 'c' or 'C') && ushort.TryParse(model.AsSpan(1),out var genericModel)
                    && genericModel is >=101 and <=1801 && genericModel%100==1;
                if(modelRootBinding)
                    named=candidates.Where(s=>s.GetValueOrDefault("name") as string=="skeleton"
                        && s.GetValueOrDefault("bones") is object?[]{Length:>0} bones
                        && bones[0] is Dictionary<string,object?> root&&root.GetValueOrDefault("name") as string=="n_root").ToArray();
                if (named.Length == 0)
                    named = candidates.Where(s => s.GetValueOrDefault("bones") is object?[] { Length: > 0 } bones
                        && bones[0] is Dictionary<string, object?> root && root.GetValueOrDefault("name") as string == (genericRootBinding ? "n_root" : binding)).ToArray();
                // Exporters sometimes include identical copies of a named rig.
                // Accept those only when every bone, parent and neutral transform agrees.
                bool Equivalent(Dictionary<string, object?> a, Dictionary<string, object?> b)
                    => ((object?[])a["bones"]!).Select(v => (string)((Dictionary<string, object?>)v!)["name"]!)
                        .SequenceEqual(((object?[])b["bones"]!).Select(v => (string)((Dictionary<string, object?>)v!)["name"]!))
                    && ((object?[])a["parentIndices"]!).SequenceEqual((object?[])b["parentIndices"]!)
                    && ((object?[])a["referencePose"]!).Cast<float[]>().SelectMany(p => p)
                        .SequenceEqual(((object?[])b["referencePose"]!).Cast<float[]>().SelectMany(p => p));
                candidates = !modelRootBinding && !genericRootBinding && named.Length > 1 && named.Skip(1).All(s => Equivalent(named[0], s)) ? [named[0]] : named;
                if (modelRootBinding || genericRootBinding || candidates.Length > 1 && namedRigMatch)
                {
                    // Stock skeleton files also contain mapper/reference rigs with
                    // the same generic name. The animation container explicitly
                    // identifies the active rig; do not treat those unused copies
                    // as equally eligible, or select the first object by position.
                    var containers = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer").ToArray();
                    if (containers.Length == 1 && containers[0].GetValueOrDefault("skeletons") is object?[] references)
                    {
                        var active = references.Select(Convert.ToInt32).Distinct()
                            .Where(i => i > 0 && i <= objects.Count).Select(i => objects[i - 1])
                            .Where(candidates.Contains).ToArray();
                        if (active.Length == 1 || modelRootBinding || genericRootBinding) candidates = active;
                    }
                    else if(modelRootBinding||genericRootBinding)candidates=[];
                }
            }
            if (candidates.Length != 1) throw new InvalidDataException("The reference skeleton contains multiple rigs, but no unique rig matches this animation's binding. Editing is unavailable to avoid changing the wrong bones.");
            skeleton = candidates[0];
        }
        var names = ((object?[])skeleton["bones"]!).Select(value => (string)((Dictionary<string, object?>)value!)["name"]!).ToArray();
        if (binding is not null && skeleton.GetValueOrDefault("floatSlots") is object?[] { Length: > 0 })
            throw new InvalidDataException("This reference skeleton contains float channels that are not supported for animation editing yet.");
        var parents = ((object?[])skeleton["parentIndices"]!).Select(Convert.ToInt32).ToArray();
        var rest = ((object?[])skeleton["referencePose"]!).Select(value => (float[])value!).ToArray();
        if (names.Length is < 2 or > 512 || parents.Length != names.Length || rest.Length != names.Length
            || names.Distinct().Count() != names.Length || parents[0] != -1
            || parents.Skip(1).Select((parent, index) => parent < (allowMultipleRoots ? -1 : 0) || parent > index).Any(value => value)
            || rest.Any(pose => pose.Length != 12 || pose.Any(value => !float.IsFinite(value))))
            throw new InvalidDataException("The animation skeleton has an unsupported bone layout.");
        return new(ModScanner.Hash(bytes), names, parents, rest);
    }

    internal static byte[] FilterAnimationBones(byte[] bytes, YasMotionTransfer.FaceRig rig, IReadOnlySet<string> selected,
        BoneFilterMode mode, object?[]? sampled = null, int[]? sampledBones = null)
    {
        if (!Enum.IsDefined(mode) || selected.Any(name => !rig.Names.Contains(name)))
            throw new InvalidDataException("The bone filter does not match this animation skeleton.");
        var pap = ReadYasPap(bytes, AnimationEditValueLimit, allowPredictivePadding: sampled is not null);
        var poses = sampled ?? pap.Animation.GetValueOrDefault("transforms") as object?[];
        var bones = sampledBones ?? pap.Indices;
        if (pap.Blend != 0 || poses is null || bones.Length == 0 || poses.Length == 0 || poses.Length % bones.Length != 0
            || bones.Distinct().Count() != bones.Length || bones.Any(bone => bone < 0)
            || sampled is null && pap.Animation.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
            || Convert.ToInt32(pap.Animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0)
            throw new InvalidDataException("This animation format cannot currently be bone-filtered.");
        var frames = poses.Length / bones.Length;
        if (frames > AnimationEditFrameLimit || poses.Length > AnimationEditTransformLimit) throw new InvalidDataException("This animation exceeds the bone-filter size limit.");
        bool IsSelected(int bone) => bone < rig.Names.Length && selected.Contains(rig.Names[bone]);
        var tracks = bones.Select((bone, track) => (bone, track)).Where(item => mode == BoneFilterMode.HoldNeutral || !IsSelected(item.bone));
        if (mode == BoneFilterMode.HoldNeutral)
            tracks = tracks.Concat(Enumerable.Range(0, rig.Names.Length).Where(bone => IsSelected(bone) && !bones.Contains(bone)).Select(bone => (bone, track: -1)));
        var retained = tracks.OrderBy(item => item.bone).ToArray();
        if (retained.Length == 0) throw new InvalidDataException("Keep at least one animated bone when removing tracks.");
        if ((long)retained.Length * frames > AnimationEditTransformLimit) throw new InvalidDataException("The selected neutral bones exceed the animation size limit.");
        var motion = retained.ToDictionary(item => item.bone, item => Enumerable.Range(0, frames).Select(frame =>
            mode == BoneFilterMode.HoldNeutral && IsSelected(item.bone)
                ? rig.Rest[item.bone] : (float[])poses[frame * bones.Length + item.track]!).ToArray());
        var result = WriteSampledPap(bytes, InspectDiagnostic(bytes, AnimationEditValueLimit, allowPredictivePadding: sampled is not null),
            retained.Select(item => item.bone).ToArray(), motion, frames, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)), pap.BindingName,
            verificationValueLimit: AnimationEditValueLimit);
        return result;
    }
}
