namespace LalaTrainer.Core;

public static partial class PapInspector
{
internal static bool CanRetargetCompactUncompressed(byte[] bytes)
{return false;}private static (YasPap Pap, DiagnosticPap Info, YasMotionTransfer.BodyReference Reference) ReadCompactUncompressed(byte[] bytes,CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RetargetCompactUncompressed(byte[] bytes,CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] NormaliseCompactRetargetOutput(byte[] bytes,CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}}
