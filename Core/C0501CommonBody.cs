using System.Buffers.Binary;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record CommonBodyClip(byte[] Source, int Frames, string Model, int EncodedBones);
internal static YasMotionTransfer.BodyReference C0501CommonReference() {throw new InvalidDataException("Unsupported animation.");}internal static YasMotionTransfer.BodyReference CommonPredictiveBodyReference(string model)
{throw new InvalidDataException("Unsupported animation.");}internal static bool IsCommonBodyPredictive(DiagnosticPap info) {return false;}internal static bool CanRetargetCommonBodyPredictive(byte[] bytes)
{return false;}internal static CommonBodyClip PrepareCommonBodyPredictive(byte[] original, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] ReadC0501CommonSamplingSkeleton(CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] ReadCommonBodySamplingSkeleton(CommonBodyClip clip, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] ReadPrivateBodySamplingSkeleton(YasMotionTransfer.BodyReference reference, int count, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RetargetCommonBodySamples(byte[] original, int[] sampledBones, object?[] poses, int frames, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}}
