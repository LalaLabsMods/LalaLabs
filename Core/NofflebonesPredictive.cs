using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record NofflebonesPredictiveClip(byte[] Source, int Frames, string Model, int SamplingBones = 449);
private static bool MatchesNoffle450Binding(DiagnosticPap info) {return false;}internal static int[] NofflebonesBodySamplingBones(DiagnosticPap info)
{throw new InvalidDataException("Unsupported animation.");}internal static int NofflebonesPredictiveFrameCount(byte[] bytes, DiagnosticPap info, int samplingBones)
{throw new InvalidDataException("Unsupported animation.");}internal static bool IsNofflebonesPredictive(DiagnosticPap info) {return false;}internal static bool CanRetargetNofflebonesPredictive(byte[] original)
{return false;}internal static NofflebonesPredictiveClip PrepareNofflebonesPredictive(byte[] original, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] ReadNofflebonesSamplingSkeleton(string model, int samplingBones = 449, CancellationToken token = default)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RetargetNofflebonesSampled(byte[] original, int[] sampledBones, object?[] poses, int frames, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}}
