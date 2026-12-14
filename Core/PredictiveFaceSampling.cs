using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Canonicalise reflected SDK metadata, never compression data, before native
    // face sampling. The source remains untouched and is still used for retargeting.
    internal static byte[] PreparePredictiveFaceSampling(byte[] source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = InspectDiagnostic(source, 8_000_000, allowPredictivePadding: true);
        if (source.Length > 8 * 1024 * 1024 || info.ModelType != 0 || info.Variant != 0 || info.PapAnimationCount != 1
            || info.Motions.SingleOrDefault() is not { Codec: "hkaPredictiveCompressedAnimation", Blend: 0, Tracks: > 0 and <= 80 })
            throw new InvalidDataException("Unsupported predictive facial sampling layout.");
        // Keep already-supported exports on their existing path. Only an unknown
        // schema prefix can enter canonicalisation; other preflight failures stand.
        try { _ = PredictiveFaceFrameCount(source, info); return source; }
        catch (InvalidDataException ex) when (ex.Message == "Unvalidated predictive schema.") { }
        var temporary = source.ToArray(); temporary[12] = 3;
        var container = ReadSummonContainer(temporary);
        ValidateSummonPredictiveSchema(container.Reader);
        if (container.Objects.Count != 4) throw new InvalidDataException("Unsupported predictive facial container.");
        var hk = SerializeSummonObjects(container, container.Objects, [], token, SummonPredictiveTemplateFor(container.Reader));
        var output = new byte[checked(info.HavokOffset + hk.Length + source.Length - info.TimelineOffset)];
        source.AsSpan(0, info.HavokOffset).CopyTo(output); hk.CopyTo(output, info.HavokOffset);
        source.AsSpan(info.TimelineOffset).CopyTo(output.AsSpan(info.HavokOffset + hk.Length));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22), info.HavokOffset + hk.Length);
        var verified = InspectDiagnostic(output, 8_000_000, allowPredictivePadding: true);
        var frames = PredictiveFaceFrameCount(output, verified);
        var check = output.ToArray(); check[12] = 3;
        var decoded = ReadSummonContainer(check);
        if (PredictiveSummonFrameCount(check, InspectDiagnostic(check, allowPredictivePadding: true), 80) != frames
            || !SameSummonValue(container.Objects[3], decoded.Objects[3])
            || !verified.Motions[0].TrackToBone.SequenceEqual(info.Motions[0].TrackToBone)
            || verified.Motions[0].Binding != info.Motions[0].Binding || verified.Motions[0].Duration != info.Motions[0].Duration)
            throw new InvalidDataException("Predictive facial wrapper failed payload verification.");
        return output;
    }
}
