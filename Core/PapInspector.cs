using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LalaTrainer.Core;

// Independent reader for the reflected binary-tag format found in the reviewed PAPs.
// Unknown/malformed formats fail closed. This is not a Havok runtime or a retargeter.
public static partial class PapInspector
{
    public sealed class Profile
    {
        public string Race { get; set; } = "";
        public string Reference { get; set; } = "";
        public float[][] Translations { get; set; } = [];
    }
    private static readonly Lazy<Profile[]> Profiles = new(() =>
    {
        using var stream = typeof(PapInspector).Assembly.GetManifestResourceStream("LalaTrainer.PapBodyProfiles.json")!;
        return JsonSerializer.Deserialize<Profile[]>(stream)!;
    });
    public static PapFinding Inspect(byte[] bytes)
        => InspectProfile(bytes, 4_000_000);

    internal static PapFinding InspectPreparationProfile(byte[] bytes)
        => InspectProfile(bytes, AnimationEditValueLimit);

    private static PapFinding InspectProfile(byte[] bytes, int valueLimit)
    {
        var result = new PapFinding { OriginalHash = ModScanner.Hash(bytes) };
        try
        {
            if (bytes.Length < 26 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)) throw new InvalidDataException("Not a PAP file.");
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001) throw new InvalidDataException("Unsupported PAP version.");
            result.DeclaredModel = Code(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
            var info = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
            var hk = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
            var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
            if (info < 26 || count < 1 || (long)info + count * 40 > hk || hk > end || end > bytes.Length)
                throw new InvalidDataException("Invalid PAP offsets.");
            var objects = new TagReader(bytes.AsSpan(hk, end - hk).ToArray(), valueLimit: valueLimit).Read();
            var binding = objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaAnimationBinding");
            var anim = objects.Single(o => o.ContainsKey("duration"));
            result.BindingName = binding.GetValueOrDefault("originalSkeletonName") as string ?? "";
            result.Codec = (string)anim["$class"]!;
            var bindingRace = Regex.Match(result.BindingName, @"(?i)c\d{4}");
            if (bindingRace.Success && bindingRace.Value.ToUpperInvariant() != result.DeclaredModel)
                result.Diagnostic = $"Header {result.DeclaredModel}; binding names {bindingRace.Value.ToUpperInvariant()}.";
            if (count != 1 || bytes[12] != 0 || bytes[13] != 0)
            { result.Diagnostic += " Multiple animations or non-base model: no automatic patch suggestion."; return result; }
            if (result.Codec != "hkaInterleavedUncompressedAnimation" || Convert.ToInt32(binding.GetValueOrDefault("blendHint") ?? 0) != 0)
            { result.Diagnostic += " Body-proportion checking currently supports normal, uncompressed animations only; no patch suggested."; return result; }
            var indices = ((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
            var transforms = (object?[])anim["transforms"]!;
            var tracks = Convert.ToInt32(anim["numberOfTransformTracks"]);
            if (tracks < 1 || indices.Length != tracks || transforms.Length == 0 || transforms.Length % tracks != 0)
                throw new InvalidDataException("Invalid transform/binding dimensions.");
            var stable = new List<(int Bone, float[] First)>();
            for (var t = 0; t < tracks; t++)
            {
                if (indices[t] is < 3 or > 100) continue;
                var first = (float[])transforms[t]!;
                var min = first[..3]; var max = first[..3];
                for (var f = t; f < transforms.Length; f += tracks)
                {
                    var pose = (float[])transforms[f]!;
                    for (var k = 0; k < 3; k++) { min[k] = Math.Min(min[k], pose[k]); max[k] = Math.Max(max[k], pose[k]); }
                }
                if (Distance(min, max) < .001) stable.Add((indices[t], first));
            }
            result.ComparedTracks = stable.Count;
            if (stable.Count < 30) { result.Diagnostic += " Too few stable body tracks to infer a source profile."; return result; }
            var fits = Profiles.Value.Select(p => new
            {
                p.Race, p.Reference,
                Hits = stable.Count(s => Distance(s.First, p.Translations[s.Bone]) < .001),
                Mean = stable.Average(s => Distance(s.First, p.Translations[s.Bone])),
            }).OrderByDescending(f => f.Hits).ThenBy(f => f.Mean).ToList();
            var best = fits[0];
            var declared = fits.FirstOrDefault(f => f.Race == result.DeclaredModel);
            result.MatchedTracks = best.Hits;
            result.ProfileReference = best.Reference;
            // Reported exporters: C0108 with complete 1..104 generic bindings,
            // or C0102 with complete 1..153 c0801 bindings and C0801 offsets.
            // These unknown model headers have no usable mapper to
            // select, so the usual comparison against a declared profile cannot
            // offer a repair. Accept only this measured layout with a strong,
            // unambiguous reference match; never infer a race from its file alias.
            var unknownHeaderLayout = result.DeclaredModel == "C0108" && result.BindingName == "skeleton"
                    && indices.SequenceEqual(Enumerable.Range(1, 104))
                || result.DeclaredModel == "C0102" && result.BindingName == "c0801"
                    && indices.SequenceEqual(Enumerable.Range(1, 153));
            var unknownBodyHeader = unknownHeaderLayout && transforms.Length >= 2 * tracks
                && best.Race == "C0801" && stable.Count >= 60 && best.Hits >= stable.Count * .95
                && !fits.Any(f => f.Race != best.Race && f.Hits >= best.Hits - 5);
            // This C0107 exporter has C0801 anatomy but authored weapon/armour
            // attachment offsets. Those attachments must not decide body identity.
            // Keep the existing thresholds for every other layout.
            var c0107Header = false;
            if (result.DeclaredModel == "C0107" && result.BindingName == "c0801"
                && indices.SequenceEqual(Enumerable.Range(1, 104)) && transforms.Length >= 2 * tracks
                && stable.Count == 98 && best.Race == "C0801" && best.Hits >= 80
                && !fits.Any(f => f.Race != best.Race && f.Hits >= best.Hits - 5))
            {
                int[] attachments = [7, 8, 9, 10, 31, 32, 42, 43, 49, 50, 66, 67, 72, 73];
                var anatomy = stable.Where(s => !attachments.Contains(s.Bone)).ToArray();
                var reference = Profiles.Value.Single(p => p.Reference == best.Reference);
                c0107Header = anatomy.Length >= 80
                    && anatomy.Count(s => Distance(s.First, reference.Translations[s.Bone]) < .001) >= anatomy.Length * .95;
            }
            // Reported C1801 exporter carries a complete 104-track Midlander body,
            // but its generic binding supplies no race name to correct that header.
            var midlanderHeader = result.DeclaredModel == "C1801" && result.BindingName == "skeleton"
                && indices.SequenceEqual(Enumerable.Range(1, 104)) && transforms.Length >= 2 * tracks
                && best.Race == "C0101" && stable.Count == 98 && best.Hits == 98
                && !fits.Any(f => f.Race != best.Race && f.Hits == stable.Count);
            // Require a represented declared profile, a very strong alternative, and a clear margin.
            // No unsupported/banned race or Lalafell source can be a patch recommendation.
            if (midlanderHeader)
            {
                result.SuggestedModel = "C0101";
                result.Diagnostic = $"Header C1801; {best.Hits}/{stable.Count} stable body tracks match C0101 in the verified 104-track generic layout. Experimental header-only repair available.";
            }
            else if (unknownBodyHeader || c0107Header)
            {
                result.SuggestedModel = best.Race;
                result.Diagnostic = $"Unrecognised {result.DeclaredModel} header; {best.Hits}/{stable.Count} stable body tracks match C0801 in the verified {tracks}-track layout. Experimental header-only repair available.";
            }
            else if (declared is not null && best.Race != result.DeclaredModel && ModScanner.Priority.Contains(best.Race)
                && best.Hits >= stable.Count * .9 && declared.Hits <= stable.Count * .5
                && declared.Mean > best.Mean * 10 && declared.Hits + 20 <= best.Hits
                && !fits.Any(f => f.Race != best.Race && f.Hits >= best.Hits - 5))
            {
                result.SuggestedModel = best.Race;
                result.Diagnostic = $"Header {result.DeclaredModel}, but {best.Hits}/{stable.Count} stable body tracks match {best.Race}. Experimental header-only test available.";
            }
            else result.Diagnostic += " No clear source-proportion mismatch supported by the available reference profiles.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { result.SuggestedModel = null; result.Diagnostic = "Not inspected: " + ex.Message; }
        return result;
    }
    private static string Code(int id) => $"C{id:D4}";
    private static double Distance(float[] a, float[] b)
    {
        // This runs for every stable bone against every reference profile. Avoid allocating
        // an iterator and captured delegate for each three-component comparison.
        var x = (double)(a[0] - b[0]);
        var y = (double)(a[1] - b[1]);
        var z = (double)(a[2] - b[2]);
        return Math.Sqrt(x * x + y * y + z * z);
    }

    private sealed record Field(string Name, int Type, int Tuple, string Class);
    private sealed record IndexSpan(int Offset, int Length, int Value);
    private sealed record ByteSpan(int Offset, int Length);
    private sealed record StringToken(ByteSpan Span, string Value);
    private sealed record Klass(string Name, int Parent, List<Field> Fields, int Version = 0);
    private sealed record MotionArrayCount(int Count);
    private sealed class TagReader(byte[] bytes, bool skipByteArrays = false, int valueLimit = 4_000_000,
        bool allowPredictivePadding = false, bool metadataOnly = false, bool diagnosticNonFiniteTransforms = false)
    {
        private int pos;
        private int budget = valueLimit;
        private readonly int inspectionValueLimit = valueLimit;
        private string inspectionStage = "ContainerHeader";
        private int inspectionObject = -1, inspectionClass = -1, inspectionField = -1, inspectionFieldType = -1;
        private int inspectionArrayCount = -1, inspectionArrayWidth = -1, inspectionVersion = -1;
        private string inspectionRole = "Other";
        private int inspectionStringStart = -1, inspectionStringLength;
        internal bool InvalidBindingNameObserved { get; private set; }
        internal bool DiagnosticInvalidBindingName { get; init; }
        public bool ValueBudgetExhausted => budget < 0;
        public List<IndexSpan> BindingIndices { get; } = [];
        public Dictionary<string, ByteSpan> ObjectFields { get; } = [];
        public List<Dictionary<string, ByteSpan>> PerObjectFields { get; } = [];
        public ByteSpan? BindingNameToken { get; private set; }
        public List<StringToken> StringTokens { get; } = [];
        public int BindingArrayWidth { get; private set; }
        public int TagEnd { get; private set; }
        public int ObjectStart { get; private set; }
        private readonly List<string> strings = ["", ""];
        private readonly List<Klass?> classes = [null];
        public IReadOnlyList<Klass?> Schemas => classes;
        private void Need(int n) { if (n < 0 || pos > bytes.Length - n) throw new InvalidDataException("Truncated tagfile."); }
        private byte Byte() { Need(1); return bytes[pos++]; }
        private int N()
        {
            ulong raw = 0;
            for (var i = 0; i < 5; i++)
            {
                var c = Byte(); raw |= (ulong)(c & 127) << (i * 7);
                if ((c & 128) != 0) continue;
                var value = raw >> 1;
                if (value > int.MaxValue) throw new InvalidDataException("Tag integer overflow.");
                return (raw & 1) != 0 ? -(int)value : (int)value;
            }
            throw new InvalidDataException("Tag integer too large.");
        }
        private int Count(int limit = 1_000_000) { var n = N(); if (n < 0 || n > limit) throw new InvalidDataException("Tag count out of range."); return n; }
        private string Str(bool tolerateInvalidBindingName = false)
        {
            var start = pos; var n = N();
            inspectionStringStart = start; inspectionStringLength = n;
            string s;
            if (n <= 0)
            {
                if (n == int.MinValue || -n >= strings.Count) throw new InvalidDataException("Unknown string.");
                s = strings[-n];
            }
            else
            {
                Need(n);
                try { s = new UTF8Encoding(false, true).GetString(bytes, pos, n); }
                catch (DecoderFallbackException) when (tolerateInvalidBindingName)
                {
                    // Report-only placeholder. Byte boundaries remain unchanged;
                    // no class/schema strings or normal conversion accept this.
                    s = "[InvalidBindingName]"; InvalidBindingNameObserved = true;
                }
                pos += n; strings.Add(s);
            }
            StringTokens.Add(new(new(start, pos - start), s)); return s;
        }
        private List<Field> Fields(int id, int depth = 0)
        {
            if (depth > 32 || id < 1 || id >= classes.Count) throw new InvalidDataException("Invalid class hierarchy.");
            var c = classes[id]!;
            return [.. c.Parent == 0 ? [] : Fields(c.Parent, depth + 1), .. c.Fields];
        }
        private List<Field> Members(List<Field> fields)
        {
            var mask = new byte[(fields.Count + 7) / 8];
            for (var i = 0; i < mask.Length; i++) mask[i] = Byte();
            return fields.Where((_, i) => (mask[i / 8] & (1 << (i % 8))) != 0).ToList();
        }
        private object? Value(Field f, int depth = 0)
        {
            if (--budget < 0 || depth > 32) throw new InvalidDataException("Tag complexity limit reached.");
            var type = f.Type & 15;
            if ((f.Type & 16) != 0)
            {
                var n = Count(type == 1 ? bytes.Length : 1_000_000);
                inspectionArrayCount = n;
                // Report-only recovery for the known fixed-width transform layout.
                // Normal inspection and every adjustment retain strict validation.
                if (diagnosticNonFiniteTransforms && f.Name == "transforms" && type == 6)
                {
                    Need(checked(n * 48));
                    if ((budget -= checked(n * 13)) < 0) throw new InvalidDataException("Tag complexity limit reached.");
                    var transforms = new object?[n];
                    for (var i = 0; i < n; i++)
                    {
                        var transform = new float[12];
                        for (var component = 0; component < 12; component++)
                        {
                            transform[component] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(pos, 4)); pos += 4;
                        }
                        transforms[i] = transform;
                    }
                    return transforms;
                }
                if (metadataOnly && f.Name is "transforms" or "floats" or "floatData" && type is >= 3 and <= 7)
                {
                    var width = type switch { 3 => 4, 6 => 48, 7 => 64, _ => 16 };
                    var size = checked(n * width); Need(size); pos += size;
                    return new MotionArrayCount(n);
                }
                if (type == 1 && skipByteArrays) { Need(n); pos += n; return null; }
                if (type == 1) { Need(n); var data = bytes.AsSpan(pos, n).ToArray(); pos += n; return data; }
                if (type == 2)
                {
                    var width = N();
                    inspectionArrayWidth = width;
                    if (width is < 1 or > 8) throw new InvalidDataException("Unknown integer array encoding.");
                    if (f.Name == "transformTrackToBoneIndices") BindingArrayWidth = width;
                }
                var a = new object?[n];
                if (type == 9)
                {
                    var id = classes.FindIndex(c => c?.Name == f.Class);
                    var fields = Members(Fields(id));
                    for (var i = 0; i < n; i++) a[i] = new Dictionary<string, object?>();
                    foreach (var field in fields)
                    {
                        if (field.Type == 2 && N() != 4) throw new InvalidDataException("Unknown integer column encoding.");
                        for (var i = 0; i < n; i++) ((Dictionary<string, object?>)a[i]!)[field.Name] = Value(field, depth + 1);
                    }
                }
                else for (var i = 0; i < n; i++)
                {
                    var start = pos;
                    a[i] = Value(f with { Type = type }, depth + 1);
                    if (type == 2 && f.Name == "transformTrackToBoneIndices") BindingIndices.Add(new(start, pos - start, (int)a[i]!));
                }
                return a;
            }
            if ((f.Type & 32) != 0)
            {
                if (type == 2 && N() != 4) throw new InvalidDataException("Unknown integer tuple encoding.");
                var a = new object?[f.Tuple]; for (var i = 0; i < a.Length; i++) a[i] = Value(f with { Type = type }, depth + 1); return a;
            }
            switch (type)
            {
                case 0: return null;
                case 1: return Byte();
                case 2: case 8: return N();
                case 3:
                    Need(4); var value = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(pos)); pos += 4;
                    if (!float.IsFinite(value) && !(allowPredictivePadding && f.Name == "floatData"
                        && BitConverter.SingleToInt32Bits(value) == -1)) throw new InvalidDataException("Non-finite float."); return value;
                case >= 4 and <= 7:
                    var vector = new float[type == 6 ? 12 : type == 7 ? 16 : 4];
                    for (var i = 0; i < vector.Length; i++) vector[i] = (float)Value(f with { Type = 3 }, depth + 1)!; return vector;
                case 9:
                    var obj = new Dictionary<string, object?>();
                    foreach (var field in Members(Fields(classes.FindIndex(c => c?.Name == f.Class)))) obj[field.Name] = Value(field, depth + 1); return obj;
                case 10:
                    var str = Str(DiagnosticInvalidBindingName && f.Name == "originalSkeletonName"
                        && inspectionClass > 0 && inspectionClass < classes.Count && classes[inspectionClass]?.Name == "hkaAnimationBinding");
                    if (f.Name == "originalSkeletonName") BindingNameToken = StringTokens[^1].Span;
                    return str;
                default: throw new InvalidDataException("Unsupported tag field.");
            }
        }
        public List<Dictionary<string, object?>> Read()
        {
            try { return ReadCore(); }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                var context = SummonFailureEvidence(ex, inspectionStage);
                context["ByteOffset"] = pos;
                context["ContainerByteCount"] = bytes.Length;
                context["RemainingBytes"] = Math.Max(0, bytes.Length - pos);
                context["ClassCount"] = classes.Count - 1;
                context["ObjectIndex"] = inspectionObject;
                context["ClassIndex"] = inspectionClass;
                context["FieldIndex"] = inspectionField;
                context["FieldType"] = inspectionFieldType;
                context["FieldRole"] = inspectionRole;
                context["LastArrayCount"] = inspectionArrayCount;
                context["LastIntegerArrayWidth"] = inspectionArrayWidth;
                context["TagVersion"] = inspectionVersion;
                context["StringTokenOffset"] = inspectionStringStart;
                context["StringEncodedLength"] = inspectionStringLength;
                context["StringTableCount"] = strings.Count;
                context["ValuesRead"] = (long)inspectionValueLimit - budget;
                context["ValueLimit"] = inspectionValueLimit;
                ex.Data[SummonFailureContext] = context;
                throw;
            }
        }
        private List<Dictionary<string, object?>> ReadCore()
        {
            if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 }))
                throw new InvalidDataException("Unsupported Havok container.");
            pos = 8;
            if (N() != 1) throw new InvalidDataException("Missing tag version.");
            var version = N(); inspectionVersion = version;
            if (version == 5)
            {
                Str(); Need(6);
                if (!bytes.AsSpan(pos, 6).SequenceEqual(new byte[] { 0x15, 0, 1, 0, 0x14, 0 })) throw new InvalidDataException("Unsupported SDK preamble."); pos += 6;
            }
            else if (version != 3) throw new InvalidDataException("Unsupported tagfile version.");
            inspectionStage = "ClassDefinitions";
            while (true)
            {
                var start = pos;
                if (N() != 2) { pos = start; break; }
                if (classes.Count > 256) throw new InvalidDataException("Too many classes.");
                var name = Str(); var classVersion = N(); var parent = Count(256); var count = Count(256); var fields = new List<Field>();
                for (var i = 0; i < count; i++)
                {
                    inspectionField = i;
                    var fieldName = Str(); var type = Count(63); var tuple = (type & 32) != 0 ? Count(256) : 0;
                    var klass = (type & 15) is 8 or 9 ? Str() : ""; fields.Add(new(fieldName, type, tuple, klass));
                }
                classes.Add(new(name, parent, fields, classVersion));
            }
            ObjectStart = pos;
            var objects = new List<Dictionary<string, object?>>();
            while (true)
            {
                inspectionStage = "ObjectHeader"; inspectionObject = objects.Count;
                inspectionField = inspectionFieldType = inspectionClass = -1;
                inspectionRole = "Other"; inspectionArrayCount = inspectionArrayWidth = -1;
                var tag = N(); if (tag == 7) { TagEnd = pos; break; }
                if (tag != 4 || objects.Count > 4096) throw new InvalidDataException("Unsupported object tag.");
                var id = N(); inspectionClass = id; var fields = Members(Fields(id));
                var obj = new Dictionary<string, object?> { ["$class"] = classes[id]!.Name };
                var objectFields = new Dictionary<string, ByteSpan>();
                foreach (var field in fields)
                {
                    inspectionStage = "ObjectField"; inspectionField++; inspectionFieldType = field.Type;
                    inspectionArrayCount = inspectionArrayWidth = -1;
                    inspectionRole = field.Name switch
                    {
                        "transforms" => "Transforms", "floatData" or "floats" => "FloatData",
                        "data" => "CompressedData", "transformTrackToBoneIndices" => "BoneBindings",
                        "bones" => "Bones", "parentIndices" => "Parents", "referencePose" => "ReferencePose",
                        "animation" => "AnimationReference", "originalSkeletonName" => "BindingName", _ => "Other",
                    };
                    var start = pos; obj[field.Name] = Value(field);
                    objectFields.Add(field.Name, new(start, pos - start));
                    if (!ObjectFields.TryAdd(classes[id]!.Name + "." + field.Name, new(start, pos - start)))
                        ObjectFields[classes[id]!.Name + "." + field.Name] = new(-1, 0); // Ambiguous: never surgically rewrite it.
                }
                objects.Add(obj);
                PerObjectFields.Add(objectFields);
            }
            inspectionStage = "ContainerTail"; inspectionField = inspectionFieldType = -1;
            while (pos < bytes.Length) if (Byte() != 0) throw new InvalidDataException("Unexpected data after tagfile.");
            return objects;
        }
    }
}

public sealed class PapFinding
{
    public string OriginalHash { get; set; } = "";
    public string DeclaredModel { get; set; } = "";
    public string BindingName { get; set; } = "";
    public string Codec { get; set; } = "";
    public string? SuggestedModel { get; set; }
    public string ProfileReference { get; set; } = "";
    public int ComparedTracks { get; set; }
    public int MatchedTracks { get; set; }
    public string Diagnostic { get; set; } = "";
    public bool YasCandidate { get; set; }
    public string? YasSourceProfile { get; set; }
    public int YasMatchedTranslations { get; set; }
    public List<int> UnboundBones { get; set; } = [];
    public bool RigRepairCandidate { get; set; }
    public string? RepairModel { get; set; }
    public string? RepairBinding { get; set; }
    public List<int> RemovedBones { get; set; } = [];
    public int OriginalTrackCount { get; set; }
    public int RepairedTrackCount { get; set; }
    public string? RepairMethod { get; set; }
}
