using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
private static bool PreserveReviewedTailAuxiliary(DiagnosticPap info,DiagnosticMotion motion) {return false;}internal static bool CanRetargetStandardTailBody(byte[] bytes)
{return false;}private static (SummonContainer Container,DiagnosticPap Info,YasMotionTransfer.BodyReference Reference) ReadStandardTailBody(byte[] bytes,CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RetargetStandardTailBody(byte[] bytes,CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}}
