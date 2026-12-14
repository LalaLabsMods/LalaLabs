using System.Numerics;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record LegacyWorryProfile(string SourceHash,string Model,string Codec,float Duration,
        string RigPath,YasMotionTransfer.FaceRig Rig,float[][] Poses,int[]? Bones=null);
internal static byte[]? PrepareReviewedLegacyWorry(byte[] bytes,string gamePath,YasMotionTransfer.FaceRig target,
        string binding,CancellationToken token)
{return null;}private static bool SameLegacyWorryPose(float[] pose,float[] expected)
{return false;}private static void ValidateLegacyWorryReference(LegacyWorryProfile profile,YasMotionTransfer.FaceRig target)
{throw new InvalidDataException("Unsupported animation.");}}
