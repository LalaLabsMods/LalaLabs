namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static bool IsStandardQuantizedEditing(DiagnosticPap info) => info is
        { DeclaredModel: "C0101", ModelType: 0, Variant: 0, PapAnimationCount: 1 }
        && info.Motions.SingleOrDefault() is { Codec: "hkaQuantizedAnimation", Blend: 0, Binding: "skeleton", Tracks: >= 60 and <= 166 } motion
        && motion.TrackToBone.Length == motion.Tracks && motion.TrackToBone.All(b => b is >= 1 and <= 166)
        && motion.TrackToBone.Zip(motion.TrackToBone.Skip(1), (a,b) => a < b).All(x => x);

    internal static bool IsCompactQuantizedEditing(DiagnosticPap info) => IsStandardQuantizedEditing(info) || info is
        { DeclaredModel: "C0101", ModelType: 0, Variant: 0, PapAnimationCount: 1 }
        && info.Motions.SingleOrDefault() is { Codec: "hkaQuantizedAnimation", Blend: 0, Binding: "c0101", Tracks: 153 } motion
        && motion.TrackToBone.Select(b=>(int)b).SequenceEqual(Enumerable.Range(1,153));

    internal static byte[] DecodeCompactQuantizedEditing(byte[] original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = InspectDiagnostic(original, AnimationEditValueLimit);
        if (!IsCompactQuantizedEditing(info)) throw new InvalidDataException("This quantized animation layout has not been validated for editing yet.");
        // The same bounded managed decoder used by conversion, with a separate
        // strict 154-bone or standard 167-bone C0101 editing contract. No proportion transfer or
        // facial-cue removal is performed when editing a working animation.
        var clip = ReadNoffleQuantized(original, token, compactEditing:true);
        var bones = clip.Pap.Indices;
        var poses = DecodeQuantizedFrames(clip,bones,token);
        var motion = bones.Select((bone,track)=>(bone,track)).ToDictionary(p=>p.bone,
            p=>Enumerable.Range(0,clip.Frames).Select(f=>(float[])poses[f*bones.Length+p.track]!).ToArray());
        return WriteSampledPap(original,info,bones,motion,clip.Frames,targetModel:101,bindingName:clip.Pap.BindingName,
            verificationValueLimit:AnimationEditValueLimit);
    }
}
