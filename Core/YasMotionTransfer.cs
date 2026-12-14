using System.Numerics;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class YasMotionTransfer
{
    public sealed class Profile
    {
        public string Race { get; set; } = "";
        public string SourceFileHash { get; set; } = "";
        public string TargetReferenceHash { get; set; } = "";
        public string[] SourceNames { get; set; } = [];
        public int[] SourceParents { get; set; } = [];
        public float[][] SourceRest { get; set; } = [];
        public string[] TargetNames { get; set; } = [];
        public int[] TargetParents { get; set; } = [];
        public float[][] TargetRest { get; set; } = [];
        public int[][] Pairs { get; set; } = [];
    }
    internal sealed record BodyReference(string Race, string[] Names, int[] Parents, float[][] Rest);

    private static readonly Lazy<BodyReference[]> BodyReferences = new(() =>
    {
        using var stream = typeof(YasMotionTransfer).Assembly.GetManifestResourceStream("LalaTrainer.BodyRetargetReference.json")
            ?? throw new InvalidDataException("The body retarget references are unavailable.");
        return JsonSerializer.Deserialize<BodyReference[]>(stream)
            ?? throw new InvalidDataException("The body retarget references could not be read.");
    });
    internal static FaceRig ConvertedBodyRig()
    {
        var reference = BodyReferences.Value.Single(reference => reference.Race == "C0101");
        return new("verified-body-retarget", (string[])reference.Names.Clone(), (int[])reference.Parents.Clone(),
            reference.Rest.Select(pose => (float[])pose.Clone()).ToArray());
    }
internal static BodyReference SourceBodyReference(string model)
{throw new InvalidDataException("Unsupported animation.");}public static Profile Reference(string race) {throw new InvalidDataException("Unsupported animation.");}
    private readonly record struct Qs(Vector3 T, Quaternion R, Vector3 S);
    private static Qs Read(float[] a)
    {
        if (a.Length != 12 || a.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Non-finite or invalid retarget transform.");
        var q = new Quaternion(a[4], a[5], a[6], a[7]);
        if (q.LengthSquared() < .000001f) throw new InvalidDataException("Invalid retarget rotation.");
        return new(new(a[0], a[1], a[2]), Quaternion.Normalize(q), new(a[8], a[9], a[10]));
    }
    // Havok-style no-shear QS composition. Local is transformed by parent; no native methods are called.
    private static Qs Compose(Qs parent, Qs local) => new(parent.T + Vector3.Transform(local.T * parent.S, parent.R),
        Quaternion.Normalize(parent.R * local.R), parent.S * local.S);
    private static Qs Relative(Qs parent, Qs world)
    {
        if (Math.Min(Math.Abs(parent.S.X), Math.Min(Math.Abs(parent.S.Y), Math.Abs(parent.S.Z))) < .000001f)
            throw new InvalidDataException("Cannot reparent through a zero-scale reference or animated parent.");
        var inverse = Quaternion.Conjugate(parent.R);
        return new(Vector3.Transform(world.T - parent.T, inverse) / parent.S,
            Quaternion.Normalize(inverse * world.R), world.S / parent.S);
    }
    private static Qs[] World(Qs[] local, int[] parents)
    {
        if (local.Length != parents.Length) throw new InvalidDataException("Reference hierarchy dimensions differ.");
        var result = new Qs[local.Length];
        for (var i = 0; i < result.Length; i++)
        {
            if (parents[i] < -1 || parents[i] >= i) throw new InvalidDataException("Reference hierarchy is not parent ordered.");
            result[i] = parents[i] < 0 ? local[i] : Compose(result[parents[i]], local[i]);
        }
        return result;
    }
internal static Dictionary<int, float[][]> TransferBody(string sourceModel, int[] bones, object?[] poses, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static Dictionary<int, float[][]> TransferBody(BodyReference sourceReference, int[] bones, object?[] poses, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}public static Dictionary<int, float[][]> Transfer(Profile profile, int[] boneIndices, float[][] poses)
{throw new InvalidDataException("Unsupported animation.");}}
