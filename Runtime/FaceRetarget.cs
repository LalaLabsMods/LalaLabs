namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // A five-minute, 30 FPS face has at most 9,001 frames and 80 bones.
    // Keep all lip-sync paths within this exact, bounded face-sized budget.
    internal const int LipSyncFrameLimit = 9001;
    internal const int LipSyncDurationLimit = (LipSyncFrameLimit - 1) / 30;
    internal const int LipSyncTransformLimit = LipSyncFrameLimit * 80;
    internal const int LipSyncValueLimit = 12_000_000;
    internal const int LipSyncByteLimit = 40 * 1024 * 1024;
    internal static byte[] PrepareExistingLipMouth(byte[] bytes, YasMotionTransfer.FaceRig rig, string bindingName,
        object?[]? sampled = null, int[]? sampledBones = null)
    {
        if (bytes.Length > LipSyncByteLimit || rig.Names.Length != 80)
            throw new InvalidDataException("Unsupported existing lip-sync dimensions.");
        var pap = ReadYasPap(bytes, LipSyncValueLimit, allowPredictivePadding: sampled is not null);
        var poses = sampled ?? pap.Animation.GetValueOrDefault("transforms") as object?[];
        var indices = sampledBones ?? pap.Indices;
        if (pap.Blend != 0 || poses is null || indices.Length == 0 || poses.Length == 0 || poses.Length % indices.Length != 0
            || indices.Distinct().Count() != indices.Length || indices.Any(bone => bone < 0 || bone >= rig.Names.Length)
            || sampled is null && pap.Animation.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation")
            throw new InvalidDataException("This existing lip sync needs an unsupported animation format.");
        var frames = poses.Length / indices.Length;
        var tracks = indices.Select((bone, index) => (bone, index)).Where(item => IsMouthBone(rig.Names[item.bone])).OrderBy(item => item.bone).ToArray();
        if (tracks.Length == 0 || frames > LipSyncFrameLimit || (long)frames * tracks.Length > LipSyncTransformLimit)
            throw new InvalidDataException("Unsupported existing mouth animation dimensions.");
        var motion = tracks.ToDictionary(item => item.bone,
            item => Enumerable.Range(0, frames).Select(frame => (float[])poses[frame * indices.Length + item.index]!).ToArray());
        return WriteSampledPap(bytes, InspectDiagnostic(bytes, LipSyncValueLimit, allowPredictivePadding: sampled is not null),
            tracks.Select(item => item.bone).ToArray(), motion, frames, LalafellFaceModel(bindingName), bindingName,verificationValueLimit:LipSyncValueLimit);
    }

    internal static byte[] AddLipSyncExpression(byte[] bytes, YasMotionTransfer.FaceRig rig,
        int[] expressionBones, object?[] expressionPose, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > LipSyncByteLimit || rig.Names.Length != 80 || expressionBones.Length != expressionPose.Length
            || expressionBones.Distinct().Count() != expressionBones.Length || expressionBones.Any(bone => bone < 0 || bone >= rig.Names.Length))
            throw new InvalidDataException("Unsupported lip-sync expression dimensions.");
        if (HasSegmentedLipIdentity(bytes) && BitConverter.ToUInt16(bytes, 8) > 1)
            return AddSegmentedLipExpression(bytes, rig, expressionBones, expressionPose, token);
        var pap = ReadYasPap(bytes, valueLimit: LipSyncValueLimit);
        if (pap.Blend != 0 || pap.Animation.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
            || pap.Animation.GetValueOrDefault("transforms") is not object?[] poses || pap.Indices.Length == 0
            || poses.Length % pap.Indices.Length != 0 || poses.Length == 0
            || pap.Indices.Any(bone => bone < 0 || bone >= rig.Names.Length || !IsMouthBone(rig.Names[bone]))
            || pap.Indices.Distinct().Count() != pap.Indices.Length)
            throw new InvalidDataException("Expression replacement supports mouth only mode");
        var protectedBones = Enumerable.Range(0, rig.Names.Length).Where(bone => IsMouthBone(rig.Names[bone])).ToHashSet();
        foreach (var mouth in protectedBones.ToArray())
            for (var parent = rig.Parents[mouth]; parent >= 0; parent = rig.Parents[parent]) protectedBones.Add(parent);
        var upper = expressionBones.Select((bone, index) => (bone, index))
            .Where(item => !protectedBones.Contains(item.bone) && !rig.Names[item.bone].StartsWith("j_f_noanim", StringComparison.Ordinal))
            .ToArray();
        if (upper.Length == 0) throw new InvalidDataException("This expression has no upper-face controls to apply.");
        var frames = poses.Length / pap.Indices.Length;
        var bones = pap.Indices.Concat(upper.Select(item => item.bone)).Order().ToArray();
        if (frames > LipSyncFrameLimit || (long)frames * bones.Length > LipSyncTransformLimit) throw new InvalidDataException("The combined face exceeds the expression size limit.");
        var motion = new Dictionary<int, float[][]>();
        for (var track = 0; track < pap.Indices.Length; track++)
        {
            token.ThrowIfCancellationRequested();
            motion[pap.Indices[track]] = Enumerable.Range(0, frames).Select(frame => (float[])poses[frame * pap.Indices.Length + track]!).ToArray();
        }
        foreach (var (bone, index) in upper)
        {
            if (expressionPose[index] is not float[] { Length: 12 } pose || !pose.All(float.IsFinite))
                throw new InvalidDataException("The expression contains an invalid facial pose.");
            // Hold the expression throughout the authored lip-sync timeline.
            motion[bone] = Enumerable.Repeat(pose, frames).ToArray();
        }
        return WriteSampledPap(bytes, InspectDiagnostic(bytes, LipSyncValueLimit), bones, motion, frames,
            targetModel: LalafellFaceModel(pap.BindingName), bindingName: pap.BindingName,verificationValueLimit:LipSyncValueLimit);
    }

    internal static YasMotionTransfer.FaceRig ReadFaceRig(byte[] bytes)
    {
        if (bytes.Length > 1024 * 1024 || bytes.Length < 16 || !bytes.AsSpan(0, 4).SequenceEqual("blks"u8))
            throw new InvalidDataException("Unsupported face skeleton file.");
        var offset = bytes.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        if (offset < 0) throw new InvalidDataException("Unsupported face skeleton encoding.");
        var objects = new TagReader(bytes.AsSpan(offset).ToArray()).Read();
        var rig = objects.Single(item => item.GetValueOrDefault("$class") as string == "hkaSkeleton");
        var names = ((object?[])rig["bones"]!).Select(value =>
            (string)((Dictionary<string, object?>)value!)["name"]!).ToArray();
        var parents = ((object?[])rig["parentIndices"]!).Select(Convert.ToInt32).ToArray();
        var rest = ((object?[])rig["referencePose"]!).Select(value => (float[])value!).ToArray();
        if (names.Length is < 2 or > 256 || parents.Length != names.Length || rest.Length != names.Length
            || names[0] != "j_kao" || names.Distinct().Count() != names.Length
            || parents[0] != -1 || parents.Skip(1).Select((parent, index) => parent < 0 || parent > index).Any(value => value))
            throw new InvalidDataException("Unsupported facial bone hierarchy.");
        return new(ModScanner.Hash(bytes), names, parents, rest);
    }
internal static byte[] RetargetFace(byte[] bytes, YasMotionTransfer.FaceRig source, YasMotionTransfer.FaceRig target,
        string targetBinding, bool shapeCorrection, bool mouthOnly = false, object?[]? sampled = null, int[]? sampledBones = null,
        bool lipSync = false, float mouthOpening = .7f, float outerLipFollow = .3f)
{throw new InvalidDataException("Unsupported animation.");}private static ushort LalafellFaceModel(string binding) => binding.StartsWith("c1201f", StringComparison.Ordinal) ? (ushort)1201
        : binding.StartsWith("c1101f", StringComparison.Ordinal) ? (ushort)1101
        : throw new InvalidDataException("The facial binding must identify a male or female Lalafell skeleton.");

    internal static bool IsMouthBone(string name) => name.Contains("lip", StringComparison.Ordinal)
        || name is "j_ago" or "j_f_ago" or "j_f_dago" or "j_f_hagukiup" or "j_f_hagukidn"
        || name.StartsWith("j_f_bero_", StringComparison.Ordinal);

    internal static bool IsLipSyncClip(byte[] bytes)
    {
        if (bytes.Length > LipSyncByteLimit) return false;
        try
        {
            if (bytes.Length < 26 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001
                || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8)) != 1 || bytes[12] != 0 || bytes[13] != 0) return false;
            var start = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
            var end = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
            if (start < 26 || end < start || end > bytes.Length) return false;
            var objects = new TagReader(bytes.AsSpan(start, end - start).ToArray(), skipByteArrays: true,
                allowPredictivePadding: true, metadataOnly: true).Read();
            var animation = objects.SingleOrDefault(o => o.ContainsKey("duration"));
            if (animation is null || Convert.ToSingle(animation.GetValueOrDefault("duration") ?? 0) < 10) return false;
            var tracks = Convert.ToInt32(animation.GetValueOrDefault("numberOfTransformTracks") ?? 0);
            if (tracks is < 1 or > 80) return false;
            return animation.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation"
                || animation.GetValueOrDefault("transforms") is MotionArrayCount count && count.Count >= tracks * 30;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or KeyNotFoundException or InvalidCastException) { return false; }
    }
}

