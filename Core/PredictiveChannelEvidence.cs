using System.Text.Json;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Independent of a source skeleton and native Havok. Export complete bounded
    // numeric tables so unknown layouts remain inspectable rather than silently
    // losing the useful offsets after the generic 512-value summary.
    private static JsonObject PredictiveChannelEvidence(Dictionary<string, object?> clip, CancellationToken token)
    {
        var result = new JsonObject { ["Version"] = 1,
            ["Evidence"] = "Numeric channel metadata only. Scalar interpretation follows the supported predictive layout; offsets are quantization origins, not proven rest poses. No compressed frame payload or native sampling is included." };
        const int limit = 16384;
        foreach (var key in new[] { "intData", "intArrayOffsets", "floatData", "floatArrayOffsets" })
        {
            token.ThrowIfCancellationRequested();
            if (clip.GetValueOrDefault(key) is not object?[] table) continue;
            result[key] = new JsonObject { ["Count"] = table.Length, ["Limit"] = limit,
                ["Values"] = new JsonArray(table.Take(limit).Select(v => SummarizeDiagnosticValue(v)).ToArray()),
                ["Omitted"] = Math.Max(0, table.Length - limit) };
        }
        if (clip.GetValueOrDefault("numBones") is not int bones || bones is < 1 or > 1024
            || clip.GetValueOrDefault("intData") is not object?[] ints || ints.Length > limit
            || clip.GetValueOrDefault("floatData") is not object?[] floats || floats.Length > limit
            || clip.GetValueOrDefault("intArrayOffsets") is not object?[] io || !ValidOffsets(io,9,ints.Length)
            || clip.GetValueOrDefault("floatArrayOffsets") is not object?[] fo || !ValidOffsets(fo,3,floats.Length))
        {
            result["InterpretationUnavailable"] = "Missing, oversized or invalid channel tables; retained bounded metadata is not assumed decodable.";
            return result;
        }
        var flags = (int)io[3]!; var start = (int)io[4]!; var end = (int)io[5]!;
        var steps = (int)fo[1]!; var offsets = (int)fo[2]!;
        if (end-start > bones*12 || start-flags < (end-start+15)/16)
        {
            result["InterpretationUnavailable"] = "Channel flags or counts exceed the supported interpretation.";
            return result;
        }
        var channels = new JsonArray(); var scalar = 0; var valid = true;
        for (var i=0; i<end-start; i++)
        {
            token.ThrowIfCancellationRequested();
            if (ints[start+i] is not int address || address < 0 || address >= bones*12
                || ints[flags+i/16] is not int bits) { valid=false; break; }
            var packedRotation = (bits & (1 << (i%16))) != 0;
            var component = address%12;
            var row = new JsonObject { ["Index"] = i, ["Address"] = address, ["BoneIndex"] = address/12,
                ["ComponentIndex"] = component, ["PackedRotation"] = packedRotation,
                ["Component"] = component switch { 0=>"TranslationX",1=>"TranslationY",2=>"TranslationZ",
                    8=>"ScaleX",9=>"ScaleY",10=>"ScaleZ",_=>"Other" } };
            if (!packedRotation)
            {
                if (steps+scalar >= offsets || offsets+scalar >= floats.Length
                    || floats[steps+scalar] is not float step || !float.IsFinite(step)
                    || floats[offsets+scalar] is not float origin || !float.IsFinite(origin)) { valid=false; break; }
                row["ScalarIndex"] = scalar++; row["QuantizationStep"] = step; row["QuantizationOffset"] = origin;
                row["NearlyConstant"] = MathF.Abs(step)<.00002f;
            }
            channels.Add(row);
        }
        result["InterpretationValid"] = valid;
        if (!valid)
        {
            result["InterpretationUnavailable"] = "A channel address or scalar table entry is invalid; partial decoding discarded.";
            return result;
        }
        result["Channels"] = channels;
        result["ScalarChannelCount"] = scalar;
        result["ReferenceComparisons"] = JsonSerializer.SerializeToNode(new[] {"C0101","C0201","C0601"}.Select(model =>
        {
            var reference=YasMotionTransfer.SourceBodyReference(model);
            var eligible=channels.OfType<JsonObject>().Where(c=>c["PackedRotation"]!.GetValue<bool>()==false
                && c["BoneIndex"]!.GetValue<int>() is >=3 and <=100 && c["ComponentIndex"]!.GetValue<int>()<3
                && c["NearlyConstant"]!.GetValue<bool>()).ToArray();
            var matched=eligible.Count(c=>MathF.Abs(c["QuantizationOffset"]!.GetValue<float>()
                - reference.Rest[c["BoneIndex"]!.GetValue<int>()][c["ComponentIndex"]!.GetValue<int>()])<.002f);
            return new { Model=model, Compared=eligible.Length, Matched=matched,
                PassesExistingTranslationCheck=eligible.Length>=90 && matched>=eligible.Length*.9 };
        }));
        return result;
    }
}
