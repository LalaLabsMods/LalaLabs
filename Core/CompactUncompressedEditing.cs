namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Sparse tracks keep their original bone indices; missing tracks do not
    // change the receiving rig. Proportion validation below is still required.
    internal static bool IsCompactC0801UncompressedEditing(DiagnosticPap info) => info is
        { DeclaredModel: "C0801", ModelType: 0, Variant: 0, PapAnimationCount: 1 }
        && info.Motions.SingleOrDefault() is { Codec: "hkaInterleavedUncompressedAnimation", Blend: 0,
            Tracks: > 0 and <= 153, Binding: "c0801" } motion
        && motion.TrackToBone.Length == motion.Tracks
        && motion.TrackToBone.All(b => b is >= 1 and <= 153)
        && motion.TrackToBone.Zip(motion.TrackToBone.Skip(1), (a, b) => a < b).All(ordered => ordered);

    internal static void ValidateCompactC0801UncompressedEditing(byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > AnimationEditByteLimit) throw new InvalidDataException("This animation exceeds the editing size limit.");
        var info = InspectDiagnostic(bytes, AnimationEditValueLimit);
        if (!IsCompactC0801UncompressedEditing(info)) throw new InvalidDataException("This C0801 body layout has not been validated for editing.");
        var motion = info.Motions.Single();
        var pap = ReadYasPap(bytes, AnimationEditValueLimit);
        if (!float.IsFinite(motion.Duration) || motion.Duration <= 0 || motion.Duration > 240
            || pap.Animation.GetValueOrDefault("transforms") is not object?[] poses || poses.Length < 2 * motion.Tracks
            || poses.Length % motion.Tracks != 0 || poses.Length > AnimationEditTransformLimit || poses.Length / motion.Tracks > AnimationEditFrameLimit
            || Convert.ToInt32(pap.Animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0)
            throw new InvalidDataException("This C0801 body exceeds the supported editing dimensions or timing.");
        var profile = Inspect(bytes);
        if (profile.ComparedTracks < 60 || profile.MatchedTracks < profile.ComparedTracks * .95
            || !profile.ProfileReference.Contains("c0801", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This animation's body proportions do not match the verified C0801 editing reference.");
        // The report's working 167-bone mapper has this reference's exact identity.
        // Validation never modifies the working clip or retargets its proportions.
        _ = CompactBodyEditingRig("C0801");
    }
}
