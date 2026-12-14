using System.Numerics;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal const float NaturalMouthDefaultFollow = .3f;
    internal static byte[] NaturalMouth(byte[] bytes, YasMotionTransfer.FaceRig rig, float opening, float follow,
        CancellationToken token = default)
    {
        if (!float.IsFinite(opening) || opening is < 0 or > 1.2f || !float.IsFinite(follow) || follow is < 0 or > 1)
            throw new InvalidDataException("Invalid natural mouth strength.");
        var pap = ReadYasPap(bytes, LipSyncValueLimit);
        if (pap.Blend != 0 || pap.Animation.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
            || pap.Animation.GetValueOrDefault("transforms") is not object?[] poses || pap.Indices.Length == 0
            || poses.Length == 0 || poses.Length % pap.Indices.Length != 0 || pap.Indices.Distinct().Count() != pap.Indices.Length
            || pap.Indices.Any(b => b < 0 || b >= rig.Names.Length))
            throw new InvalidDataException("Natural mouth requires a prepared ordinary facial animation.");
        var frames = poses.Length / pap.Indices.Length;
        if (frames > LipSyncFrameLimit || poses.Length > LipSyncTransformLimit)
            throw new InvalidDataException("Natural mouth exceeds the animation size limit.");
        var motion = YasMotionTransfer.NaturalMouth(rig, poses, pap.Indices, frames, opening, follow, token);
        return WriteSampledPap(bytes, InspectDiagnostic(bytes, LipSyncValueLimit), motion.Keys.Order().ToArray(), motion,
            frames, LalafellFaceModel(pap.BindingName), pap.BindingName, verificationValueLimit: LipSyncValueLimit);
    }
}

public static partial class YasMotionTransfer
{
    private sealed record NaturalBone(string Name, float[] ParentRotation, float[] Closed, float[] Open);
    private sealed record NaturalReference(int Version, float ReferenceWidth, NaturalBone[] Bones);
    private static readonly Lazy<NaturalReference> NaturalMouthReference = new(() =>
    {
        using var stream = typeof(YasMotionTransfer).Assembly.GetManifestResourceStream("LalaLabs.NaturalMouthReference.json")
            ?? throw new InvalidDataException("The natural mouth reference is unavailable.");
        var reference = JsonSerializer.Deserialize<NaturalReference>(stream)
            ?? throw new InvalidDataException("The natural mouth reference is invalid.");
        if (reference.Version != 1 || !float.IsFinite(reference.ReferenceWidth) || reference.ReferenceWidth <= 0
            || reference.Bones.Length is < 8 or > 32 || reference.Bones.Select(b => b.Name).Distinct().Count() != reference.Bones.Length
            || reference.Bones.Any(b => b.ParentRotation.Length != 4 || b.Closed.Length != 7 || b.Open.Length != 7
                || b.ParentRotation.Concat(b.Closed).Concat(b.Open).Any(v => !float.IsFinite(v))))
            throw new InvalidDataException("The natural mouth reference failed validation.");
        return reference;
    });

    // A compact two-pose mouth reference supplies shape, never the reference
    // song's frame sequence. Only the input clip supplies timing and intensity.
    internal static Dictionary<int, float[][]> NaturalMouth(FaceRig rig, object?[] poses, int[] indices, int frames,
        float opening, float follow, CancellationToken token)
    {
        var reference = NaturalMouthReference.Value;
        var localRest = rig.Rest.Select(Read).ToArray();
        var rest = World(localRest, rig.Parents);
        int Bone(string name) => Array.IndexOf(rig.Names, name) is var i && i >= 0 ? i
            : throw new InvalidDataException("Natural mouth is missing a required facial bone: " + name);
        var face = Bone("j_f_face");
        var upperL = Bone("j_f_ulip_01_l"); var upperR = Bone("j_f_ulip_01_r");
        var lowerL = Bone("j_f_dlip_01_l"); var lowerR = Bone("j_f_dlip_01_r"); var jaw = Bone("j_f_ago");
        var cornerL = Bone("j_f_uslip_l"); var cornerR = Bone("j_f_uslip_r");
        var width = Vector3.Distance(rest[cornerL].T, rest[cornerR].T);
        if (!float.IsFinite(width) || width < .00001f) throw new InvalidDataException("Natural mouth has no usable width reference.");
        var separations = new float[frames]; var jawAngles = new float[frames];
        float Separation(Qs[] world)
        {
            // Measure in a stable face frame; head/eye motion is not a syllable.
            var upper = (Relative(world[face], world[upperL]).T + Relative(world[face], world[upperR]).T) / 2;
            var lower = (Relative(world[face], world[lowerL]).T + Relative(world[face], world[lowerR]).T) / 2;
            return Vector3.Distance(upper, lower);
        }
        var local = (Qs[])localRest.Clone();
        for (var f = 0; f < frames; f++)
        {
            if ((f & 63) == 0) token.ThrowIfCancellationRequested();
            for (var t = 0; t < indices.Length; t++) local[indices[t]] = Read((float[])poses[f * indices.Length + t]!);
            separations[f] = Separation(World(local, rig.Parents));
            jawAngles[f] = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(local[jaw].R, localRest[jaw].R)), 0, 1));
        }
        static (float Low, float High) Range(float[] values)
        {
            var sorted = values.Order().ToArray();
            return (sorted[(sorted.Length - 1) / 20], sorted[(int)((sorted.Length - 1) * .95f)]);
        }
        var lips = Range(separations); var jaws = Range(jawAngles);
        var lipActive = lips.High - lips.Low > width * .005f;
        var jawActive = jaws.High - jaws.Low > .002f;
        var envelope = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            var lip = lipActive ? Math.Clamp((separations[f] - lips.Low) / (lips.High - lips.Low), 0, 1) : 0;
            var j = jawActive ? Math.Clamp((jawAngles[f] - jaws.Low) / (jaws.High - jaws.Low), 0, 1) : 0;
            envelope[f] = lipActive && jawActive ? .75f * lip + .25f * j : lipActive ? lip : j;
        }
        var motion = new Dictionary<int, float[][]>();
        // Keep full-face non-mouth motion exactly as prepared. Secondary mouth
        // tracks are deliberately not copied: the coordinated profile owns lips.
        foreach (var item in indices.Select((bone, track) => (bone, track)).Where(x => !PapInspector.IsMouthBone(rig.Names[x.bone])))
            motion[item.bone] = Enumerable.Range(0, frames).Select(f => ((float[])poses[f * indices.Length + item.track]!).ToArray()).ToArray();
        foreach (var pair in NaturalMouthFromEnvelope(rig, envelope, opening, follow, token)) motion[pair.Key] = pair.Value;
        return motion;
    }

    // Authoring supplies timing directly; it must not pass through source-mouth detection.
    internal static Dictionary<int, float[][]> NaturalMouthFromEnvelope(FaceRig rig, float[] envelope,
        float opening, float follow = .3f, CancellationToken token = default)
    {
        if (envelope.Length is < 1 or > PapInspector.LipSyncFrameLimit || envelope.Any(v => !float.IsFinite(v) || v < 0 || v > 1)
            || !float.IsFinite(opening) || opening is < 0 or > 1.2f || !float.IsFinite(follow) || follow is < 0 or > 1)
            throw new InvalidDataException("Invalid mouth timing or strength.");
        var reference = NaturalMouthReference.Value;
        var localRest = rig.Rest.Select(Read).ToArray();
        var rest = World(localRest, rig.Parents);
        int Bone(string name) => Array.IndexOf(rig.Names, name) is var i && i >= 0 ? i
            : throw new InvalidDataException("Natural mouth is missing a required facial bone: " + name);
        var width = Vector3.Distance(rest[Bone("j_f_uslip_l")].T, rest[Bone("j_f_uslip_r")].T);
        if (!float.IsFinite(width) || width < .00001f) throw new InvalidDataException("Natural mouth has no usable width reference.");
        var frames = envelope.Length;
        var motion = new Dictionary<int, float[][]>();
        foreach (var (profile, bone) in reference.Bones.Select(b => (b, Bone(b.Name))))
        {
            var parent = rig.Parents[bone];
            var sourceParent = new Quaternion(profile.ParentRotation[0], profile.ParentRotation[1], profile.ParentRotation[2], profile.ParentRotation[3]);
            var axes = Quaternion.Normalize(Quaternion.Conjugate(rest[parent].R) * sourceParent);
            var output = new float[frames][];
            var scale = width / reference.ReferenceWidth * (opening / .7f);
            var closedQ = new Quaternion(profile.Closed[3], profile.Closed[4], profile.Closed[5], profile.Closed[6]);
            var openQ = new Quaternion(profile.Open[3], profile.Open[4], profile.Open[5], profile.Open[6]);
            for (var f = 0; f < frames; f++)
            {
                if ((f & 63) == 0) token.ThrowIfCancellationRequested();
                var amount = (.25f * envelope[Math.Max(0, f - 1)] + .5f * envelope[f] + .25f * envelope[Math.Min(frames - 1, f + 1)]);
                // Follow controls how fully the outer/mid lips share the opening;
                // retain a coordinated minimum even at the lowest follow setting.
                if (profile.Name.Contains("slip", StringComparison.Ordinal) || profile.Name.Contains("mlip", StringComparison.Ordinal))
                    amount *= .8f + .2f * follow;
                var delta = Vector3.Lerp(new(profile.Closed[0], profile.Closed[1], profile.Closed[2]), new(profile.Open[0], profile.Open[1], profile.Open[2]), amount);
                var moved = localRest[bone].T + Vector3.Transform(delta * scale, axes);
                var q = Quaternion.Slerp(Quaternion.Identity, Quaternion.Slerp(closedQ, openQ, amount), opening / .7f);
                var rotated = Quaternion.Normalize(axes * q * Quaternion.Conjugate(axes) * localRest[bone].R);
                output[f] = [moved.X, moved.Y, moved.Z, 0, rotated.X, rotated.Y, rotated.Z, rotated.W,
                    localRest[bone].S.X, localRest[bone].S.Y, localRest[bone].S.Z, 0];
                if (output[f].Any(v => !float.IsFinite(v))) throw new InvalidDataException("Natural mouth produced an invalid transform.");
            }
            motion[bone] = output;
        }
        return motion;
    }
}
