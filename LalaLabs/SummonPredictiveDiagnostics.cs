using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class SummonPredictiveDiagnostics
{
    internal static JsonObject Inspect(byte[] source, byte[]? skeleton, YasMotionTransfer.FaceRig? rig,
        PapInspector.SummonBoneIds ids, Dictionary<int, string> clipIds, CancellationToken token,
        Func<byte[], byte[], CancellationToken, byte[]>? decode)
    {
        var report = new JsonObject { ["Scope"] = "DiagnosticOnly", ["Status"] = "NotAttempted", ["DecodeSucceeded"] = false };
        if (skeleton is null || rig is null)
        { report["Reason"] = "ReferenceSkeletonUnavailableOrAmbiguous"; return report; }
        var stage = "PredictivePreflight";
        try
        {
            token.ThrowIfCancellationRequested();
            if (decode is null) { report["Reason"] = "GameDecoderUnavailable"; return report; }
            var clipReports = new JsonArray(); report["PredictiveClips"] = clipReports;
            JsonObject? current = null;
            byte[] decoded;
            try
            {
                decoded = SummonPredictiveConversion.Decode(source, skeleton, rig, token, decode, clip =>
                {
                    stage = "PredictivePreflight";
                    if (!clipIds.TryGetValue(clip.Index, out var id)) clipIds[clip.Index] = id = "clip-" + Guid.NewGuid().ToString("N")[..12];
                    current = new JsonObject { ["Id"] = id, ["Index"] = clip.Index, ["ExpectedFrames"] = clip.Frames, ["Status"] = "Preflight" };
                    clipReports.Add(current);
                    var info = PapInspector.InspectDiagnostic(clip.Source, 12_000_000, allowPredictivePadding: true);
                    _ = PapInspector.PredictiveSummonFrameCount(clip.Source, info, rig.Names.Length);
                    current["ExpectedTracks"] = info.Motions.Single().Tracks;
                    current["Preflight"] = "ValidatedKnownPredictiveLayout"; current["Status"] = "Sampling";
                    stage = "NativePredictiveSampling";
                }, _ => { current!["Status"] = "DecodedAndValidated"; stage = "MultiClipRebuild"; });
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                if (stage == "MultiClipRebuild") report["RebuildFailure"] = PapInspector.SummonFailureEvidence(ex, stage);
                else if (current is not null) { current["Status"] = "Failed"; current["Failure"] = PapInspector.SummonFailureEvidence(ex, stage); }
                throw;
            }
            token.ThrowIfCancellationRequested();
            stage = "DecodedMotionValidation";
            var count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8));
            AddDecodedEvidence(report, source, decoded, rig, ids, clipIds,
                count == 1 ? PapInspector.SummonPredictiveStoredFrames(source, rig.Names.Length) : -1, token);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            report["Status"] = "Failed";
            var failure = PapInspector.SummonFailureEvidence(ex, stage);
            report["Failure"] = failure;
            if (failure["ClipIndex"] is JsonValue failedIndex && failedIndex.TryGetValue<int>(out var index)
                && clipIds.TryGetValue(index, out var clipId) && report["PredictiveClips"] is JsonArray clipReports
                && !clipReports.Any(c => c?["Index"]?.GetValue<int>() == index))
                clipReports.Add(new JsonObject { ["Id"] = clipId, ["Index"] = index, ["Status"] = "Failed", ["Failure"] = failure.DeepClone() });
            if (failure["Code"]?.GetValue<string>() == "NonFiniteNativeTransform") report["NonFiniteValuesDetected"] = true;
        }
        return report;
    }

    internal static void AddDecodedEvidence(JsonObject report, byte[] source, byte[] decoded, YasMotionTransfer.FaceRig rig,
        PapInspector.SummonBoneIds ids, Dictionary<int, string> clipIds, int frames, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8)) == 1)
            PapInspector.ValidateSampledSummonPap(source, decoded, rig, frames, token);
        else PapInspector.ValidateMultiClipSummonDecode(source, decoded, rig, token);
        report["DecodeSucceeded"] = true;
        report["BoneBindingsValid"] = true; report["DecodedPredictiveTransformsFinite"] = true;
        var motion = PapInspector.SummonAnimationEvidence(decoded, ids, true, token, clipIds);
        report["Motion"] = motion;
        // Untouched spline clips retain compressed coverage; do not imply that
        // their complete decoded motion was sampled alongside predictive clips.
        report["AllStoredTransformsFinite"] = motion["Clips"] is JsonArray allClips
            && allClips.All(c => c?["Encoding"]?.GetValue<string>() == "Uncompressed")
                ? motion["Status"]?.GetValue<string>() == "Inspected" : (bool?)null;
        var checks = new JsonObject(); var failures = new JsonObject(); var repairs = new JsonObject();
        report["DecodedAdjustmentChecks"] = checks; report["DecodedAdjustmentFailures"] = failures;
        report["DecodedAdjustmentRepairs"] = repairs;
        foreach (var method in new[] { "Sizing", "Position", "Position2" })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var bones = new JsonArray();
                _ = PapInspector.AdjustSummon(decoded, rig, method == "Sizing", method == "Position", token, method == "Position2",
                    bone => bones.Add(ids.Index(bone)));
                checks[method] = "Supported";
                if (bones.Count > 0) repairs[method] = new JsonObject { ["Method"] = "InvalidLeafTrackReferencePose", ["Bones"] = bones };
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            { checks[method] = "Unsupported"; failures[method] = PapInspector.SummonFailureEvidence(ex, "DecodedAdjustmentValidation"); }
        }
        report["Status"] = "DecodedAndInspected";
    }
}
