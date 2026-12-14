using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
public static byte[] PatchMidlanderModel(byte[] original)
{throw new InvalidDataException("Unsupported animation.");}internal static DiagnosticPap ValidateMidlanderModelPatch(byte[] original)
    {
        if (original.Length < 26 || !original.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(4)) != 0x20001
            || BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8)) != 1 || original[12] != 0 || original[13] != 0)
            throw new InvalidDataException("This first mapper experiment supports single-animation base-model PAPs only.");
        var diagnostic = PapInspector.InspectDiagnostic(original);
        if (diagnostic.DeclaredModel == "C0101") throw new InvalidDataException("PAP already declares C0101; no identical header retry will be offered.");
        if (!ModScanner.Priority.Contains(diagnostic.DeclaredModel)) throw new InvalidDataException("Source model is excluded from conversion experiments.");
        var motion = diagnostic.Motions.SingleOrDefault();
        if (motion is null || motion.Codec != "hkaInterleavedUncompressedAnimation" || motion.Blend != 0 || motion.MotionHash is null)
            throw new InvalidDataException("This first mapper experiment supports normal uncompressed PAPs only. Compressed/additive files are not patched.");
        if (motion.TrackToBone.Length != motion.Tracks || motion.TrackToBone.Any(b => b < 0 || b > 166)
            || motion.TrackToBone.Distinct().Count() != motion.Tracks)
            throw new InvalidDataException("This isolated test requires intact unique source bindings without YAS/extra tracks (bone indices 0–166).");
        var profile = PapInspector.Inspect(original);
        if (!profile.ProfileReference.Contains("c0101", StringComparison.OrdinalIgnoreCase)
            || profile.ComparedTracks < 30 || profile.MatchedTracks < profile.ComparedTracks * .9)
            throw new InvalidDataException("No strong measured C0101 body-profile match. This experiment will not force C0101 onto another source rig.");
        return diagnostic;
    }

    // Exact retained motion floats, not just a filename/header match. Compressed codecs remain unverified.
    public static DiagnosticPap InspectDiagnostic(byte[] bytes, int valueLimit = 4_000_000, bool allowPredictivePadding = false)
        => InspectDiagnosticCore(bytes, valueLimit, allowPredictivePadding);

    private static DiagnosticPap InspectDiagnosticCore(byte[] bytes, int valueLimit, bool allowPredictivePadding,
        TagReader? parsedReader = null, List<Dictionary<string, object?>>? parsedObjects = null, string? contentHash = null)
    {
        var result = new DiagnosticPap { FileHash = contentHash ?? ModScanner.Hash(bytes) };
        TagReader? reader = null;
        try
        {
            if (bytes.Length < 26 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)) throw new InvalidDataException("Not a PAP.");
            result.DeclaredModel = $"C{BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)):D4}";
            result.ModelType = bytes[12]; result.Variant = bytes[13];
            result.PapAnimationCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
            result.InfoOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
            var begin = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
            var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
            result.HavokOffset = begin; result.TimelineOffset = end;
            if (begin < 26 || end < begin || end > bytes.Length) throw new InvalidDataException("Invalid PAP offsets.");
            reader = parsedReader ?? new TagReader(bytes.AsSpan(begin, end - begin).ToArray(), skipByteArrays: true, valueLimit: valueLimit,
                allowPredictivePadding: allowPredictivePadding);
            var objects = parsedObjects ?? reader.Read();
            var bindings = objects.Where(o => o.GetValueOrDefault("$class") as string == "hkaAnimationBinding").ToArray();
            var container = objects.SingleOrDefault(o => o.GetValueOrDefault("$class") as string == "hkaAnimationContainer");
            if (container?.GetValueOrDefault("bindings") is object?[] references)
            {
                if (references.Length > 2048 || references.Distinct().Count() != references.Length)
                    throw new InvalidDataException("The PAP contains too many or repeated motion bindings.");
                bindings = references.Select(value =>
                {
                    var index = Convert.ToInt32(value);
                    if (index < 1 || index > objects.Count || objects[index - 1].GetValueOrDefault("$class") as string != "hkaAnimationBinding")
                        throw new InvalidDataException("Invalid container binding reference.");
                    return objects[index - 1];
                }).ToArray();
            }
            foreach (var binding in bindings)
            {
                var id = Convert.ToInt32(binding["animation"]);
                if (id < 1 || id > objects.Count) throw new InvalidDataException("Invalid motion reference.");
                var motion = objects[id - 1];
                var tracks = Convert.ToInt32(motion["numberOfTransformTracks"]);
                var indices = ((object?[])binding["transformTrackToBoneIndices"]!).Select(v => checked((short)Convert.ToInt32(v))).ToArray();
                var d = new DiagnosticMotion { Index = result.Motions.Count,
                    Codec = motion["$class"] as string ?? "",
                    Binding = binding.GetValueOrDefault("originalSkeletonName") as string ?? "", Tracks = tracks,
                    Duration = Convert.ToSingle(motion["duration"]), Blend = Convert.ToInt32(binding.GetValueOrDefault("blendHint") ?? 0), TrackToBone = indices };
                if (motion["$class"] as string == "hkaInterleavedUncompressedAnimation")
                {
                    var values = (object?[])motion["transforms"]!;
                    var floats = motion.GetValueOrDefault("floats") is object?[] f ? f.Select(Convert.ToSingle).ToArray() : [];
                    d.MotionHash = DiagnosticMotionHash(tracks, d.Duration, values, floats);
                }
                result.Motions.Add(d);
            }
            result.Status = "Read current disk PAP; loaded-motion verification requires runtime comparison.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result.ValueBudgetExhausted = reader?.ValueBudgetExhausted == true;
            result.Status = "Disk motion inspection unavailable: " + ex.Message;
        }
        return result;
    }

    public static string DiagnosticMotionHash(int tracks, float duration, float[] transforms, float[] floats)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendMotionHeader(hash, tracks, duration, transforms.Length);
        AppendMotionFloats(hash, transforms);
        AppendMotionFloatChannels(hash, floats);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string DiagnosticMotionHash(int tracks, float duration, object?[] transforms, float[] floats)
    {
        var count = 0;
        foreach (var pose in transforms) count = checked(count + ((float[])pose!).Length);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendMotionHeader(hash, tracks, duration, count);
        AppendMotionPoses(hash, transforms);
        AppendMotionFloatChannels(hash, floats);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendMotionHeader(IncrementalHash hash, int tracks, float duration, int values)
    {
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(header, tracks);
        BinaryPrimitives.WriteSingleLittleEndian(header[4..], duration);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], values);
        hash.AppendData(header);
    }

    private static void AppendMotionFloatChannels(IncrementalHash hash, float[] floats)
    {
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, floats.Length);
        hash.AppendData(count);
        AppendMotionFloats(hash, floats);
    }

    private static void AppendMotionFloats(IncrementalHash hash, ReadOnlySpan<float> values)
    {
        if (BitConverter.IsLittleEndian) { hash.AppendData(MemoryMarshal.AsBytes(values)); return; }
        Span<byte> buffer = stackalloc byte[1024];
        while (!values.IsEmpty)
        {
            var count = Math.Min(values.Length, buffer.Length / 4);
            for (var index = 0; index < count; index++) BinaryPrimitives.WriteSingleLittleEndian(buffer[(index * 4)..], values[index]);
            hash.AppendData(buffer[..(count * 4)]);
            values = values[count..];
        }
    }

    private static void AppendMotionPoses(IncrementalHash hash, object?[] poses)
    {
        if (!BitConverter.IsLittleEndian)
        {
            foreach (var pose in poses) AppendMotionFloats(hash, (float[])pose!);
            return;
        }
        // Batch small pose arrays without constructing a song-sized flattened
        // array or making a separate hashing call for every bone transform.
        Span<byte> buffer = stackalloc byte[4096];
        var used = 0;
        foreach (var pose in poses)
        {
            var values = MemoryMarshal.AsBytes(((float[])pose!).AsSpan());
            while (!values.IsEmpty)
            {
                var count = Math.Min(values.Length, buffer.Length - used);
                values[..count].CopyTo(buffer[used..]);
                used += count; values = values[count..];
                if (used == buffer.Length) { hash.AppendData(buffer); used = 0; }
            }
        }
        if (used > 0) hash.AppendData(buffer[..used]);
    }
}

public sealed class DiagnosticPap
{
    // Ephemeral writer approval; never inferred from a model code or persisted
    // in diagnostics. Set only after comparing the motion to the native file.
    internal bool NativeBodyRetargetApproved {get;set;}
    public string FileHash { get; set; } = "";
    public string DeclaredModel { get; set; } = "";
    public byte ModelType { get; set; }
    public byte Variant { get; set; }
    public int PapAnimationCount { get; set; }
    public int InfoOffset { get; set; }
    public int HavokOffset { get; set; }
    public int TimelineOffset { get; set; }
    public string Status { get; set; } = "";
    public bool ValueBudgetExhausted { get; set; }
    public List<DiagnosticMotion> Motions { get; set; } = [];
}

public sealed class DiagnosticMotion
{
    public int Index { get; set; }
    public string Codec { get; set; } = "";
    public string Binding { get; set; } = "";
    public int Tracks { get; set; }
    public int Blend { get; set; }
    public float Duration { get; set; }
    public short[] TrackToBone { get; set; } = [];
    public string? MotionHash { get; set; }
}
