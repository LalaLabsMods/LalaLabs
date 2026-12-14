using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static object SplineBodyDiagnosticSummary(byte[] bytes, DiagnosticPap info,int? editingBoneCount=null)
    {
        var reader = new TagReader(bytes[info.HavokOffset..info.TimelineOffset]);
        var objects = reader.Read();
        var animation = objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaSplineCompressedAnimation");
        string preflight;
        try { preflight = "Passed managed validation; frames=" + SplineBodyFrameCount(bytes, info,
            editingBoneCount:IsReportedSparseSplineEditing(info)?CompactBodyEditingRig("C0101").Names.Length:editingBoneCount); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
        { preflight = "Rejected: " + ex.Message; }
        return new
        {
            ManagedBodyPreflight = preflight,
            Schemas = reader.Schemas.Where(s => s is not null).Select(s => new
            {
                s!.Name, s.Version, Parent = s.Parent == 0 ? null : reader.Schemas[s.Parent]?.Name,
                Fields = s.Fields.Select(f => new { f.Name, f.Type, f.Tuple, f.Class }).ToArray(),
            }).ToArray(),
            Fields = animation.Where(p => p.Key != "$class").ToDictionary(p => p.Key, p => p.Value switch
            {
                byte[] data => (object)new { Bytes = data.Length },
                object?[] array => new { Count = array.Length, Values = array.Length <= 128 ? array : null },
                _ => p.Value,
            }),
        };
    }

    private static readonly Field[] BodySplineFields =
    [
        new("numFrames", 2, 0, ""), new("numBlocks", 2, 0, ""), new("maxFramesPerBlock", 2, 0, ""),
        new("maskAndQuantizationSize", 2, 0, ""), new("blockDuration", 3, 0, ""),
        new("blockInverseDuration", 3, 0, ""), new("frameDuration", 3, 0, ""),
        new("blockOffsets", 18, 0, ""), new("floatBlockOffsets", 18, 0, ""),
        new("transformOffsets", 18, 0, ""), new("floatOffsets", 18, 0, ""),
        new("data", 17, 0, ""), new("endian", 2, 0, ""),
    ];

    // Validate both reflected types and the encoded blocks on the worker before
    // allowing the game's native loader to see a spline body animation.
    internal static int SplineBodyFrameCount(byte[] bytes, DiagnosticPap info, CancellationToken token = default,
        int? editingBoneCount = null)
        => SplineBodyFrameCountCore(bytes, info, token, editingBoneCount);

    private static int SplineBodyFrameCountCore(byte[] bytes, DiagnosticPap info, CancellationToken token,
        int? editingBoneCount, TagReader? parsedReader = null, List<Dictionary<string, object?>>? parsedObjects = null)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length is < 78 or > 32 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001
            || (editingBoneCount is null ? !AutomaticConversion.CompressedRetargetModels.Contains(info.DeclaredModel)
                : editingBoneCount is < 2 or > 512 || !System.Text.RegularExpressions.Regex.IsMatch(info.DeclaredModel, @"^C\d{4}$"))
            || info.PapAnimationCount != 1 || info.ModelType != 0 || info.Variant != 0
            || info.InfoOffset < 26 || (long)info.InfoOffset + 40 > info.HavokOffset
            || info.HavokOffset < 66 || info.TimelineOffset <= info.HavokOffset || info.TimelineOffset > bytes.Length - 12
            || !bytes.AsSpan(info.TimelineOffset, 4).SequenceEqual("TMLB"u8)
            || info.Motions.SingleOrDefault() is not { Codec: "hkaSplineCompressedAnimation", Blend: 0, Tracks: > 0 } motion
            || motion.Tracks > (editingBoneCount ?? 166)
            || motion.TrackToBone.Length != motion.Tracks || motion.TrackToBone.Distinct().Count() != motion.Tracks
            || motion.TrackToBone.Any(bone => bone < 0 || bone >= (editingBoneCount ?? 167))
            || !float.IsFinite(motion.Duration) || motion.Duration <= 0 || motion.Duration > 240)
            throw new InvalidDataException("Unsupported spline body header, binding or duration.");
        var reader = parsedReader ?? new TagReader(bytes[info.HavokOffset..info.TimelineOffset]);
        var objects = parsedObjects ?? reader.Read();
        ValidateBodySplineSchema(reader);
        foreach (var obj in objects)
            foreach (var field in new[] { "memSizeAndFlags", "referenceCount" })
                if (obj.GetValueOrDefault(field) is not null)
                    throw new InvalidDataException("Serialized spline runtime bookkeeping is unsupported.");
        var classes = objects.Select(o => o.GetValueOrDefault("$class") as string).ToArray();
        var required = new[] { "hkRootLevelContainer", "hkaAnimationContainer", "hkaAnimationBinding", "hkaSplineCompressedAnimation" };
        var resourceVariant = objects.Count == 5 && classes.Count(c => c == "hkMemoryResourceContainer") == 1;
        if ((!resourceVariant && objects.Count != 4) || required.Any(c => classes.Count(value => value == c) != 1))
            throw new InvalidDataException("Unsupported spline body container objects.");
        Dictionary<string, object?> Object(string name) => objects.Single(o => o.GetValueOrDefault("$class") as string == name);
        var root = Object("hkRootLevelContainer"); var container = Object("hkaAnimationContainer");
        var binding = Object("hkaAnimationBinding"); var clip = Object("hkaSplineCompressedAnimation");
        int Id(Dictionary<string, object?> value) => objects.IndexOf(value) + 1;
        static bool Empty(Dictionary<string, object?> value, string key) => value.GetValueOrDefault(key) is null or object?[] { Length: 0 };
        var resourceId = 0;
        if (resourceVariant)
        {
            ValidateEmptySplineResourceSchema(reader);
            var resource = Object("hkMemoryResourceContainer");
            if (resource.Keys.Any(k => k is not ("$class" or "name" or "resourceHandles" or "children"))
                || resource.GetValueOrDefault("name") is not (null or "")
                || !Empty(resource, "resourceHandles") || !Empty(resource, "children"))
                throw new InvalidDataException("Only an empty spline resource container is supported.");
            resourceId = Id(resource);
        }
        var variantIds = new HashSet<int>();
        var validVariants = root.GetValueOrDefault("namedVariants") is object?[] variants
            && variants.Length == (resourceVariant ? 2 : 1) && variants.All(value =>
            {
                if (value is not Dictionary<string, object?> named) return false;
                var reference = Convert.ToInt32(named.GetValueOrDefault("variant") ?? 0);
                if (!variantIds.Add(reference)) return false;
                return reference == Id(container) && named.GetValueOrDefault("className") as string == "hkaAnimationContainer"
                    || resourceVariant && reference == resourceId && named.GetValueOrDefault("className") as string == "hkMemoryResourceContainer";
            });
        if (!validVariants
            || container.GetValueOrDefault("animations") is not object?[] animations || animations.Length != 1 || Convert.ToInt32(animations[0]) != Id(clip)
            || container.GetValueOrDefault("bindings") is not object?[] bindings || bindings.Length != 1 || Convert.ToInt32(bindings[0]) != Id(binding)
            || !Empty(container, "skeletons") || !Empty(container, "attachments") || !Empty(container, "skins")
            || Convert.ToInt32(binding.GetValueOrDefault("animation") ?? 0) != Id(clip)
            || Convert.ToInt32(binding.GetValueOrDefault("blendHint") ?? 0) != 0
            || binding.GetValueOrDefault("originalSkeletonName") as string != motion.Binding
            || binding.GetValueOrDefault("transformTrackToBoneIndices") is not object?[] indices
            || !indices.Select(Convert.ToInt32).SequenceEqual(motion.TrackToBone.Select(b => (int)b))
            || !Empty(binding, "floatTrackToFloatSlotIndices") || !Empty(binding, "partitionIndices")
            || Convert.ToInt32(clip.GetValueOrDefault("type") ?? -1) != 3
            || Convert.ToInt32(clip.GetValueOrDefault("numberOfTransformTracks") ?? 0) != motion.Tracks
            || Convert.ToInt32(clip.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0
            || Convert.ToInt32(clip.GetValueOrDefault("extractedMotion") ?? 0) != 0 || !Empty(clip, "annotationTracks")
            || clip.GetValueOrDefault("duration") is not float duration || duration != motion.Duration
            || clip.GetValueOrDefault("numFrames") is not int frames || frames is < 2 or > 7201
            || (long)frames * motion.Tracks > 500_000
            || clip.GetValueOrDefault("numBlocks") is not int blocks || blocks is < 1 or > 128
            || clip.GetValueOrDefault("maxFramesPerBlock") is not int perBlock || perBlock is < 2 or > 256
            || (long)blocks * perBlock < frames || blocks > frames
            || clip.GetValueOrDefault("frameDuration") is not float frameTime || !float.IsFinite(frameTime) || frameTime <= 0
            || MathF.Abs(frameTime * (frames - 1) - duration) > MathF.Max(.002f, duration * .001f)
            || clip.GetValueOrDefault("blockDuration") is not float blockTime || !float.IsFinite(blockTime) || blockTime <= 0
            || clip.GetValueOrDefault("blockInverseDuration") is not float inverse || !float.IsFinite(inverse) || inverse <= 0
            || MathF.Abs(blockTime * inverse - 1) > .002f
            || Convert.ToInt32(clip.GetValueOrDefault("endian") ?? 0) != 0)
            throw new InvalidDataException("Unsupported spline body frames, timing or container references.");
        try
        {
            // Validate every mask, range, knot, quantized stream, quaternion byte
            // count and block boundary; this is an in-memory no-op, not a repair.
            var bones = motion.TrackToBone.Select(b => (int)b).ToArray();
            _ = RewriteSummonSpline(clip, bones, bones, new("", [], [], []), false, new HashSet<int>(), Vector3.Zero, token,
                validateQuaternionFloats: true);
        }
        catch (InvalidDataException ex) { throw new InvalidDataException("Unsupported spline body encoding: " + ex.Message, ex); }
        return frames;
    }

    private static void ValidateEmptySplineResourceSchema(TagReader reader)
    {
        void Require(string name, int version, string parent, Field[] fields)
        {
            var matches = reader.Schemas.Where(s => s?.Name == name).ToArray();
            if (matches is not [{ } schema] || schema.Version != version
                || schema.Parent == 0 || reader.Schemas[schema.Parent]?.Name != parent
                || !schema.Fields.SequenceEqual(fields))
                throw new InvalidDataException("Unsupported empty spline resource schema: " + name);
        }
        Require("hkResourceBase", 0, "hkReferencedObject", []);
        Require("hkResourceContainer", 0, "hkResourceBase", []);
        Require("hkMemoryResourceContainer", 1, "hkResourceContainer",
        [new("name", 10, 0, ""), new("parent", 0, 0, ""),
            new("resourceHandles", 24, 0, "hkMemoryResourceHandle"), new("children", 24, 0, "hkMemoryResourceContainer")]);
    }

    private static void ValidateBodySplineSchema(TagReader source)
    {
        using var stream = typeof(PapInspector).Assembly.GetManifestResourceStream("LalaTrainer.SampledAnimationTemplate.hkx")
            ?? throw new InvalidDataException("The body animation schema reference is missing.");
        using var buffer = new MemoryStream(); stream.CopyTo(buffer);
        var baseline = new TagReader(buffer.ToArray()); baseline.Read();
        foreach (var name in new[] { "hkRootLevelContainer", "hkRootLevelContainerNamedVariant", "hkBaseObject", "hkReferencedObject",
            "hkaAnimationContainer", "hkaAnimationBinding", "hkaAnimation", "hkaSplineCompressedAnimation" })
        {
            var matches = source.Schemas.Where(c => c?.Name == name).ToArray();
            if (matches.Length != 1) throw new InvalidDataException($"Missing or ambiguous spline schema: {name}.");
            var actual = matches[0]!;
            var expected = baseline.Schemas.SingleOrDefault(c => c?.Name == name);
            var parent = actual.Parent == 0 ? null : source.Schemas[actual.Parent]?.Name;
            var expectedParent = expected is null ? "hkaAnimation" : expected.Parent == 0 ? null : baseline.Schemas[expected.Parent]?.Name;
            IReadOnlyList<Field> fields = expected is null ? BodySplineFields : expected.Fields;
            var version = expected?.Version ?? 0;
            // Older SDKs declare runtime-only fields explicitly; Type=0 means
            // no bytes are serialized. Do not relax actual on-disk field types.
            if (name == "hkReferencedObject" && actual.Fields.Select(f => f.Name).SequenceEqual(new[] { "memSizeAndFlags", "referenceCount" }))
                fields = [new("memSizeAndFlags", 0, 0, ""), new("referenceCount", 0, 0, "")];
            if (name == "hkaAnimationBinding" && actual.Version == 1)
            { version = 1; fields = fields.Where(f => f.Name != "partitionIndices").ToArray(); }
            if (actual.Version != version || parent != expectedParent || actual.Fields.Count != fields.Count
                || actual.Fields.Select(f => f.Name).Distinct().Count() != actual.Fields.Count
                || fields.Any(f => !actual.Fields.Contains(f)))
                throw new InvalidDataException($"Unvalidated spline schema fields or version: {name} (version {actual.Version}).");
        }
    }
}
