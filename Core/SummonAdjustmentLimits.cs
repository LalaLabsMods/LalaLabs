using System.Numerics;

namespace LalaTrainer.Core;

internal static class SummonAdjustmentLimits
{
    internal const float MinimumScale = .1f, MaximumScale = 1.2f, RecommendedScale = .5f;
    internal const float MaximumOffset = 2f;
    internal static void Validate(float factor, Vector3 offset)
    {
        if (!float.IsFinite(factor) || factor < MinimumScale || factor > MaximumScale)
            throw new ArgumentOutOfRangeException(nameof(factor), "Summon size must be between 10% and 120%.");
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z)
            || Math.Abs(offset.X) > MaximumOffset || Math.Abs(offset.Y) > MaximumOffset || Math.Abs(offset.Z) > MaximumOffset)
            throw new ArgumentOutOfRangeException(nameof(offset), "Summon offsets must be within 2 units on each axis.");
    }
}
