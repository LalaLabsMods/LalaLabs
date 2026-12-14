namespace LalaTrainer.Core;

public static partial class PapInspector
{
internal static bool IsGenericNativeElezenBody(DiagnosticPap info){return false;}internal static bool IsNativeVanillaBody(DiagnosticPap info){return false;}internal static byte[] RetargetNativeVanillaBody(byte[] source,byte[] skeleton,
        Func<byte[],DiagnosticPap,byte[],CancellationToken,(object?[] Poses,int[] Bones)> sample,CancellationToken token,
        DiagnosticPap? nativeApproval=null)
{throw new InvalidDataException("Unsupported animation.");}}

internal sealed partial class AutomaticConversion
{
internal static bool CanRetryNativeStartup(AnimationCase animation) {return false;}private bool MatchesNativeVanillaBody(byte[] bytes,DiagnosticPap info,string destination)
{return false;}}
