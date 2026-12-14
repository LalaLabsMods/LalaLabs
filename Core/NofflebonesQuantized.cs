using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private sealed record NoffleReference(string SourceSkeletonHash, string Model, string[] Names, int[] Parents, float[][] Rest);
private static NoffleReference LoadNoffleSource(string model, string resource)
{throw new InvalidDataException("Unsupported animation.");}private sealed record NoffleQuantized(YasPap Pap, byte[] Data, int Bones, int Frames, int Header, int Stride,
        int StaticScalars, int StaticRotations, int DynamicScalars, int DynamicRotations,
        int StaticElements, int DynamicElements, int StaticValues, int Minimums, int Steps,
        int[] RotationBones, string RotationAddressing, NoffleReference Reference);
internal static bool CanRetargetNofflebones(byte[] bytes)
{return false;}internal static YasMotionTransfer.BodyReference QuantizedBodySourceReference(string model) {throw new InvalidDataException("Unsupported animation.");}private static NoffleQuantized ReadNoffleQuantized(byte[] bytes, CancellationToken token, bool compactEditing = false)
{throw new InvalidDataException("Unsupported animation.");}internal static (int[] Bones, string Addressing) ResolveQuantizedRotationAddresses(int[] elements, int[] binding, int boneCount)
{throw new InvalidDataException("Unsupported animation.");}internal static object NofflebonesConversionEvidence(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}private static float QuantizedFinite(byte[] data, int at)
{throw new InvalidDataException("Unsupported animation.");}private static Quaternion QuantizedRotation(byte[] bytes, int at)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RetargetNofflebones(byte[] original, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}private static object?[] DecodeQuantizedFrames(NoffleQuantized clip, int[] sourceBones, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}}
