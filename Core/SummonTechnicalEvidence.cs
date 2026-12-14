using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed class SummonBoneIds
    {
        internal readonly Dictionary<string, string> ByName = new(StringComparer.Ordinal);
        internal readonly Dictionary<int, string> ByIndex = [];
        internal string Index(int index) => ByIndex.TryGetValue(index, out var id) ? id : ByIndex[index] = "bone-" + Guid.NewGuid().ToString("N")[..12];
        internal string Name(string name) => ByName.TryGetValue(name, out var id) ? id : ByName[name] = "bone-" + Guid.NewGuid().ToString("N")[..12];
    }

    private static JsonArray Numbers(IEnumerable<int> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
    private static JsonArray Scalars(IEnumerable<float> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(float.IsFinite(v) ? (double)v : (double?)null)).ToArray());

    internal static JsonObject SummonSkeletonEvidence(byte[] bytes, SummonBoneIds ids, CancellationToken token)
    {
        var result = new JsonObject { ["ByteCount"] = bytes.Length };
        var stage = "SkeletonHeader";
        try
        {
            var offset = bytes.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
            if (bytes.Length > 2 * 1024 * 1024 || offset < 16) throw new InvalidDataException();
            result["ContainerOffset"] = offset; stage = "SkeletonContainer";
            var objects = new TagReader(bytes[offset..], valueLimit: 100_000).Read();
            stage = "SkeletonHierarchy";
            var rigs = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkaSkeleton").ToArray();
            result["RigCount"] = rigs.Length;
            if (rigs.Length != 1) { result["Status"] = "AmbiguousSkeletonRigs"; return result; }
            var rig = rigs[0];
            var bones = (object?[])rig["bones"]!; var parents = ((object?[])rig["parentIndices"]!).Select(Convert.ToInt32).ToArray();
            var rest = (object?[])rig["referencePose"]!;
            if (bones.Length > 512) throw new InvalidDataException();
            result["BoneCount"] = bones.Length; result["ParentCount"] = parents.Length; result["RestCount"] = rest.Length;
            for (var i = 0; i < bones.Length; i++)
            {
                var name = ((Dictionary<string, object?>)bones[i]!)["name"] as string ?? "";
                ids.ByName.TryAdd(name, ids.Index(i));
            }
            var rows = new JsonArray(); result["Bones"] = rows;
            for (var i = 0; i < bones.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var parent = i < parents.Length ? parents[i] : -2;
                var children = parents.Count(p => p == i);
                var row = new JsonObject { ["Id"] = ids.Index(i), ["Parent"] = parent >= 0 && parent < bones.Length ? ids.Index(parent) : null,
                    ["ParentState"] = parent == -1 ? "Unparented" : parent >= 0 && parent < bones.Length ? "Linked" : "Invalid",
                    ["Role"] = parent == -1 ? "Root" : children == 0 ? "Leaf" : "Branch", ["ChildCount"] = children,
                    ["DirectRootChild"] = parent >= 0 && parent < parents.Length && parents[parent] == -1 };
                if (i < rest.Length && rest[i] is float[] pose) row["NeutralTransform"] = Scalars(pose);
                rows.Add(row);
            }
            try { _ = ReadSummonRig(bytes); result["Status"] = "Validated"; }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { result["Status"] = "UnsupportedSkeletonHierarchy"; result["Failure"] = SummonFailureEvidence(ex, "SkeletonValidation"); }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { result["Status"] = "SkeletonInspectionUnavailable"; result["Failure"] = SummonFailureEvidence(ex, stage); }
        return result;
    }

    internal static JsonObject SummonAnimationEvidence(byte[] bytes, SummonBoneIds ids, bool skeletonLinked, CancellationToken token,
        Dictionary<int, string>? clipIds = null)
    {
        var result = new JsonObject { ["ByteCount"] = bytes.Length, ["SkeletonLinked"] = skeletonLinked };
        var stage = "PapHeader";
        try
        {
            if (bytes.Length < 26 || bytes.Length > 64 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)) throw new InvalidDataException();
            result["Version"] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
            result["DeclaredClipCount"] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
            result["ModelType"] = bytes[12]; result["Variant"] = bytes[13];
            var start = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18)); var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
            result["ContainerOffset"] = start; result["TimelineOffset"] = end; stage = "PapSectionBounds";
            if (start < 26 || end <= start || end > bytes.Length) throw new InvalidDataException();
            result["ContainerByteCount"] = end - start; stage = "AnimationContainer";
            List<Dictionary<string, object?>> objects;
            try { objects = new TagReader(bytes[start..end], valueLimit: 12_000_000, allowPredictivePadding: true).Read(); }
            catch (InvalidDataException ex) when (SummonFailureEvidence(ex, stage)["Code"]?.GetValue<string>() == "NonFiniteFloat")
            {
                result["Failure"] = SummonFailureEvidence(ex, stage);
                objects = new TagReader(bytes[start..end], valueLimit: 12_000_000, allowPredictivePadding: true,
                    diagnosticNonFiniteTransforms: true).Read();
                result["DiagnosticRecovery"] = "FixedWidthTransformsOnly";
            }
            result["ObjectCount"] = objects.Count;
            result["BindingCount"] = objects.Count(o => o.GetValueOrDefault("$class") as string == "hkaAnimationBinding");
            stage = "AnimationBindings";
            var clips = new JsonArray(); result["Clips"] = clips;
            var orderedBindings = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkaAnimationBinding").ToArray();
            var containers = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer").ToArray();
            if (containers.Length == 1 && containers[0].GetValueOrDefault("bindings") is object?[] references)
            {
                if (references.Length > 128 || references.Distinct().Count() != references.Length)
                    throw new InvalidDataException("Unsupported summon clip references.");
                orderedBindings = references.Select(reference =>
                {
                    var objectIndex = Convert.ToInt32(reference) - 1;
                    if (objectIndex < 0 || objectIndex >= objects.Count || objects[objectIndex].GetValueOrDefault("$class") as string != "hkaAnimationBinding")
                        throw new InvalidDataException("Unsupported summon clip references.");
                    return objects[objectIndex];
                }).ToArray();
                result["BindingOrder"] = "ContainerReferences";
            }
            else result["BindingOrder"] = "ObjectDeclaration";
            foreach (var binding in orderedBindings.Take(128))
            {
                token.ThrowIfCancellationRequested();
                var index = Convert.ToInt32(binding.GetValueOrDefault("animation") ?? 0) - 1;
                if (index < 0 || index >= objects.Count) { clips.Add(new JsonObject { ["Status"] = "InvalidClipReference" }); continue; }
                stage = "ClipMetadata";
                var animation = objects[index]; var codec = animation.GetValueOrDefault("$class") as string;
                // Never copy arbitrary class/string values from the source.
                var encoding = codec switch { "hkaInterleavedUncompressedAnimation" => "Uncompressed", "hkaSplineCompressedAnimation" => "Spline",
                    "hkaPredictiveCompressedAnimation" => "Predictive", "hkaQuantizedAnimation" => "Quantized", _ => "Unknown" };
                clipIds ??= [];
                if (!clipIds.TryGetValue(clips.Count, out var clipId)) clipIds[clips.Count] = clipId = "clip-" + Guid.NewGuid().ToString("N")[..12];
                var clip = new JsonObject { ["Id"] = clipId, ["Index"] = clips.Count, ["Encoding"] = encoding };
                clips.Add(clip);
                foreach (var key in new[] { "duration", "numberOfTransformTracks", "numberOfFloatTracks", "numFrames", "numBlocks", "maxFramesPerBlock", "maskAndQuantizationSize", "frameDuration", "blockDuration", "blockInverseDuration" })
                    if (animation.GetValueOrDefault(key) is int integer) clip[key] = integer;
                    else if (animation.GetValueOrDefault(key) is float scalar && float.IsFinite(scalar)) clip[key] = scalar;
                clip["Blend"] = Convert.ToInt32(binding.GetValueOrDefault("blendHint") ?? 0);
                clip["HasExtractedMotion"] = animation.GetValueOrDefault("extractedMotion") is int motion && motion != 0;
                clip["AnnotationTrackCount"] = (animation.GetValueOrDefault("annotationTracks") as object?[])?.Length ?? 0;
                foreach (var key in new[] { "blockOffsets", "floatBlockOffsets", "transformOffsets", "floatOffsets", "intArrayOffsets", "floatArrayOffsets" })
                    if (animation.GetValueOrDefault(key) is object?[] values && values.Length <= 4096 && values.All(v => v is int)) clip[key] = Numbers(values.Select(Convert.ToInt32));
                var indices = (binding.GetValueOrDefault("transformTrackToBoneIndices") as object?[] ?? []).Select(Convert.ToInt32).Take(2048).ToArray();
                var tracks = new JsonArray(); clip["Tracks"] = tracks;
                var poses = animation.GetValueOrDefault("transforms") as object?[];
                clip["BindingCount"] = indices.Length;
                if (poses is not null) clip["StoredTransformCount"] = poses.Length;
                stage = "ClipMotion";
                for (var track = 0; track < indices.Length; track++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = new JsonObject { ["Bone"] = ids.Index(indices[track]), ["InvalidBinding"] = indices[track] < 0 };
                    tracks.Add(row);
                    if (poses is null || poses.Length % indices.Length != 0) continue;
                    var frames = poses.Length / indices.Length;
                    var min = Enumerable.Repeat(float.PositiveInfinity, 12).ToArray(); var max = Enumerable.Repeat(float.NegativeInfinity, 12).ToArray();
                    for (var frame = 0; frame < frames; frame++)
                    {
                        if ((frame & 255) == 0) token.ThrowIfCancellationRequested();
                        if (poses[frame * indices.Length + track] is not float[] { Length: 12 } pose) throw new InvalidDataException();
                        for (var c = 0; c < 12; c++)
                            if (float.IsFinite(pose[c])) { min[c] = Math.Min(min[c], pose[c]); max[c] = Math.Max(max[c], pose[c]); }
                    }
                    row["TransformMinimum"] = Scalars(min); row["TransformMaximum"] = Scalars(max); row["FrameCount"] = frames;
                    var samples = new JsonArray(); row["RepresentativeTransforms"] = samples;
                    foreach (var frame in new[] { 0, frames / 4, frames / 2, frames * 3 / 4, frames - 1 }.Where(f => f >= 0).Distinct())
                        samples.Add(new JsonObject { ["Frame"] = frame, ["Transform"] = Scalars((float[])poses[frame * indices.Length + track]!) });
                }
                clip["MotionCoverage"] = poses is null ? "CompressedMetadataOnly" : "AllStoredFrames";
                if (poses is not null && result["DiagnosticRecovery"] is not null)
                {
                    clip["NonFiniteTransforms"] = SummonNonFiniteTransforms(poses, indices, ids, token);
                    if (clip["NonFiniteTransforms"] is not null) clip["MotionCoverage"] = "AllStoredFramesWithNonFiniteValues";
                }
                if (encoding == "Spline")
                {
                    var blocks = new JsonArray(); clip["SplineTranslationRanges"] = blocks;
                    try
                    {
                        _ = RewriteSummonSpline(animation, indices, indices, new("report", [], [], []), false, new HashSet<int>(), default, token,
                            (block, track, mask, ranges) => blocks.Add(new JsonObject
                            {
                                ["Block"] = block, ["Bone"] = ids.Index(indices[track]), ["Quantization"] = mask[0],
                                ["TranslationMask"] = mask[1], ["RotationMask"] = mask[2], ["ScaleMask"] = mask[3],
                                ["TranslationMinimum"] = Scalars(ranges[..3]), ["TranslationMaximum"] = Scalars(ranges[3..]),
                            }));
                        clip["MotionCoverage"] = "SplineControlRanges";
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { clip["SplineInspection"] = "UnsupportedSplineLayout"; clip["Failure"] = SummonFailureEvidence(ex, "SplineControlRanges"); }
                }
            }
            result["Status"] = result["DiagnosticRecovery"] is null ? "Inspected" : "InspectedWithNonFiniteTransforms";
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { result["Status"] = "AnimationInspectionIncomplete"; result["Failure"] = SummonFailureEvidence(ex, stage); }
        return result;
    }

    internal static JsonObject SummonModelEvidence(byte[] bytes, SummonBoneIds ids, CancellationToken token)
    {
        var result = new JsonObject { ["ByteCount"] = bytes.Length };
        var stage = "ModelHeader";
        try
        {
            int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at, 2));
            int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at, 4));
            if (bytes.Length < 68 || bytes.Length > 64 * 1024 * 1024) throw new InvalidDataException();
            result["Version"] = I32(0); result["LodCount"] = bytes[64]; result["Flags"] = bytes[66];
            var declarations = U16(12); result["VertexDeclarationCount"] = declarations;
            if (declarations > 1024) throw new InvalidDataException();
            stage = "ModelStringTable";
            var stringHeader = checked(68 + declarations * 136); var stringStart = stringHeader + 8; var stringSize = I32(stringHeader + 4);
            if (stringSize < 0 || stringStart > bytes.Length - stringSize) throw new InvalidDataException();
            stage = "ModelLayout";
            var header = checked(stringStart + stringSize); var meshes = U16(header + 4); var boneCount = U16(header + 12);
            result["MeshCount"] = meshes; result["BoneCount"] = boneCount; result["BoneTableCount"] = U16(header + 14);
            result["MaterialCount"] = U16(header + 10); result["ElementCount"] = U16(header + 24);
            result["AuxiliaryCounts"] = Numbers(new[] { U16(header + 38), U16(header + 48), U16(header + 50), U16(header + 52) });
            if (meshes > 1024 || boneCount > 512) throw new InvalidDataException();
            var lod = checked(header + 56 + U16(header + 24) * 32); var meshStart = checked(lod + 180);
            var rows = new JsonArray(); result["Meshes"] = rows;
            stage = "ModelMeshes";
            for (var mesh = 0; mesh < meshes; mesh++)
            {
                token.ThrowIfCancellationRequested(); var at = meshStart + mesh * 36;
                var row = new JsonObject { ["VertexCount"] = U16(at), ["IndexCount"] = I32(at + 4), ["BoneTable"] = U16(at + 14),
                    ["StreamCount"] = bytes[at + 35], ["Strides"] = Numbers(bytes.AsSpan(at + 32, 3).ToArray().Select(b => (int)b)) };
                rows.Add(row); var formats = new JsonArray(); row["VertexFormats"] = formats;
                if (mesh >= declarations) continue;
                for (var v = 0; v < 17; v++)
                {
                    var declaration = 68 + mesh * 136 + v * 8; if (bytes[declaration] == 255) break;
                    formats.Add(new JsonObject { ["Stream"] = bytes[declaration], ["Type"] = bytes[declaration + 2], ["Usage"] = bytes[declaration + 3], ["UsageIndex"] = bytes[declaration + 4] });
                }
            }
            stage = "ModelBoneBindings";
            var bonesAt = checked(meshStart + meshes * 36 + U16(header + 6) * 4 + U16(header + 8) * 16 + U16(header + 10) * 4);
            var bones = new JsonArray(); result["ModelBoneIds"] = bones;
            for (var b = 0; b < boneCount; b++)
            {
                var relative = I32(bonesAt + b * 4);
                if (relative < 0 || relative >= stringSize) throw new InvalidDataException();
                var count = bytes.AsSpan(stringStart + relative, stringSize - relative).IndexOf((byte)0); if (count < 0) throw new InvalidDataException();
                bones.Add(ids.Name(Encoding.UTF8.GetString(bytes, stringStart + relative, count)));
            }
            stage = "ModelBoneTables";
            var tablesAt = bonesAt + boneCount * 4; var tables = new JsonArray(); result["BoneTables"] = tables;
            var tableCount = U16(header + 14); if (tableCount > 1024) throw new InvalidDataException();
            for (var t = 0; t < tableCount; t++)
            {
                var at = tablesAt + t * 4; var first = checked(at + U16(at) * 4); var count = U16(at + 2); if (count > 512) throw new InvalidDataException();
                var entries = new JsonArray(); tables.Add(entries);
                for (var b = 0; b < count; b++) { var index = U16(first + b * 2); entries.Add(index < bones.Count ? bones[index]?.GetValue<string>() : "InvalidBinding"); }
            }
            stage = "ModelBounds";
            var cursor = checked(tablesAt + tableCount * 4 + U16(header + 44) * 2
                + U16(header + 16) * 16 + U16(header + 18) * 12 + U16(header + 20) * 4);
            var mapSize = I32(cursor); if (mapSize < 0 || mapSize > bytes.Length) throw new InvalidDataException();
            cursor = checked(cursor + 4 + mapSize);
            var boundsAt = checked(cursor + 1 + bytes[cursor]);
            var bounds = new JsonArray(); result["Bounds"] = bounds;
            for (var box = 0; box < boneCount + 4; box++)
            {
                var values = new float[8];
                for (var c = 0; c < 8; c++) values[c] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(boundsAt + box * 32 + c * 4, 4));
                bounds.Add(new JsonObject { ["Bone"] = box >= 4 ? bones[box - 4]?.GetValue<string>() : null,
                    ["Role"] = box < 4 ? "GlobalBounds" : "BoneBounds", ["Values"] = Scalars(values) });
            }
            result["Status"] = "Inspected";
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { result["Status"] = "ModelInspectionIncomplete"; result["Failure"] = SummonFailureEvidence(ex, stage); }
        return result;
    }
}
