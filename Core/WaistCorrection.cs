using System.Numerics;

namespace LalaTrainer.Core;

internal static class WaistCorrection
{
    public const string Method = "SourceModelCorrectWaistFresh-v1";
    public const string TargetRigHash = "F8DA4EFE5EADE968ED5217938441367F6BBC2021D8B47882F0B09261EA9DEB33";
    private const int HipBone = 3;
    private const int SpineBone = 4;
public static Dictionary<int, float[][]> Transfer(int[] boneIndices, object?[] poses)
{throw new InvalidDataException("Unsupported animation.");}private static Quaternion Rotation(float[] pose)
{throw new InvalidDataException("Unsupported animation.");}}
