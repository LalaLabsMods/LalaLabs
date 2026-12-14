using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record CompactElezenClip(byte[] Source, int Frames);
internal static bool IsCompactElezenPredictive(DiagnosticPap info) {return false;}internal static bool CanRetargetCompactElezen(byte[] bytes)
{return false;}internal static CompactElezenClip PrepareCompactElezen(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static bool IsCompactC0201Predictive(DiagnosticPap info) {return false;}internal static CompactElezenClip PrepareCompactC0201(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static bool CanRetargetCompactC0201(byte[] bytes)
{return false;}internal static bool IsCompactC0901Predictive(DiagnosticPap info) {return false;}internal static CompactElezenClip PrepareCompactC0901(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static bool CanRetargetCompactC0901(byte[] bytes)
{return false;}internal static YasMotionTransfer.BodyReference CompactRetargetReference(string model)
{throw new InvalidDataException("Unsupported animation.");}internal static bool IsCompactC0101Editing(DiagnosticPap info) {return false;}internal static CompactElezenClip PrepareCompactBodyEditing(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static bool IsReportedSparseSplineEditing(DiagnosticPap info) {return false;}internal static bool IsCompactBodyEditing(DiagnosticPap info) {return false;}internal static YasMotionTransfer.FaceRig CompactBodyEditingRig(string model)
{throw new InvalidDataException("Unsupported animation.");}internal static bool IsCompactHighlanderBody(DiagnosticPap info) {return false;}internal static CompactElezenClip PrepareHighlanderNormalisation(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] NormaliseHighlanderSamples(byte[] bytes, int[] bones, object?[] poses, int frames, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}private static CompactElezenClip PrepareCompactBody(byte[] bytes, string model, int frameLimit, float durationLimit,
        int byteLimit, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] ReadCompactElezenSamplingSkeleton()
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] ReadCompactBodySamplingSkeleton(string model)
{throw new InvalidDataException("Unsupported animation.");}}
