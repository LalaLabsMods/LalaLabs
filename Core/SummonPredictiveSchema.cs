using System.Text;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private sealed record SummonSchemaTemplate(byte[] Prefix, TagReader Reader);
    private static readonly Lazy<SummonSchemaTemplate> TrustedSummonPredictiveSchema = new(() => BuildSummonPredictiveSchema(0));
    private static readonly Lazy<SummonSchemaTemplate> TrustedSummonPredictiveSchemaV1 = new(() => BuildSummonPredictiveSchema(1));

    // Common SDK types come from the bundled, previously validated uncompressed
    // template. The predictive type is an explicit contract, never copied from
    // an untrusted resource. Fixed offset arrays are 9 and 3 signed integers.
    private static readonly Field[] PredictiveSchemaFields =
    [
        new("numBones", 2, 0, ""), new("numFloatSlots", 2, 0, ""), new("numFrames", 2, 0, ""),
        new("compressedData", 17, 0, ""), new("intData", 18, 0, ""), new("floatData", 19, 0, ""),
        new("intArrayOffsets", 34, 9, ""), new("floatArrayOffsets", 34, 3, ""),
        new("firstFloatBlockScaleAndOffsetIndex", 2, 0, ""),
    ];

    private static SummonSchemaTemplate BuildSummonPredictiveSchema(int version)
    {
        if (version is not (0 or 1)) throw new InvalidDataException("Unvalidated predictive schema.");
        using var resource = typeof(PapInspector).Assembly.GetManifestResourceStream("LalaTrainer.SampledAnimationTemplate.hkx")
            ?? throw new InvalidDataException("The uncompressed Havok template is missing.");
        using var input = new MemoryStream(); resource.CopyTo(input); var bytes = input.ToArray();
        var baseline = new TagReader(bytes); baseline.Read();
        using var output = new MemoryStream(); using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        output.Write(bytes.AsSpan(0, baseline.ObjectStart));
        void Text(string text) { var value = Encoding.UTF8.GetBytes(text); WriteTagInt(writer, value.Length); writer.Write(value); }
        var parent = baseline.Schemas.ToList().FindIndex(c => c?.Name == "hkaAnimation");
        if (parent < 1) throw new InvalidDataException("Unsupported summon clip schema.");
        WriteTagInt(writer, 2); Text("hkaPredictiveCompressedAnimation"); WriteTagInt(writer, version);
        WriteTagInt(writer, parent); WriteTagInt(writer, PredictiveSchemaFields.Length);
        foreach (var field in PredictiveSchemaFields)
        {
            Text(field.Name); WriteTagInt(writer, field.Type);
            if ((field.Type & 32) != 0) WriteTagInt(writer, field.Tuple);
        }
        var prefix = output.ToArray(); WriteTagInt(writer, 7);
        var reader = new TagReader(output.ToArray()); reader.Read();
        return new(prefix, reader);
    }

    // Only this exact owned prefix can bypass the old complete-table hashes.
    // Every payload/reference/frame/channel check still runs afterward.
    private static bool IsTrustedSummonPredictivePrefix(byte[] bytes, TagReader reader)
        => bytes.AsSpan(0, reader.ObjectStart).SequenceEqual(TrustedSummonPredictiveSchema.Value.Prefix)
            || bytes.AsSpan(0, reader.ObjectStart).SequenceEqual(TrustedSummonPredictiveSchemaV1.Value.Prefix);

    private static SummonSchemaTemplate SummonPredictiveTemplateFor(TagReader source)
        => source.Schemas.SingleOrDefault(c => c?.Name == "hkaPredictiveCompressedAnimation")?.Version == 1
            ? TrustedSummonPredictiveSchemaV1.Value : TrustedSummonPredictiveSchema.Value;

    private static InvalidDataException PredictiveSchemaFailure(string role, string code, int field = -1,
        int? expected = null, int? actual = null, int? expectedVersion = null, int? actualVersion = null)
    {
        var error = new InvalidDataException("Predictive schema validation failed.");
        error.Data[SummonFailureContext] = new JsonObject
        {
            ["Stage"] = "PredictiveSchemaValidation", ["Code"] = code, ["ClassRole"] = role,
            ["FieldIndex"] = field, ["Expected"] = expected, ["Actual"] = actual,
            ["ExpectedVersion"] = expectedVersion, ["ActualVersion"] = actualVersion,
        };
        return error;
    }

    private static void ValidateSummonPredictiveSchema(TagReader source)
    {
        // Versions 0 and 1 have explicit field contracts and retain their own
        // version tags. Unsupported versions still get a complete layout audit.
        var trusted = SummonPredictiveTemplateFor(source).Reader;
        var differences = new JsonArray();
        void Difference(string role, string code, int field = -1, int? expected = null, int? actual = null,
            int? expectedVersion = null, int? actualVersion = null)
        {
            differences.Add(SummonFailureEvidence(PredictiveSchemaFailure(role, code, field, expected, actual, expectedVersion, actualVersion),
                "PredictiveSchemaValidation"));
        }
        var roles = new (string Name, string Role)[]
        {
            ("hkRootLevelContainer", "RootContainer"), ("hkRootLevelContainerNamedVariant", "RootVariant"),
            ("hkBaseObject", "BaseObject"), ("hkReferencedObject", "ReferencedObject"),
            ("hkaAnimationContainer", "AnimationContainer"), ("hkaAnimationBinding", "Binding"),
            ("hkaAnimation", "AnimationBase"), ("hkaPredictiveCompressedAnimation", "PredictiveAnimation"),
        };
        foreach (var (name, role) in roles)
        {
            var expected = trusted.Schemas.Single(c => c?.Name == name)!;
            var matches = source.Schemas.Where(c => c?.Name == name).ToArray();
            if (matches.Length != 1)
            { Difference(role, "RequiredSchemaMissingOrAmbiguous", expected: 1, actual: matches.Length); continue; }
            var actual = matches[0]!;
            if (actual.Version != expected.Version)
                Difference(role, "SchemaVersionMismatch", expectedVersion: expected.Version, actualVersion: actual.Version);
            var oldParent = actual.Parent == 0 ? null : actual.Parent > 0 && actual.Parent < source.Schemas.Count ? source.Schemas[actual.Parent]!.Name : "";
            var newParent = expected.Parent == 0 ? null : trusted.Schemas[expected.Parent]!.Name;
            if (oldParent != newParent) Difference(role, "SchemaParentMismatch");
            // Exact type 0 has no serialized value. Only additional predictive
            // declarations qualify; array/tuple flags and duplicate names do not.
            bool Ignorable(Field field) => name == "hkaPredictiveCompressedAnimation"
                && !expected.Fields.Any(f => f.Name == field.Name)
                && field.Type == 0 && field.Tuple == 0 && field.Class.Length == 0;
            var meaningfulCount = actual.Fields.Count(f => !Ignorable(f));
            if (meaningfulCount != expected.Fields.Count || actual.Fields.Select(f => f.Name).Distinct().Count() != actual.Fields.Count)
                Difference(role, "SchemaFieldCountMismatch", expected: expected.Fields.Count, actual: actual.Fields.Count);
            for (var index = 0; index < expected.Fields.Count; index++)
            {
                var field = expected.Fields[index]; var suppliedFields = actual.Fields.Where(f => f.Name == field.Name).ToArray();
                if (suppliedFields.Length != 1)
                { Difference(role, suppliedFields.Length == 0 ? "RequiredSchemaFieldMissing" : "SchemaFieldAmbiguous", index); continue; }
                var supplied = suppliedFields[0];
                // A length-prefixed integer array can safely become a fixed tuple
                // only after its actual length is checked by the writer/preflight.
                var equivalentOffsetArray = name == "hkaPredictiveCompressedAnimation" && field.Type == 34 && supplied.Type == 18;
                if (supplied.Type != field.Type && !equivalentOffsetArray)
                    Difference(role, "SchemaFieldTypeMismatch", index, field.Type, supplied.Type);
                if (!equivalentOffsetArray && supplied.Tuple != field.Tuple)
                    Difference(role, "SchemaTupleSizeMismatch", index, field.Tuple, supplied.Tuple);
                if (supplied.Class != field.Class) Difference(role, "SchemaFieldReferenceMismatch", index);
            }
            for (var index = 0; index < actual.Fields.Count; index++)
                if (!expected.Fields.Any(f => f.Name == actual.Fields[index].Name) && !Ignorable(actual.Fields[index]))
                {
                    Difference(role, "UnexpectedSchemaField", expected: null, actual: actual.Fields[index].Type);
                    differences[^1]!["ActualFieldIndex"] = index; differences[^1]!["ActualTupleSize"] = actual.Fields[index].Tuple;
                }
        }
        if (differences.Count > 0)
        {
            var error = new InvalidDataException("Predictive schema validation failed.");
            var failure = (JsonObject)differences[0]!.DeepClone();
            failure["Differences"] = differences; failure["DifferenceCount"] = differences.Count;
            failure["SchemaInspectionComplete"] = true;
            failure["SupportedPredictiveVersions"] = new JsonArray(0, 1);
            error.Data[SummonFailureContext] = failure; throw error;
        }
    }
}
