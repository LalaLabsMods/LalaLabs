using System.Numerics;
using System.Text.Json;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private sealed record WorryMotionReference(string SourceFileHash, string SourceSkeletonHash,
        float Duration, int[] Bones, float[][] Poses);
internal static bool IsReviewedWorryCopy(byte[] bytes, YasMotionTransfer.FaceRig sourceRig, string sourceGamePath)
{return false;}}
