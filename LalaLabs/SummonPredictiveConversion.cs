using LalaTrainer.Core;

namespace LalaLabs;

internal static class SummonPredictiveConversion
{
    internal static byte[] Adjust(byte[] source, byte[] skeleton, YasMotionTransfer.FaceRig rig,
        bool sizing, bool position, bool position2, CancellationToken token,
        Func<byte[], byte[], CancellationToken, byte[]>? decode, float sizeFactor = .5f, System.Numerics.Vector3? positionOffset = null)
    {
        token.ThrowIfCancellationRequested();
        try { return PapInspector.AdjustSummon(source, rig, sizing, position, token, position2, sizeFactor: sizeFactor, positionOffset: positionOffset); }
        catch (InvalidDataException error) when (decode is not null
            && PapInspector.SummonFailureEvidence(error, "SummonAdjustment")["Code"]?.GetValue<string>() == "UnsupportedClipFeatures")
        {
            // The injected game sampler validates the known native schema before
            // loading anything. Here we also validate the source dimensions and
            // decoded result independently before staging the adjusted output.
            var decoded = Decode(source, skeleton, rig, token, decode);
            token.ThrowIfCancellationRequested();
            return PapInspector.AdjustSummon(decoded, rig, sizing, position, token, position2, sizeFactor: sizeFactor, positionOffset: positionOffset);
        }
    }

    internal static byte[] Decode(byte[] source, byte[] skeleton, YasMotionTransfer.FaceRig rig, CancellationToken token,
        Func<byte[], byte[], CancellationToken, byte[]> decode,
        Action<PapInspector.SummonPredictiveClip>? before = null, Action<PapInspector.SummonPredictiveClip>? after = null)
    {
        var clips = PapInspector.IsolateSummonPredictiveClips(source, rig.Names.Length, token);
        var replacements = new Dictionary<int, byte[]>();
        foreach (var clip in clips)
        {
            token.ThrowIfCancellationRequested(); before?.Invoke(clip);
            var decoded = decode(clip.Source, skeleton, token);
            try { PapInspector.ValidateSampledSummonPap(clip.Source, decoded, rig, clip.Frames, token); }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            { PapInspector.MarkSummonFailureStage(ex, "DecodedMotionValidation"); throw; }
            replacements.Add(clip.Index, decoded); after?.Invoke(clip);
        }
        return PapInspector.MergeSummonPredictiveClips(source, replacements, rig, token);
    }
}
