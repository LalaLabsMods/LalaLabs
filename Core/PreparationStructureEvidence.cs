using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Failure inspection deliberately does not require a known rig or matching
    // binding dimensions. Its output is evidence, never a repaired/native PAP.
    internal static JsonObject PreparationStructureEvidence(byte[] bytes, CancellationToken token)
    {
        var result = new JsonObject { ["SchemaVersion"] = 1,
            ["Scope"] = "Managed report-only structure; no repair, skeleton inference, native sampling or playback approval." };
        try
        {
            token.ThrowIfCancellationRequested();
            if (bytes.Length is < 26 or > AnimationEditByteLimit || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8))
                throw new InvalidDataException("Invalid PAP header.");
            var start = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
            var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
            if (start < 26 || end <= start || end > bytes.Length) throw new InvalidDataException("Invalid PAP offsets.");
            result["ContainerOffset"] = start;
            result["ContainerBytes"] = end - start;
            var source = bytes[start..end];
            var reader = new TagReader(source, valueLimit: 8_000_000, allowPredictivePadding: true);
            List<Dictionary<string, object?>> objects;
            try { objects = reader.Read(); }
            catch (Exception ex) when (ex is System.Text.DecoderFallbackException
                || ex is InvalidDataException && ex.Message == "Non-finite float.")
            {
                result["ParserFailure"] = SummonFailureEvidence(ex, "ContainerRead");
                // Report memory only: retain invalid transform scalars for counting,
                // or replace a malformed binding name. Other fields stay strict.
                reader = new TagReader(source, valueLimit: 8_000_000, allowPredictivePadding: true,
                    diagnosticNonFiniteTransforms: true) { DiagnosticInvalidBindingName = true };
                objects = reader.Read();
                if (ex is System.Text.DecoderFallbackException && !reader.InvalidBindingNameObserved) throw;
                result["DiagnosticRecovery"] = ex is System.Text.DecoderFallbackException
                    ? "InvalidBindingNamePlaceholderOnly" : "NonFiniteTransformMeasurementsOnly";
            }
            result["ObjectCount"] = objects.Count;
            var clips = new JsonArray(); result["Clips"] = clips;
            var bindings = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkaAnimationBinding").ToArray();
            result["BindingCount"] = bindings.Length;
            result["BindingsOmitted"] = Math.Max(0, bindings.Length - 16);
            foreach (var binding in bindings.Take(16))
            {
                token.ThrowIfCancellationRequested();
                var index = Convert.ToInt32(binding.GetValueOrDefault("animation")) - 1;
                var clip = new JsonObject { ["Index"] = clips.Count, ["BindingObjectIndex"] = objects.IndexOf(binding), ["AnimationObjectIndex"] = index };
                clips.Add(clip);
                if (index < 0 || index >= objects.Count) { clip["Status"] = "InvalidAnimationReference"; continue; }
                var motion = objects[index];
                var codec = motion.GetValueOrDefault("$class") as string;
                clip["Codec"] = codec switch { "hkaInterleavedUncompressedAnimation" or "hkaSplineCompressedAnimation" or "hkaPredictiveCompressedAnimation" or "hkaQuantizedAnimation" => codec, _ => "Unknown" };
                var declared = Convert.ToInt32(motion.GetValueOrDefault("numberOfTransformTracks"));
                var bones = (binding.GetValueOrDefault("transformTrackToBoneIndices") as object?[] ?? []).Select(Convert.ToInt32).ToArray();
                clip["DeclaredTransformTracks"] = declared;
                clip["BindingCount"] = bones.Length;
                clip["BindingCountMatchesDeclared"] = bones.Length == declared;
                clip["IdentityBinding"] = bones.Length == 0;
                clip["BindingIndices"] = Numbers(bones.Take(4096));
                clip["BindingIndicesOmitted"] = Math.Max(0, bones.Length - 4096);
                clip["Blend"] = Convert.ToInt32(binding.GetValueOrDefault("blendHint"));
                var duration = Convert.ToSingle(motion.GetValueOrDefault("duration"));
                clip["Duration"] = float.IsFinite(duration) ? JsonValue.Create(duration) : null;
                clip["FloatTracks"] = Convert.ToInt32(motion.GetValueOrDefault("numberOfFloatTracks"));
                clip["StoredFloatValues"] = (motion.GetValueOrDefault("floats") as object?[])?.Length ?? 0;
                clip["AnnotationTrackCount"] = (motion.GetValueOrDefault("annotationTracks") as object?[])?.Length ?? 0;
                clip["HasExtractedMotion"] = Convert.ToInt32(motion.GetValueOrDefault("extractedMotion")) != 0;
                if (codec != "hkaInterleavedUncompressedAnimation" || motion.GetValueOrDefault("transforms") is not object?[] poses)
                { clip["Status"] = "MetadataOnly"; continue; }
                clip["StoredTransformCount"] = poses.Length;
                if (declared is < 1 or > 512) { clip["Status"] = "DimensionsOutsideEvidenceLimit"; continue; }
                var frames = poses.Length / declared;
                clip["CompleteFrames"] = frames;
                clip["TransformRemainder"] = poses.Length % declared;
                clip["UnmappedStoredTracks"] = Math.Max(0, declared - bones.Length);
                if (frames == 0) { clip["Status"] = "NoCompleteFrames"; continue; }
                var tracks = new JsonArray(); clip["Tracks"] = tracks;
                for (var track = 0; track < declared; track++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = new JsonObject { ["Track"] = track,
                        ["BoneIndex"] = bones.Length == 0 ? JsonValue.Create(track) : track < bones.Length ? JsonValue.Create(bones[track]) : null };
                    tracks.Add(row);
                    var min = Enumerable.Repeat(float.PositiveInfinity, 12).ToArray();
                    var max = Enumerable.Repeat(float.NegativeInfinity, 12).ToArray();
                    var invalid = 0;
                    var nan = new int[12]; var positive = new int[12]; var negative = new int[12];
                    int? firstInvalidFrame = null;
                    for (var frame = 0; frame < frames; frame++)
                    {
                        if ((frame & 255) == 0) token.ThrowIfCancellationRequested();
                        if (poses[frame * declared + track] is not float[] { Length: 12 } transform)
                            throw new InvalidDataException("Invalid transform shape.");
                        for (var c = 0; c < 12; c++)
                            if (!float.IsFinite(transform[c]))
                            {
                                invalid++; firstInvalidFrame ??= frame;
                                if (float.IsNaN(transform[c])) nan[c]++;
                                else if (transform[c] > 0) positive[c]++; else negative[c]++;
                            }
                            else { min[c] = Math.Min(min[c], transform[c]); max[c] = Math.Max(max[c], transform[c]); }
                    }
                    row["Minimum"] = Scalars(min); row["Maximum"] = Scalars(max); row["NonFiniteComponents"] = invalid;
                    if (invalid > 0)
                    {
                        row["FirstNonFiniteFrame"] = firstInvalidFrame;
                        row["NonFiniteByComponent"] = new JsonObject { ["NaN"] = Numbers(nan),
                            ["PositiveInfinity"] = Numbers(positive), ["NegativeInfinity"] = Numbers(negative) };
                    }
                    var samples = new JsonArray(); row["RepresentativeTransforms"] = samples;
                    foreach (var frame in new[] { 0, frames / 2, frames - 1 }.Distinct())
                        samples.Add(new JsonObject { ["Frame"] = frame, ["Transform"] = Scalars((float[])poses[frame * declared + track]!) });
                }
                clip["Status"] = poses.Length % declared == 0 ? "StoredTracksMeasured" : "CompleteFramesMeasuredWithRemainder";
            }
            result["Status"] = result["DiagnosticRecovery"] is not null ? "DiagnosticMeasurementsOnly" : "Inspected";
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            result["Status"] = "InspectionIncomplete";
            result["ParserFailure"] ??= SummonFailureEvidence(ex, "ContainerRead");
            result["FinalFailure"] = SummonFailureEvidence(ex, "StructureEvidence");
        }
        return result;
    }
}
