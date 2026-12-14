using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static int[] SelectSamplingBones(DiagnosticMotion motion, int[]? retainedBones = null)
    {
        var bindings = motion.TrackToBone.Select(b => (int)b).ToHashSet();
        if (retainedBones is null) return bindings.Order().ToArray();
        if (retainedBones.Length == 0 || retainedBones.Distinct().Count() != retainedBones.Length
            || retainedBones.Any(bone => !bindings.Contains(bone)))
            throw new InvalidDataException("Retained sampling bones must be distinct authored bindings.");
        return retainedBones.Order().ToArray();
    }

    internal static string PredictiveDiagnosticSummary(byte[] pap, DiagnosticPap info)
    {
        var reader = new TagReader(pap.AsSpan(info.HavokOffset, info.TimelineOffset - info.HavokOffset).ToArray(), allowPredictivePadding: true);
        var clip = reader.Read().Single(value => value.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation");
        return string.Join("\n", clip.Select(pair => pair.Key + "=" + (pair.Value is Array array ? $"{array.GetType().Name}[{array.Length}]"
            + (pair.Key.Contains("Offsets") ? " " + string.Join(',', ((object?[])array).Select(value => value?.ToString())) : "") : pair.Value?.ToString())));
    }
    internal static int PredictiveFrameCount(byte[] pap, DiagnosticPap info)
        => PredictiveFrameCountCore(pap, info, false);

    internal static int PredictiveFaceFrameCount(byte[] pap, DiagnosticPap info)
        => PredictiveFrameCountCore(pap, info, true);

    internal static int PredictiveDiagnosticFrameCount(byte[] pap, DiagnosticPap info, int skeletonBones)
        => PredictiveRigFrameCount(pap, info, skeletonBones);

    // Editing an existing clip uses its validated reference skeleton and the
    // general predictive limits, not the short 167-bone retarget-source profile.
    internal static int PredictiveRigFrameCount(byte[] pap, DiagnosticPap info, int skeletonBones)
        => PredictiveFrameCountCore(pap, info, false, skeletonBones);

    internal static int PredictiveSummonFrameCount(byte[] pap, DiagnosticPap info, int skeletonBones)
        => PredictiveFrameCountCore(pap, info, false, skeletonBones, summonDiagnostic: true);

    internal static int SummonPredictiveStoredFrames(byte[] bytes, int skeletonBones)
    {
        var info = InspectDiagnostic(bytes, 12_000_000, allowPredictivePadding: true);
        if (bytes.Length is < 78 or > 32 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001
            || info.ModelType != 3 || info.Variant != 0 || info.PapAnimationCount != 1
            || skeletonBones is < 2 or > 512 || info.Motions.SingleOrDefault() is not { Codec: "hkaPredictiveCompressedAnimation", Blend: 0 } motion
            || motion.Tracks < 1 || motion.Tracks > skeletonBones || motion.TrackToBone.Length != motion.Tracks
            || motion.TrackToBone.Distinct().Count() != motion.Tracks || motion.TrackToBone.Any(b => b < 0 || b >= skeletonBones)
            || !float.IsFinite(motion.Duration) || motion.Duration <= 0 || motion.Duration > 600
            || info.InfoOffset < 26 || (long)info.InfoOffset + 40 > info.HavokOffset
            || info.TimelineOffset <= info.HavokOffset || info.TimelineOffset > bytes.Length - 12
            || !bytes.AsSpan(info.TimelineOffset, 4).SequenceEqual("TMLB"u8))
            throw new InvalidDataException("Unsupported predictive PAP layout.");
        var objects = new TagReader(bytes[info.HavokOffset..info.TimelineOffset], valueLimit: 12_000_000, allowPredictivePadding: true).Read();
        var animation = objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation");
        if (animation.GetValueOrDefault("numFrames") is not int frames || frames is < 2 or > 18001
            || (long)frames * motion.Tracks > 500_000
            || Convert.ToInt32(animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0
            || animation.GetValueOrDefault("extractedMotion") is int extracted && extracted != 0
            || animation.GetValueOrDefault("annotationTracks") is object?[] { Length: > 0 })
            throw new InvalidDataException("Unsupported predictive summon clip features.");
        return frames;
    }

    private static int PredictiveFrameCountCore(byte[] pap, DiagnosticPap info, bool face, int? diagnosticBones = null, bool summonDiagnostic = false,
        bool noffle450 = false)
    {
        var diagnostic = diagnosticBones.HasValue;
        var boneCount = diagnosticBones ?? (face ? 80 : 167);
        if (boneCount is < 2 or > 512) throw new InvalidDataException("Diagnostic skeleton dimensions are outside the sampling limit.");
        if ((face || diagnostic) && (pap.Length < 66 || !pap.AsSpan(0, 4).SequenceEqual("pap "u8)
                || BinaryPrimitives.ReadUInt32LittleEndian(pap.AsSpan(4)) != 0x20001))
            throw new InvalidDataException("Unsupported facial PAP header.");
        if (pap.Length > (diagnostic ? 32 : face ? 8 : 1) * 1024 * 1024 || info.PapAnimationCount != 1 || info.ModelType != (summonDiagnostic ? 3 : 0) || info.Variant != 0
            || info.Motions.SingleOrDefault() is not { Codec: "hkaPredictiveCompressedAnimation", Blend: 0 } motion
            || motion.Tracks < 1 || motion.Tracks > (face || diagnostic ? boneCount : boneCount - 1) || motion.TrackToBone.Length != motion.Tracks
            || motion.TrackToBone.Any(bone => bone < 0 || bone >= boneCount)
            || motion.TrackToBone.Distinct().Count() != motion.Tracks
            || !float.IsFinite(motion.Duration) || motion.Duration <= 0 || motion.Duration > (diagnostic ? 600 : face ? LipSyncDurationLimit : 12)
            || info.HavokOffset < 66 || info.TimelineOffset <= info.HavokOffset || info.TimelineOffset > pap.Length - 12
            || !pap.AsSpan(info.TimelineOffset, 4).SequenceEqual("TMLB"u8))
            throw new InvalidDataException("Unsupported predictive PAP layout.");

        var havok = pap.AsSpan(info.HavokOffset, info.TimelineOffset - info.HavokOffset).ToArray();
        var reader = new TagReader(havok, allowPredictivePadding: face || diagnostic);
        var objects = reader.Read();
        // Only hand Havok the reflected layout used by the validated predictive export.
        var layoutHash = ModScanner.Hash(havok.AsSpan(0, reader.ObjectStart).ToArray());
        var faceLayout = "27F1A0CBAB32E479E224F18EA8415B7846D5BEEA242DDD76D6C1B6E44CC79FC2";
        var bodyLayout = "BCCCE6D6405C0F87403383882B834D0EB9240700AF3D3C18EA6F5E97362304E8";
        if (!(diagnostic ? layoutHash == faceLayout || layoutHash == bodyLayout : layoutHash == (face ? faceLayout : bodyLayout))
            && !((summonDiagnostic || face) && IsTrustedSummonPredictivePrefix(havok, reader)))
            throw new InvalidDataException("Unvalidated predictive schema.");
        if (!objects.Select(item => item["$class"] as string).SequenceEqual(
                ["hkRootLevelContainer", "hkaAnimationContainer", "hkaAnimationBinding", "hkaPredictiveCompressedAnimation"])
            || objects[0].GetValueOrDefault("namedVariants") is not object?[] { Length: 1 } variants
            || variants[0] is not Dictionary<string, object?> named
            || named.GetValueOrDefault("className") as string != "hkaAnimationContainer"
            || named.GetValueOrDefault("variant") is not 2
            || objects[1].GetValueOrDefault("animations") is not object?[] animationRefs || animationRefs is not [4]
            || objects[1].GetValueOrDefault("bindings") is not object?[] bindingRefs || bindingRefs is not [3]
            || !objects[2].Keys.ToHashSet().SetEquals(["$class", "originalSkeletonName", "animation", "transformTrackToBoneIndices"])
            || objects[2].GetValueOrDefault("animation") is not 4)
            throw new InvalidDataException("Unsupported predictive container references.");

        var clip = objects[3];
        if (summonDiagnostic && (Convert.ToInt32(clip.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0
            || clip.GetValueOrDefault("extractedMotion") is int extracted && extracted != 0
            || clip.GetValueOrDefault("annotationTracks") is object?[] { Length: > 0 }))
            throw new InvalidDataException("Unsupported predictive summon clip features.");
        var encodedBones = clip.GetValueOrDefault("numBones") is int encoded ? encoded : -1;
        if (clip.GetValueOrDefault("type") is not 5
            || (diagnostic ? encodedBones < 1 || encodedBones > boneCount || motion.TrackToBone.Any(bone => bone >= encodedBones)
                : encodedBones != boneCount)
            || clip.GetValueOrDefault("numFrames") is not int frames || frames < 2 || frames > (diagnostic ? 18001 : face ? LipSyncFrameLimit : 361)
            || clip.GetValueOrDefault("compressedData") is not byte[] { Length: > 0 }
            || clip.GetValueOrDefault("intData") is not object?[] ints || clip.GetValueOrDefault("floatData") is not object?[] floats
            || clip.GetValueOrDefault("intArrayOffsets") is not object?[] indexOffsets
            || !ValidOffsets(indexOffsets, 9, ints.Length)
            || clip.GetValueOrDefault("floatArrayOffsets") is not object?[] valueOffsets
            || !ValidOffsets(valueOffsets, 3, floats.Length)
            || clip.GetValueOrDefault("firstFloatBlockScaleAndOffsetIndex") is not int block || block < 0 || block > floats.Length)
            throw new InvalidDataException("Unsupported predictive frame or block layout.");
        // These exports pad the final vector with four 0xFFFFFFFF words. They are not motion values.
        if ((face || diagnostic) && floats.Select((value, index) => (value, index)).Any(pair => pair.value is not float number
                || !float.IsFinite(number) && (pair.index < floats.Length - 4 || BitConverter.SingleToInt32Bits(number) != -1)))
            throw new InvalidDataException("Unexpected non-finite predictive values.");
        var dynamicStart = (int)indexOffsets[4]!;
        var dynamicCount = (int)indexOffsets[5]! - dynamicStart;
        var bitsetSize = dynamicStart - (int)indexOffsets[3]!;
        if (dynamicCount > encodedBones * 12 || bitsetSize < (dynamicCount + 15) / 16
            || ints.AsSpan(dynamicStart, dynamicCount).ToArray().Any(value => value is not int channel || channel < 0 || channel >= encodedBones * 12))
            throw new InvalidDataException("Predictive channel indices were out of range.");
        if (!face && !diagnostic && info.DeclaredModel == "C0201" && !MatchesC0201Translations(ints, floats, indexOffsets, valueOffsets))
            throw new InvalidDataException("The compressed translation data did not match the C0201 source reference.");
        if (diagnostic && (long)frames * motion.Tracks > 2_000_000)
            throw new InvalidDataException("Diagnostic motion exceeds the two-million-transform sampling limit.");
        if (summonDiagnostic && !noffle450 && (long)frames * motion.Tracks > 500_000)
            throw new InvalidDataException("Summon diagnostic motion exceeds the sampling size limit.");
        return frames;
    }

    // The temporary human-type header lets the existing
    // uncompressed writer verify its template; it is restored before summon validation.
    internal static byte[] WriteSampledSummonPap(byte[] original, DiagnosticPap info, int[] bones, object?[] poses,
        YasMotionTransfer.FaceRig rig, int frames, CancellationToken token)
    {
        var expectedFrames = PredictiveSummonFrameCount(original, info, rig.Names.Length);
        if (frames != expectedFrames || bones.Length == 0 || poses.Length != checked(bones.Length * frames)
            || !bones.Order().SequenceEqual(info.Motions.Single().TrackToBone.Select(b => (int)b).Order()))
            throw new InvalidDataException("Decoded summon dimensions or bindings did not match.");
        var motion = new Dictionary<int, float[][]>();
        for (var track = 0; track < bones.Length; track++)
        {
            var values = new float[frames][];
            for (var frame = 0; frame < frames; frame++)
            {
                if ((frame & 255) == 0) token.ThrowIfCancellationRequested();
                if (poses[frame * bones.Length + track] is not float[] { Length: 12 } pose || pose.Any(v => !float.IsFinite(v)))
                    throw new InvalidDataException("Havok returned a non-finite transform.");
                values[frame] = pose;
            }
            motion.Add(bones[track], values);
        }
        var temporary = original.ToArray(); temporary[12] = 0;
        var output = WriteSampledPap(temporary, InspectDiagnostic(temporary, 12_000_000, allowPredictivePadding: true), bones, motion, frames,
            targetModel: BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(10)), bindingName: info.Motions.Single().Binding,
            verificationValueLimit: 12_000_000);
        output[12] = 3;
        ValidateSampledSummonPap(original, output, rig, frames, token);
        return output;
    }

    internal static void ValidateSampledSummonPap(byte[] original, byte[] decoded, YasMotionTransfer.FaceRig rig,
        int frames, CancellationToken token)
    {
        var source = InspectDiagnostic(original, 12_000_000, allowPredictivePadding: true);
        var target = InspectDiagnostic(decoded, 12_000_000);
        var parsed = ReadSummonPapCore(decoded, rig, false, token);
        if (SummonPredictiveStoredFrames(original, rig.Names.Length) != frames
            || parsed.Clips.Length != 1 || parsed.Clips[0].Frames != frames || parsed.Clips[0].Spline is not null
            || source.Motions.Count != 1 || target.Motions.Count != 1 || source.Motions[0].Duration != target.Motions[0].Duration
            || !source.Motions[0].TrackToBone.Order().SequenceEqual(target.Motions[0].TrackToBone.Order())
            || !original.AsSpan(0, 22).SequenceEqual(decoded.AsSpan(0, 22))
            || !original.AsSpan(26, source.HavokOffset - 26).SequenceEqual(decoded.AsSpan(26, target.HavokOffset - 26))
            || !original.AsSpan(source.TimelineOffset).SequenceEqual(decoded.AsSpan(target.TimelineOffset)))
            throw new InvalidDataException("Decoded summon dimensions or bindings did not match.");
    }

    private static bool MatchesC0201Translations(object?[] ints, object?[] floats, object?[] indexOffsets, object?[] valueOffsets)
    {
        var reference = Profiles.Value.Single(profile => profile.Reference == "IVCS2-c0201.sklb").Translations;
        return MatchesPredictiveTranslations(ints, floats, indexOffsets, valueOffsets, reference);
    }

    private static bool MatchesPredictiveTranslations(object?[] ints, object?[] floats, object?[] indexOffsets,
        object?[] valueOffsets, float[][] reference)
    {
        var flags = (int)indexOffsets[3]!;
        var start = (int)indexOffsets[4]!;
        var count = (int)indexOffsets[5]! - start;
        var steps = (int)valueOffsets[1]!;
        var values = (int)valueOffsets[2]!;
        var scalar = 0;
        var compared = 0;
        var matched = 0;
        for (var index = 0; index < count; index++)
        {
            if (ints[flags + index / 16] is not int bits) return false;
            if ((bits & (1 << (index % 16))) != 0) continue;
            if (steps + scalar >= values || values + scalar >= floats.Length
                || floats[steps + scalar] is not float step || floats[values + scalar] is not float translation) return false;
            scalar++;
            var channel = (int)ints[start + index]!;
            var bone = channel / 12;
            var axis = channel % 12;
            // Very small quantization steps let the stored translation offset serve as a reference-pose check.
            if (bone is < 3 or > 100 || axis >= 3 || MathF.Abs(step) >= .00002f) continue;
            compared++;
            if (MathF.Abs(translation - reference[bone][axis]) < .002f) matched++;
        }
        return compared >= 90 && matched >= compared * .9;
    }

    private static bool ValidOffsets(object? value, int count, int length)
    {
        if (value is not object?[] offsets || offsets.Length != count || offsets[0] is not 0) return false;
        var previous = 0;
        foreach (var offset in offsets)
        {
            if (offset is not int next || next < previous || next > length) return false;
            previous = next;
        }
        return true;
    }

    internal static byte[] WriteSampledPap(byte[] original, DiagnosticPap info, int[] bones,
        Dictionary<int, float[][]> motion, int frames, ushort targetModel = 101, string? bindingName = null,
        int? verificationValueLimit = null)
    {
        // The template contains the Havok type/object tables and an empty transform array.
        using var stream = typeof(PapInspector).Assembly.GetManifestResourceStream("LalaTrainer.SampledAnimationTemplate.hkx")
            ?? throw new InvalidDataException("The uncompressed Havok template is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var template = buffer.ToArray();
        var reader = new TagReader(template);
        var objects = reader.Read();
        if (objects.Count != 4 || objects[0].GetValueOrDefault("$class") as string != "hkRootLevelContainer"
            || objects[3].GetValueOrDefault("transforms") is not object?[] { Length: 0 })
            throw new InvalidDataException("Unexpected uncompressed Havok template format.");

        var fields = reader.ObjectFields;
        var edits = new List<Replacement>
        {
            new Replacement(fields["hkaAnimationBinding.transformTrackToBoneIndices"], Encode(w =>
            {
                WriteTagInt(w, bones.Length);
                WriteTagInt(w, reader.BindingArrayWidth);
                foreach (var bone in bones) WriteTagInt(w, bone);
            })),
            new Replacement(fields["hkaInterleavedUncompressedAnimation.duration"], Encode(w => w.Write(info.Motions.Single().Duration))),
            new Replacement(fields["hkaInterleavedUncompressedAnimation.numberOfTransformTracks"], Encode(w => WriteTagInt(w, bones.Length))),
            new Replacement(fields["hkaInterleavedUncompressedAnimation.transforms"], Encode(w =>
            {
                WriteTagInt(w, checked(bones.Length * frames));
                for (var frame = 0; frame < frames; frame++)
                    foreach (var bone in bones)
                        foreach (var value in motion[bone][frame]) w.Write(value);
            })),
        };
        if (bindingName is not null)
        {
            if (reader.BindingNameToken is not { } bindingToken || template[bindingToken.Offset] == 0
                || (template[bindingToken.Offset] & 1) != 0)
                throw new InvalidDataException("The template binding name is not a literal.");
            edits.Add(new(bindingToken, Encode(writer =>
            {
                var value = System.Text.Encoding.UTF8.GetBytes(bindingName);
                WriteTagInt(writer, value.Length);
                writer.Write(value);
            })));
        }
        using var output = new MemoryStream();
        output.Write(original.AsSpan(0, info.HavokOffset));
        var cursor = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Span.Offset))
        {
            output.Write(template.AsSpan(cursor, edit.Span.Offset - cursor));
            output.Write(edit.Data);
            cursor = edit.Span.Offset + edit.Span.Length;
        }
        output.Write(template.AsSpan(cursor, reader.TagEnd - cursor));
        while (output.Length % 4 != info.TimelineOffset % 4) output.WriteByte(0);
        var timeline = checked((int)output.Length);
        output.Write(original.AsSpan(info.TimelineOffset));
        var result = output.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), targetModel);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22), timeline);

        var valueLimit = verificationValueLimit ?? (targetModel == 1101 && bindingName?.Contains("f000", StringComparison.Ordinal) == true ? 8_000_000 : 4_000_000);
        var verified = InspectDiagnostic(result, valueLimit);
        var rebuilt = ReadYasPap(result, valueLimit);
        var frameData = rebuilt.Animation["transforms"] as object?[];
        if (verified.DeclaredModel != Code(targetModel) || (bindingName is not null && rebuilt.BindingName != bindingName)
            || verified.Motions.SingleOrDefault() is not
            { Codec: "hkaInterleavedUncompressedAnimation", Blend: 0, MotionHash: not null } saved
            || !saved.TrackToBone.Select(bone => (int)bone).SequenceEqual(bones)
            || saved.Duration != info.Motions.Single().Duration || frameData?.Length != bones.Length * frames
            || !result.AsSpan(timeline).SequenceEqual(original.AsSpan(info.TimelineOffset)))
            throw new InvalidDataException("The retargeted PAP failed structural verification.");
        return result;
    }
}
