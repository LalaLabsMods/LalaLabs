using System.Numerics;
using System.Text.Json;

namespace LalaTrainer.Core;

internal enum FaceRetargetVariant { Baseline, JawAndLip, MouthWidth }

public static partial class PapInspector
{
    internal const string ReviewedWorryHash = "188242CB11F02860124D798DF00C908EFE9374459EF692727013992E070C2392";
    private const int FaceFrames = 2;
    private const int SourceFaceBones = 80;
internal static byte[] RetargetFaceWorry(byte[] bytes, FaceRetargetVariant variant)
{throw new InvalidDataException("Unsupported animation.");}}

public static partial class YasMotionTransfer
{
    internal sealed record FaceRig(string Hash, string[] Names, int[] Parents, float[][] Rest);
    private sealed record FaceReferences(FaceRig Source, FaceRig Target, string CustomFaceHash);
    private static readonly Lazy<FaceReferences> ReviewedFaceRigs = new(() =>
    {
        using var stream = typeof(YasMotionTransfer).Assembly.GetManifestResourceStream("LalaTrainer.FaceRetargetReference.json")
            ?? throw new InvalidDataException("The test face references are missing.");
        return JsonSerializer.Deserialize<FaceReferences>(stream)
            ?? throw new InvalidDataException("The test face references could not be read.");
    });
    internal static string ReviewedFaceSkeletonHash => ReviewedFaceRigs.Value.CustomFaceHash;
internal static Dictionary<int, float[][]> TransferVanillaFace(object?[] frames, int[] tracks, int frameCount, FaceRetargetVariant variant)
{throw new InvalidDataException("Unsupported animation.");}internal static Dictionary<int, float[][]> TransferVanillaFace(FaceRig source, FaceRig target,
        object?[] frames, int[] tracks, int frameCount, FaceRetargetVariant variant, bool mouthProportions = false,
        float mouthOpening = 1f, float outerLipFollow = 0f)
{throw new InvalidDataException("Unsupported animation.");}private static float MouthCornerWidth(Qs[] pose, int[] corners, Vector3 side) =>
        (MathF.Abs(Vector3.Dot(pose[corners[0]].T - pose[corners[1]].T, side))
        + MathF.Abs(Vector3.Dot(pose[corners[2]].T - pose[corners[3]].T, side))) / 2;

    private static void FollowLowerLips(FaceRig rig, Qs[] localRest, Qs[] rest,
        Dictionary<int, float[][]> motion, int frameCount, float follow)
    {
        int Bone(string name) => Array.IndexOf(rig.Names, name) is var index && index >= 0 ? index
            : throw new InvalidDataException("The face skeleton is missing a lower-lip reference.");
        var face = Bone("j_f_face");
        var left = Bone("j_f_dlip_01_l");
        var right = Bone("j_f_dlip_01_r");
        var eyeMid = (rest[Bone("j_f_eye_l")].T + rest[Bone("j_f_eye_r")].T) / 2;
        var lipMid = (rest[left].T + rest[right].T) / 2;
        var side = rest[Bone("j_f_eye_l")].T - rest[Bone("j_f_eye_r")].T;
        side = Vector3.Normalize(side);
        var up = eyeMid - lipMid;
        up -= side * Vector3.Dot(up, side);
        if (!float.IsFinite(up.LengthSquared()) || up.LengthSquared() < .00000001f)
            throw new InvalidDataException("The face skeleton has no usable lip-opening axis.");
        var localUp = Vector3.Transform(Vector3.Normalize(up), Quaternion.Conjugate(rest[face].R));
        var pairs = new[] { (Bone("j_f_dslip_l"), left), (Bone("j_f_dslip_r"), right),
            (Bone("j_f_dmlip_01_l"), left), (Bone("j_f_dmlip_01_r"), right) };
        var anchors = pairs.SelectMany(pair => new[] { pair.Item1, pair.Item2 }).Distinct()
            .ToDictionary(bone => bone, bone => Relative(rest[face], rest[bone]));
        for (var frame = 0; frame < frameCount; frame++)
        {
            var local = (Qs[])localRest.Clone();
            foreach (var (bone, poses) in motion) local[bone] = Read(poses[frame]);
            var world = World(local, rig.Parents);
            var axis = Vector3.Transform(localUp, world[face].R);
            foreach (var (outer, center) in pairs)
            {
                if (!motion.TryGetValue(outer, out var poses)) continue;
                // Compare total travel in a shared face frame: the centre inherits the jaw,
                // whereas the outer corner does not. Only close an existing downward gap.
                var centerTravel = Vector3.Dot(world[center].T - Compose(world[face], anchors[center]).T, axis);
                var outerTravel = Vector3.Dot(world[outer].T - Compose(world[face], anchors[outer]).T, axis);
                var extra = centerTravel < 0 ? Math.Min(0, centerTravel - outerTravel) * follow : 0;
                if (extra >= -.0000001f) continue;
                var corrected = Relative(world[rig.Parents[outer]], world[outer] with { T = world[outer].T + axis * extra }).T;
                if (!float.IsFinite(corrected.X) || !float.IsFinite(corrected.Y) || !float.IsFinite(corrected.Z))
                    throw new InvalidDataException("Lower-lip follow produced a non-finite position.");
                poses[frame][0] = corrected.X; poses[frame][1] = corrected.Y; poses[frame][2] = corrected.Z;
            }
        }
    }
}
