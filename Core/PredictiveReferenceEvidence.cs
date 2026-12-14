using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Report-only analysis. These values are not decoded motion or permission to
    // sample an unsupported compression layout in the game's native runtime.
    internal static JsonObject PredictiveReferenceEvidence(byte[] bytes, DiagnosticPap info, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length > AnimationEditByteLimit || info.Motions.SingleOrDefault()?.Codec != "hkaPredictiveCompressedAnimation")
            throw new InvalidDataException("Unsupported predictive reference evidence input.");
        var reader = new TagReader(bytes[info.HavokOffset..info.TimelineOffset], valueLimit: AnimationEditValueLimit, allowPredictivePadding: true);
        var objects = reader.Read();
        ValidateSummonPredictiveSchema(reader);
        var clip = objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation");
        return PredictiveReferenceEvidenceFromFields(info, clip, token);
    }

    internal static JsonObject PredictiveReferenceEvidenceFromFields(DiagnosticPap info, Dictionary<string, object?> clip, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (info.Motions.SingleOrDefault() is not { Codec: "hkaPredictiveCompressedAnimation", Tracks: > 0 } motion
            || clip.GetValueOrDefault("type") is not 5
            || clip.GetValueOrDefault("numBones") is not int bones || bones is < 2 or > 512
            || clip.GetValueOrDefault("numFrames") is not int frames || frames is < 2 or > 18001
            || clip.GetValueOrDefault("intData") is not object?[] ints
            || clip.GetValueOrDefault("floatData") is not object?[] floats
            || clip.GetValueOrDefault("intArrayOffsets") is not object?[] offsets || !ValidOffsets(offsets, 9, ints.Length)
            || clip.GetValueOrDefault("floatArrayOffsets") is not object?[] floatOffsets || !ValidOffsets(floatOffsets, 3, floats.Length))
            throw new InvalidDataException("Unsupported predictive translation table dimensions.");
        if (motion.TrackToBone.Length != motion.Tracks || motion.TrackToBone.Distinct().Count() != motion.Tracks
            || motion.TrackToBone.Any(b => b < 0 || b >= bones)) throw new InvalidDataException("Invalid predictive bone bindings.");
        var flags = (int)offsets[3]!; var start = (int)offsets[4]!; var count = (int)offsets[5]! - start;
        var steps = (int)floatOffsets[1]!; var values = (int)floatOffsets[2]!;
        if (count < 0 || count > bones * 12 || flags + (count + 15) / 16 > start)
            throw new InvalidDataException("Unsupported predictive translation flags.");
        var translations = new JsonArray(); var seen = new HashSet<int>(); var scalar = 0; var varying = 0;
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (ints[flags + i / 16] is not int bits || ints[start + i] is not int channel
                || channel < 0 || channel >= bones * 12 || !seen.Add(channel))
                throw new InvalidDataException("Invalid predictive channel identity or flags.");
            if ((bits & (1 << (i % 16))) != 0) { varying++; continue; }
            if (steps + scalar >= values || values + scalar >= floats.Length
                || floats[steps + scalar] is not float step || !float.IsFinite(step)
                || floats[values + scalar] is not float value || !float.IsFinite(value))
                throw new InvalidDataException("Invalid predictive stored value table.");
            scalar++;
            var bone = channel / 12; var axis = channel % 12;
            if (bone is < 3 or > 100 || axis >= 3 || Math.Abs(step) >= .00002f) continue;
            translations.Add(new JsonObject { ["Bone"] = bone, ["Axis"] = axis, ["StoredValue"] = value, ["QuantizationStep"] = step });
        }
        var result = new JsonObject
        {
            ["EncodedBones"] = bones, ["Frames"] = frames, ["BoundTracks"] = motion.Tracks,
            ["HighestBoundBone"] = motion.TrackToBone.Max(), ["StoredScalarChannels"] = scalar, ["VaryingChannels"] = varying,
            ["UnboundEncodedBones"] = new JsonArray(Enumerable.Range(0, bones).Except(motion.TrackToBone.Select(b => (int)b)).Select(b => (JsonNode)JsonValue.Create(b)!).ToArray()),
            ["StoredBodyTranslations"] = translations, ["ReferenceChecks"] = new JsonArray(),
            ["Evidence"] = "Nearly constant predictive translation channels compared with reference offsets. Uses full in-memory tables even when generic report arrays are truncated. These are stored offsets, not decoded frames; matches do not prove custom hierarchy or complete motion compatibility. No compressed payload is exported."
        };
        foreach (var profile in Profiles.Value) AddPredictiveReferenceComparison(result, profile.Race, profile.Reference, profile.Translations);
        return result;
    }

    internal static void AddPredictiveReferenceComparison(JsonObject evidence, string model, string reference, float[][] translations)
    {
        var channels = (evidence["StoredBodyTranslations"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(c => c["Bone"]!.GetValue<int>() < translations.Length).ToArray();
        var errors = channels.Select(c => Math.Abs(c["StoredValue"]!.GetValue<float>()
            - translations[c["Bone"]!.GetValue<int>()][c["Axis"]!.GetValue<int>()])).ToArray();
        evidence["ReferenceChecks"]!.AsArray().Add(new JsonObject
        {
            ["Model"] = model, ["Reference"] = reference, ["ReferenceBones"] = translations.Length,
            ["ComparedTranslationChannels"] = errors.Length, ["MatchedWithinTolerance"] = errors.Count(e => e < .002f),
            ["Tolerance"] = .002f, ["MeanAbsoluteError"] = errors.Length == 0 ? null : JsonValue.Create(errors.Average()),
            ["MaximumAbsoluteError"] = errors.Length == 0 ? null : JsonValue.Create(errors.Max()),
        });
    }
}
