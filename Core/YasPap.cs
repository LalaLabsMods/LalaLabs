using System.Buffers.Binary;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    public sealed class YasProfile
    {
        public string Race { get; set; } = "";
        public float[][] Translations { get; set; } = [];
    }
    private static readonly Lazy<YasProfile[]> YasProfiles = new(() =>
    {
        using var stream = typeof(PapInspector).Assembly.GetManifestResourceStream("LalaTrainer.YasProfiles.json")!;
        return JsonSerializer.Deserialize<YasProfile[]>(stream)!;
    });
    private sealed record YasPap(int Havok, int Timeline, TagReader Reader, Dictionary<string, object?> Animation, int[] Indices,
        int Blend, string BindingName);
    private static YasPap ReadYasPap(byte[] bytes, int valueLimit = 4_000_000, bool allowPredictivePadding = false)
    {
        if (bytes.Length < 66 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001
            || BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8)) != 1 || bytes[12] != 0 || bytes[13] != 0)
            throw new InvalidDataException("Requires a supported single-animation human base PAP.");
        var info = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
        var hk = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
        var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
        if (info < 26 || (long)info + 40 > hk || hk > end || end > bytes.Length - 12
            || !bytes.AsSpan(end, 4).SequenceEqual("TMLB"u8)) throw new InvalidDataException("Invalid PAP layout.");
        var reader = new TagReader(bytes.AsSpan(hk, end - hk).ToArray(), valueLimit: valueLimit, allowPredictivePadding: allowPredictivePadding);
        var objects = reader.Read();
        var binding = objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaAnimationBinding");
        var anim = objects.Single(o => o.ContainsKey("duration"));
        var indices = ((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
        if (reader.BindingIndices.Count != indices.Length) throw new InvalidDataException("Ambiguous binding array.");
        return new(hk, end, reader, anim, indices, Convert.ToInt32(binding.GetValueOrDefault("blendHint") ?? 0),
            binding.GetValueOrDefault("originalSkeletonName") as string ?? "");
    }
    public static PapFinding InspectYas(byte[] bytes)
    {
        var finding = new PapFinding { OriginalHash = ModScanner.Hash(bytes) };
        try
        {
            var pap = ReadYasPap(bytes);
            finding.DeclaredModel = Code(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)));
            if (finding.DeclaredModel is "C0901" or "C1001" or "C1501" or "C1601")
                throw new InvalidDataException("This source model is excluded by the agreed incompatible-race rules.");
            finding.Codec = (string)pap.Animation["$class"]!;
            var tracks = Convert.ToInt32(pap.Animation["numberOfTransformTracks"]);
            if (pap.Blend != 0 || tracks is not (171 or 172) || pap.Indices.Length != tracks
                || pap.Indices.Distinct().Count() != tracks || pap.Indices.Max() != 171
                || pap.Indices.Min() != (tracks == 171 ? 1 : 0))
                throw new InvalidDataException("No intact 171/172-track YAS extension layout found (it may already be unbound).");
            var translations = new float[5][];
            if (finding.Codec == "hkaInterleavedUncompressedAnimation")
            {
                var transforms = (object?[])pap.Animation["transforms"]!;
                if (transforms.Length < tracks || transforms.Length % tracks != 0) throw new InvalidDataException("Invalid frame dimensions.");
                for (var bone = 167; bone <= 171; bone++) translations[bone - 167] = ((float[])transforms[Array.IndexOf(pap.Indices, bone)]!)[..3];
            }
            else if (finding.Codec == "hkaQuantizedAnimation")
                translations = QuantizedYasSignature((byte[])pap.Animation["data"]!);
            else throw new InvalidDataException("YAS detection currently supports interleaved and quantized PAPs only.");
            var best = YasProfiles.Value.Select(p => new
            {
                p.Race, Hits = translations.Where((t, i) => Distance(t, p.Translations[i]) < .001).Count(),
                Mean = translations.Select((t, i) => Distance(t, p.Translations[i])).Average(),
            }).OrderByDescending(p => p.Hits).ThenBy(p => p.Mean).First();
            finding.YasMatchedTranslations = best.Hits;
            if (best.Hits != 5) throw new InvalidDataException("Extra-track translations do not match the measured YAS signatures.");
            finding.YasCandidate = true; finding.YasSourceProfile = best.Race; finding.UnboundBones = [167, 168, 169, 170, 171];
            finding.Diagnostic = "YAS-style extension detected: five matching extra tracks. Test unbinding references to bones 167–171; the PAP header stays unchanged.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { finding.YasCandidate = false; finding.Diagnostic = "No supported YAS test: " + ex.Message; }
        return finding;
    }
    private static float[][] QuantizedYasSignature(byte[] data)
    {
        int U(int at) { if (at < 0 || at > data.Length - 2) throw new InvalidDataException("Truncated quantized stream."); return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)); }
        float F(int at) { if (at < 0 || at > data.Length - 4) throw new InvalidDataException("Truncated scalar stream."); var v = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at)); if (!float.IsFinite(v)) throw new InvalidDataException("Invalid scalar."); return v; }
        if (data.Length < 40 || U(2) != 172 || U(6) < 1 || U(0) < 40 || (long)U(0) + (long)U(6) * U(28) > data.Length
            || U(16) != 0 || U(18) != 0 || U(24) != 0 || U(26) != 0 || U(20) * 2 > U(28))
            throw new InvalidDataException("Unsupported quantized layout.");
        var values = new Dictionary<int, float>();
        void Add(int element, float value)
        {
            if (element / 12 >= 172 || !float.IsFinite(value) || !values.TryAdd(element, value)) throw new InvalidDataException("Invalid/duplicate scalar element.");
        }
        for (var i = 0; i < U(12); i++) Add(U(U(30) + i * 2), F(U(34) + i * 4));
        for (var i = 0; i < U(20); i++) Add(U(U(32) + i * 2), F(U(36) + i * 4) + F(U(38) + i * 4) * U(U(0) + i * 2));
        // The exporter fingerprint uses stored scalar addresses, not an assumed general-purpose
        // compressed track-to-bone mapping. No compressed motion or frame values are rewritten.
        return Enumerable.Range(167, 5).Select(b => Enumerable.Range(0, 3).Select(c => values.TryGetValue(b * 12 + c, out var v)
            ? v : throw new InvalidDataException("Incomplete YAS translation signature.")).ToArray()).ToArray();
    }
public static byte[] UnbindYas(byte[] original)
{throw new InvalidDataException("Unsupported animation.");}}
