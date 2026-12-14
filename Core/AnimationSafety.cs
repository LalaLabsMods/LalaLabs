using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace LalaTrainer.Core;

public sealed record AnimationSafetyEvent(string Stage, string Outcome, string Code, string Reason,
    string InputHash, string? OutputHash = null, int? HighestBone = null, int? AvailableBones = null,
    string? Repair = null)
{
    public DateTimeOffset OccurredUtc { get; init; } = DateTimeOffset.UtcNow;
}

// Bounded, content-addressed evidence. Never retain names, paths or animation bytes.
public static class AnimationSafetyLog
{
    private static readonly AsyncLocal<List<AnimationSafetyEvent>?> Active = new();
    internal static IDisposable Capture(List<AnimationSafetyEvent> destination)
    {
        var previous = Active.Value; Active.Value = destination; return new Scope(previous);
    }
    private sealed class Scope(List<AnimationSafetyEvent>? previous) : IDisposable
    { public void Dispose() => Active.Value = previous; }
    private static readonly object Gate = new();
    private static readonly Queue<AnimationSafetyEvent> Events = new();
    internal static void Add(AnimationSafetyEvent value)
    {
        lock (Gate)
        {
            Events.Enqueue(value); while (Events.Count > 256) Events.Dequeue();
            if (Active.Value is { } active) { active.Add(value); if (active.Count > 128) active.RemoveAt(0); }
        }
    }
    public static AnimationSafetyEvent[] Snapshot() { lock (Gate) return Events.ToArray(); }
}

public sealed class AnimationSafetyException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

public static partial class PapInspector
{
    internal static bool HasAnimationSafetyContainer(byte[] bytes)
    {
        if (bytes.Length < 26 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)) return false;
        var start = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
        var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
        if (start < 26 || end <= start || end > bytes.Length) return false;
        return new TagReader(bytes[start..end], skipByteArrays: true, valueLimit: AnimationEditValueLimit,
            allowPredictivePadding: true, metadataOnly: true).Read().Any(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer");
    }
    private static readonly ConcurrentDictionary<string, byte> SafetyValidated = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> SafetyValidationOrder = new();
    // Managed-only gate. It must run before any Havok load, not merely before sampling frames.
    internal static byte[] PrepareSafeAnimation(byte[] bytes, string stage, CancellationToken token = default,
        YasMotionTransfer.FaceRig? rig = null, bool repair = true)
    {
        var hash = ModScanner.Hash(bytes);
        try
        {
            token.ThrowIfCancellationRequested();
            ValidateSegmentedLipTimelines(bytes);
            if (rig is not null) ValidateSafetyRig(rig);
            var cacheKey = hash + ":" + (rig?.Names.Length.ToString() ?? "structure");
            if (SafetyValidated.ContainsKey(cacheKey))
            {
                AnimationSafetyLog.Add(new(stage, "Passed", "CachedManagedChecks", "Unchanged content and receiving bone range already passed managed validation.",
                    hash, AvailableBones: rig?.Names.Length));
                return bytes;
            }
            if (bytes.Length is < 26 or > AnimationEditByteLimit || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
                || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001)
                throw new AnimationSafetyException("InvalidHeader", "The animation has an invalid or unsupported PAP header.");
            var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
            var info = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
            var start = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
            var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
            if (count is < 1 or > 2048 || info < 26 || (long)info + count * 40L > start
                || start >= end || end > bytes.Length - 12 || !bytes.AsSpan(end, 4).SequenceEqual("TMLB"u8))
                throw new AnimationSafetyException("InvalidOffsets", "The animation contains inconsistent table or timeline boundaries.");
            var reader = new TagReader(bytes[start..end], valueLimit: AnimationEditValueLimit, allowPredictivePadding: true);
            var objects = reader.Read();
            var container = objects.SingleOrDefault(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer");
            if (container is null)
            {
                // Recover only the exact single uncompressed binding+motion form. Rebuild
                // its missing root/container with our owned template; never native-load it.
                if (!repair || count != 1 || objects.Count != 2
                    || objects[0].GetValueOrDefault("$class") as string != "hkaAnimationBinding"
                    || objects[1].GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
                    || objects[0].GetValueOrDefault("animation") is not 2
                    || objects[0].Keys.Except(["$class", "originalSkeletonName", "transformTrackToBoneIndices", "blendHint", "animation"]).Any()
                    || objects[1].Keys.Except(["$class", "duration", "numberOfTransformTracks", "transforms", "numberOfFloatTracks", "floats", "annotationTracks", "extractedMotion"]).Any()
                    || Convert.ToInt32(objects[0].GetValueOrDefault("blendHint")) != 0
                    || Convert.ToInt32(objects[1].GetValueOrDefault("numberOfFloatTracks")) != 0
                    || objects[1].GetValueOrDefault("annotationTracks") is object?[] { Length: > 0 }
                    || Convert.ToInt32(objects[1].GetValueOrDefault("extractedMotion")) != 0)
                    throw new AnimationSafetyException("MissingContainer", "The animation container could not be verified.");
                var bones = ((object?[])objects[0]["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
                var poses = (object?[])objects[1]["transforms"]!;
                var trackCount = Convert.ToInt32(objects[1]["numberOfTransformTracks"]);
                if (bones.Length == 0 || bones.Length != trackCount || bones.Any(b => b < 0) || bones.Distinct().Count() != bones.Length
                    || poses.Length == 0 || poses.Length % bones.Length != 0
                    || poses.Any(p => p is not float[] { Length: 12 } v || v.Any(f => !float.IsFinite(f))))
                    throw new AnimationSafetyException("InvalidTracks", "The incomplete container cannot be rebuilt because its tracks are invalid.");
                var frames = poses.Length / bones.Length;
                var motion = bones.Select((b, i) => (b, i)).ToDictionary(p => p.b,
                    p => Enumerable.Range(0, frames).Select(f => (float[])poses[f * bones.Length + p.i]!).ToArray());
                var templateSource = bytes.ToArray(); templateSource[12] = 0;
                var diagnostic = InspectDiagnostic(templateSource, AnimationEditValueLimit);
                var rebuilt = WriteSampledPap(templateSource, diagnostic, bones, motion, frames,
                    BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)), (string)objects[0]["originalSkeletonName"]!, AnimationEditValueLimit);
                rebuilt[12] = bytes[12];
                AnimationSafetyLog.Add(new(stage, "RepairAttempted", "MissingContainer", "Rebuilt the verified uncompressed binding and frames with the owned container template.", hash,
                    ModScanner.Hash(rebuilt), Repair: "RebuildUncompressedContainer"));
                rebuilt = PrepareSafeAnimation(rebuilt, stage + "/Revalidation", token, rig);
                AnimationSafetyLog.Add(new(stage, "Repaired", "MissingContainer", "Container rebuild passed revalidation.", hash,
                    ModScanner.Hash(rebuilt), Repair: "RebuildUncompressedContainer"));
                return rebuilt;
            }
            Dictionary<string, object?> Reference(object? value, string? type = null)
            {
                var index = Convert.ToInt32(value) - 1;
                if (index < 0 || index >= objects.Count || type is not null && objects[index].GetValueOrDefault("$class") as string != type)
                    throw new AnimationSafetyException("InvalidReference", "The animation contains an invalid object reference.");
                return objects[index];
            }
            var bindings = container.GetValueOrDefault("bindings") as object?[] ?? [];
            var animations = container.GetValueOrDefault("animations") as object?[] ?? [];
            if (bindings.Length != count || animations.Length != count || bindings.Distinct().Count() != bindings.Length)
            {
                if (repair && RepairExtraMovementClip(bytes, reader, objects, container, token) is { } trimmed)
                {
                    AnimationSafetyLog.Add(new(stage, "RepairAttempted", "BindingCount", "Removed one unaddressed trailing movement clip from a private copy.",
                        hash, ModScanner.Hash(trimmed), Repair: "RemoveExtraMovementClip"));
                    trimmed = PrepareSafeAnimation(trimmed, stage + "/Revalidation", token, rig);
                    AnimationSafetyLog.Add(new(stage, "Repaired", "BindingCount", "The seven original movement clips passed full revalidation.",
                        hash, ModScanner.Hash(trimmed), Repair: "RemoveExtraMovementClip"));
                    return trimmed;
                }
                throw new AnimationSafetyException("BindingCount", "The animation and binding counts disagree.");
            }
            var roots = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkRootLevelContainer").ToArray();
            if (roots.Length != 1 || roots[0].GetValueOrDefault("namedVariants") is not object?[] variants
                || !variants.OfType<Dictionary<string, object?>>().Any(v => v.GetValueOrDefault("className") as string == "hkaAnimationContainer"
                    && Convert.ToInt32(v.GetValueOrDefault("variant")) == objects.IndexOf(container) + 1))
                throw new AnimationSafetyException("InvalidRoot", "The animation root does not reference its verified container.");
            byte[]? patched = null;
            var highest = -1;
            var combinedPredictiveValidated = false;
            foreach (var bindingRef in bindings)
            {
                token.ThrowIfCancellationRequested();
                var binding = Reference(bindingRef, "hkaAnimationBinding");
                var animationRef = binding.GetValueOrDefault("animation");
                if (!animations.Contains(animationRef)) throw new AnimationSafetyException("UnlistedMotion", "A binding references an unlisted animation.");
                var motion = Reference(animationRef);
                var codec = motion.GetValueOrDefault("$class") as string;
                if (codec is not ("hkaInterleavedUncompressedAnimation" or "hkaPredictiveCompressedAnimation"
                    or "hkaSplineCompressedAnimation" or "hkaQuantizedAnimation"))
                    throw new AnimationSafetyException("UnverifiedCodec", "This animation compression format cannot be checked safely yet.");
                var tracks = Convert.ToInt32(motion.GetValueOrDefault("numberOfTransformTracks"));
                var duration = Convert.ToSingle(motion.GetValueOrDefault("duration"));
                var indices = (binding.GetValueOrDefault("transformTrackToBoneIndices") as object?[] ?? []).Select(Convert.ToInt32).ToArray();
                // Havok permits an empty map as identity, and -1 for an unbound track.
                if (indices.Length == 0) indices = Enumerable.Range(0, Math.Clamp(tracks, 0, 4096)).ToArray();
                if (tracks is < 0 or > 4096 || indices.Length != tracks || indices.Any(i => i < -1)
                    || indices.Where(i => i >= 0).Distinct().Count() != indices.Count(i => i >= 0)
                    || !float.IsFinite(duration) || duration < 0)
                    throw new AnimationSafetyException("InvalidTracks", "The animation has invalid track bindings or duration.");
                highest = Math.Max(highest, indices.DefaultIfEmpty(-1).Max());
                if (rig is not null && indices.Any(i => i >= rig.Names.Length))
                {
                    AnimationSafetyLog.Add(new(stage, "Blocked", "BoneOutOfRange", "An animation track references a bone absent from its receiving rig.",
                        hash, HighestBone: highest, AvailableBones: rig.Names.Length));
                    throw new AnimationSafetyException("BoneOutOfRange", $"The animation references bone index {highest}, but its receiving skeleton has {rig.Names.Length} bones. Playback was stopped before loading it.");
                }
                var floatTracks = Convert.ToInt32(motion.GetValueOrDefault("numberOfFloatTracks"));
                if (floatTracks is < 0 or > 4096 || rig is not null && floatTracks > 0)
                    throw new AnimationSafetyException("UnverifiedFloatBindings", "This animation's float channels cannot be matched to the receiving skeleton safely.");
                if (codec == "hkaPredictiveCompressedAnimation")
                {
                    if (count != 1 && !combinedPredictiveValidated)
                    {
                        ValidateCombinedPredictiveBody(bytes,stage,token,rig);
                        combinedPredictiveValidated = true;
                    }
                    ValidateSummonPredictiveSchema(reader);
                    var encodedBones = Convert.ToInt32(motion.GetValueOrDefault("numBones"));
                    if (encodedBones < 1 || encodedBones > 512 || indices.Any(i => i >= encodedBones)
                        || rig is not null && encodedBones > rig.Names.Length)
                        throw new AnimationSafetyException("PredictiveDimensions", "The encoded skeleton does not contain every bound animation bone.");
                    if (motion.GetValueOrDefault("numFrames") is not int frames || frames is < 2 or > 18001
                        || motion.GetValueOrDefault("compressedData") is not byte[] { Length: > 0 }
                        || motion.GetValueOrDefault("intData") is not object?[] ints
                        || motion.GetValueOrDefault("floatData") is not object?[] values
                        || motion.GetValueOrDefault("intArrayOffsets") is not object?[] intOffsets || !ValidOffsets(intOffsets, 9, ints.Length)
                        || motion.GetValueOrDefault("floatArrayOffsets") is not object?[] floatOffsets || !ValidOffsets(floatOffsets, 3, values.Length)
                        || motion.GetValueOrDefault("firstFloatBlockScaleAndOffsetIndex") is not int scale || scale < 0 || scale > values.Length)
                        throw new AnimationSafetyException("PredictiveTables", "The predictive animation has invalid frame or channel table boundaries.");
                    var first = Convert.ToInt32(intOffsets[4]); var last = Convert.ToInt32(intOffsets[5]);
                    var channels = ints.Skip(first).Take(last - first).Select(Convert.ToInt32).ToArray();
                    if (channels.Any(c => c < 0 || c >= encodedBones * 12) || channels.Distinct().Count() != channels.Length
                        || Convert.ToInt32(intOffsets[4]) - Convert.ToInt32(intOffsets[3]) < (channels.Length + 15) / 16)
                        throw new AnimationSafetyException("PredictiveChannels", "The predictive animation has invalid or repeated scalar channel addresses.");
                }
                else if (codec is "hkaSplineCompressedAnimation" or "hkaQuantizedAnimation")
                {
                    // Codec-specific conversion samplers retain their deeper stream/schema checks.
                    if (motion.GetValueOrDefault("data") is not byte[] { Length: > 0 } payload)
                        throw new AnimationSafetyException("MissingCompressedData", "The compressed animation payload is missing.");
                    if (codec == "hkaQuantizedAnimation")
                    {
                        if (payload.Length < 40) throw new AnimationSafetyException("QuantizedHeader", "The compressed channel header is truncated.");
                        int U(int at) => BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at));
                        var header = U(0); var bones = U(2); var frames = U(6); var stride = U(28);
                        if (bones is < 1 or > 4096 || frames < 1 || header < 40 + bones || header > payload.Length || stride == 0
                            || (long)header + (long)frames * stride > payload.Length || indices.Any(b => b >= bones))
                            throw new AnimationSafetyException("QuantizedBounds", "The compressed bone table or frame stream lies outside its payload.");
                        foreach (var span in new[] { (U(30), U(12) * 2), (U(32), U(20) * 2), (U(34), U(12) * 4), (U(36), U(20) * 4), (U(38), U(20) * 4) })
                            if (span.Item1 < 40 + bones || (long)span.Item1 + span.Item2 > header)
                                throw new AnimationSafetyException("QuantizedTable", "A compressed scalar channel table lies outside its header.");
                    }
                    else
                    {
                        var blocks = Convert.ToInt32(motion.GetValueOrDefault("numBlocks"));
                        if (blocks < 1 || motion.GetValueOrDefault("blockOffsets") is not object?[] offsets || offsets.Length != blocks
                            || offsets.Select(Convert.ToInt32).Any(o => o < 0 || o >= payload.Length)
                            || !offsets.Select(Convert.ToInt32).SequenceEqual(offsets.Select(Convert.ToInt32).Order()))
                            throw new AnimationSafetyException("SplineBlocks", "The compressed animation has invalid block offsets.");
                        if (count == 1 && bytes[12] == 0 && Convert.ToInt32(binding.GetValueOrDefault("blendHint")) == 0)
                            _ = SplineBodyFrameCountCore(bytes,
                                InspectDiagnosticCore(bytes, AnimationEditValueLimit, true, reader, objects, hash),
                                token, rig?.Names.Length ?? Math.Max(2, highest + 1), reader, objects);
                    }
                }
                if (codec != "hkaInterleavedUncompressedAnimation") continue;
                if (motion.GetValueOrDefault("transforms") is not object?[] transforms
                    || tracks > 0 && (transforms.Length == 0 || transforms.Length % tracks != 0)
                    || tracks == 0 && transforms.Length != 0)
                    throw new AnimationSafetyException("FrameCount", "The animation has incomplete transform frames.");
                if (floatTracks > 0 && (motion.GetValueOrDefault("floats") is not object?[] floatValues
                    || floatValues.Length % floatTracks != 0 || tracks > 0 && floatValues.Length / floatTracks != transforms.Length / tracks))
                    throw new AnimationSafetyException("FloatFrameCount", "The animation has inconsistent float and transform frame counts.");
                var field = reader.PerObjectFields[objects.IndexOf(motion)]["transforms"];
                var dataStart = start + field.Offset + field.Length - checked(transforms.Length * 48);
                for (var frame = 0; frame < transforms.Length; frame++)
                {
                    if ((frame & 4095) == 0) token.ThrowIfCancellationRequested();
                    if (transforms[frame] is not float[] { Length: 12 } pose || pose.Any(v => !float.IsFinite(v)))
                        throw new AnimationSafetyException("InvalidTransform", "The animation contains invalid bone transforms.");
                    double norm = 0; for (var q = 4; q < 8; q++) norm += (double)pose[q] * pose[q];
                    if (Math.Abs(norm - 1) <= .002) continue;
                    // Some exports store identity as (0,0,0,0.707107).
                    // Its direction is unambiguous despite the larger length
                    // error. Do not extend this exception to non-identity or
                    // near-zero rotations, whose intended motion is uncertain.
                    var scaledIdentity=pose[4]==0&&pose[5]==0&&pose[6]==0&&norm>=.25&&norm<=4;
                    if (!repair || !scaledIdentity&&(norm < .81 || norm > 1.21))
                        throw new AnimationSafetyException("InvalidRotation", "The animation contains an invalid bone rotation that cannot be safely normalised.");
                    // Preserve the represented rotation: small length drift or
                    // a finite, non-degenerate scaled identity quaternion.
                    // Confirm the reflected field is the exact fixed-width data before editing bytes.
                    var offset = checked(dataStart + frame * 48);
                    if (offset < start || offset > end - 48 || !Enumerable.Range(0, 12).All(i =>
                        BitConverter.SingleToInt32Bits(pose[i]) == BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + i * 4))))
                        throw new AnimationSafetyException("UnverifiedRepairLayout", "The rotation repair could not verify the stored transform layout.");
                    patched ??= bytes.ToArray();
                    for (var q = 4; q < 8; q++) BinaryPrimitives.WriteSingleLittleEndian(patched.AsSpan(offset + q * 4), (float)(pose[q] / Math.Sqrt(norm)));
                }
            }
            if (patched is not null)
            {
                AnimationSafetyLog.Add(new(stage, "RepairAttempted", "RotationLength", "Repairable quaternion-length drift or scaled identity detected.", hash,
                    ModScanner.Hash(patched), Repair: "NormaliseQuaternion"));
                PrepareSafeAnimation(patched, stage + "/Revalidation", token, rig, repair: false);
                AnimationSafetyLog.Add(new(stage, "Repaired", "RotationLength", "Normalised rotations and passed revalidation.", hash,
                    ModScanner.Hash(patched), highest, rig?.Names.Length, "NormaliseQuaternion"));
                return patched;
            }
            AnimationSafetyLog.Add(new(stage, "Passed", "ManagedChecksPassed", "Structural checks passed; compressed payloads retain their codec-specific preflight.",
                hash, HighestBone: highest, AvailableBones: rig?.Names.Length));
            if (SafetyValidated.TryAdd(cacheKey, 0)) SafetyValidationOrder.Enqueue(cacheKey);
            while (SafetyValidated.Count > 256 && SafetyValidationOrder.TryDequeue(out var oldest))
                SafetyValidated.TryRemove(oldest, out _);
            return bytes;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var code = ex is AnimationSafetyException safety ? safety.Code
                : SummonFailureEvidence(ex, stage)["Code"]?.GetValue<string>() ?? "UnverifiableStructure";
            var reason = ex is AnimationSafetyException ? ex.Message : "The managed animation reader could not verify the animation structure.";
            AnimationSafetyLog.Add(new(stage, "Blocked", code, reason, hash));
            throw new AnimationSafetyException(code, reason);
        }
    }

    internal static void ValidateSafetyRig(YasMotionTransfer.FaceRig rig)
    {
        if (rig.Names.Length is < 1 or > 4096 || rig.Parents.Length != rig.Names.Length || rig.Rest.Length != rig.Names.Length
            || rig.Names.Distinct(StringComparer.Ordinal).Count() != rig.Names.Length
            || rig.Parents.Where((p, i) => p < -1 || p >= i).Any()
            || rig.Rest.Any(p => p.Length != 12 || p.Any(v => !float.IsFinite(v))))
            throw new AnimationSafetyException("InvalidSkeleton", "The selected skeleton has invalid bone hierarchy or reference transforms.");
    }
}
