using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Only this private key carries trusted, explicitly constructed context.
    private static readonly object SummonFailureContext = new();

    internal static void MarkSummonFailureStage(Exception error, string stage)
    {
        if (error.Data[SummonFailureContext] is null)
            error.Data[SummonFailureContext] = SummonFailureEvidence(error, stage);
    }

    internal static JsonObject SummonFailureEvidence(Exception error, string stage)
    {
        if (error.Data[SummonFailureContext] is JsonObject context) return (JsonObject)context.DeepClone();
        // Exact matches only. Never export messages, runtime type names or source strings.
        var code = error.Message switch
        {
            "Truncated tagfile." => "TruncatedTagData",
            "Tag integer overflow." => "IntegerOverflow",
            "Tag integer too large." => "IntegerEncodingTooLong",
            "Tag count out of range." => "CountOutOfRange",
            "Unknown string." => "InvalidStringReference",
            "Invalid class hierarchy." => "InvalidClassHierarchy",
            "Tag complexity limit reached." => "ParserComplexityLimit",
            "Unknown integer array encoding." => "UnsupportedIntegerArrayEncoding",
            "Unknown integer column encoding." => "UnsupportedIntegerColumnEncoding",
            "Unknown integer tuple encoding." => "UnsupportedIntegerTupleEncoding",
            "Non-finite float." => "NonFiniteFloat",
            "Unsupported tag field." => "UnsupportedFieldType",
            "Unsupported Havok container." => "UnsupportedContainer",
            "Missing tag version." => "MissingTagVersion",
            "Unsupported SDK preamble." => "UnsupportedSdkPreamble",
            "Unsupported tagfile version." => "UnsupportedTagVersion",
            "Too many classes." => "ClassLimitExceeded",
            "Unsupported object tag." => "UnsupportedObjectTag",
            "Unexpected data after tagfile." => "UnexpectedTrailingData",
            "Unsupported predictive PAP layout." => "UnsupportedPredictivePapLayout",
            "Unsupported predictive container references." => "UnvalidatedPredictiveSchemaOrReferences",
            "Unvalidated predictive schema." => "UnvalidatedPredictiveSchema",
            "Unsupported predictive frame or block layout." => "InvalidPredictiveBlocks",
            "Unexpected non-finite predictive values." => "UnexpectedNonFinitePredictiveMetadata",
            "Predictive channel indices were out of range." => "InvalidPredictiveChannels",
            "Unsupported predictive summon clip features." => "UnsupportedPredictiveClipFeatures",
            "Summon diagnostic motion exceeds the sampling size limit." => "PredictiveSamplingSizeLimit",
            "The game Havok registry is unavailable." or "The game Havok registries are unavailable." => "GameDecoderUnavailable",
            "Havok could not load the animation." => "NativeAnimationLoadFailed",
            "Havok could not load the reference skeleton." => "NativeSkeletonLoadFailed",
            "Havok animation container was missing." => "NativeContainerMissing",
            "Unexpected persistent sampling container dimensions." => "NativeContainerDimensionsMismatch",
            "The loaded binding and reference dimensions did not match the reviewed sample." => "NativeBindingDimensionsMismatch",
            "The native animation did not match the inspected PAP." => "NativeAnimationMetadataMismatch",
            "The native bone bindings did not match the inspected PAP." => "NativeBoneBindingsMismatch",
            "The loaded animation reference changed during sampling." => "NativeReferenceChanged",
            "Havok returned a non-finite transform." => "NonFiniteNativeTransform",
            "Decoded summon dimensions or bindings did not match." => "DecodedMotionMismatch",
            "Unsupported summon clip container." => "UnsupportedSummonContainer",
            "Unsupported summon clip references." => "UnsupportedSummonClipReferences",
            "Unsupported summon clip schema." => "IncompatibleSummonClassSchema",
            "No predictive summon clips were found." => "NoPredictiveClips",
            "Incomplete predictive summon clip replacement." => "IncompletePredictiveClipReplacement",
            "An unrelated summon clip changed during decoding." => "UnrelatedClipChanged",
            "This summon needs a supported weapon animation format." => "UnsupportedPapFormat",
            "Invalid summon PAP layout." => "InvalidPapSections",
            "The summon clips do not match their skeleton or PAP header." => "ClipCountMismatch",
            "Ambiguous summon animation references." => "AmbiguousClipReferences",
            "This summon animation layout is not supported yet." => "UnsupportedClipFeatures",
            "The summon animation does not safely match its skeleton." => "InvalidTrackBindingsOrFrames",
            "The summon exceeds the adjustment size limit." => "AdjustmentSizeLimit",
            "The summon skeleton has an invalid bone layout." => "InvalidSkeletonDimensions",
            "The summon has no valid root hierarchy." => "InvalidRootHierarchy",
            "The summon hierarchy contains invalid parents or cycles." => "InvalidParentsOrCycles",
            "This multi-root summon supports sizing only; position adjustments need one shared root." => "PositionRequiresSingleRoot",
            "Position 2 cannot resolve this summon reference root transform." => "InvalidReferenceRootTransform",
            "Overlapping summon animation fields." => "OverlappingAnimationFields",
            "The adjusted summon failed validation." => "AdjustedAnimationValidationFailed",
            "The summon reference pose cannot be resized safely." => "UnsupportedReferencePose",
            "The resized summon skeleton failed validation." => "AdjustedSkeletonValidationFailed",
            "The invalid summon track cannot use a leaf reference-pose fallback." => "InvalidLeafReferencePoseFallback",
            "The invalid summon track is not consistently unusable across all motion components and frames." => "PartiallyInvalidTrackNotRepairable",
            "Missing summon spline data." => "MissingSplineData",
            "Unsupported summon spline block layout." => "UnsupportedSplineBlocks",
            "Truncated summon spline block." => "TruncatedSplineBlock",
            "Invalid summon spline scalar." => "NonFiniteSplineScalar",
            "Unsupported summon spline curve." => "UnsupportedSplineCurve",
            "Invalid summon spline knots." => "InvalidSplineKnots",
            "Unsupported summon spline vector encoding." => "UnsupportedSplineVectorEncoding",
            "Invalid summon spline range." => "InvalidSplineRange",
            "Unsupported summon spline quaternion encoding." => "UnsupportedSplineRotationEncoding",
            "Unsupported trailing summon spline data." => "UnexpectedSplineTrailingData",
            _ => error switch
            {
                System.Text.DecoderFallbackException => "InvalidTextEncoding",
                OverflowException => "NumericOverflow",
                ArgumentOutOfRangeException or IndexOutOfRangeException => "DataBoundsExceeded",
                KeyNotFoundException => "RequiredFieldMissing",
                InvalidCastException => "UnexpectedValueType",
                TimeoutException => "NativeSamplingTimeout",
                _ => "UnsupportedLayout",
            },
        };
        return new JsonObject { ["Stage"] = stage, ["Code"] = code };
    }
}
