using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record LipSyncAdjustment(int MouthOpening = 70, int OuterLipFollow = 30)
{
    internal const int MaximumMouthOpening = 120;
    internal static LipSyncAdjustment From(AnimationCase animation) => animation.LipSyncConversionType == 2
        ? new(animation.NaturalMouthOpening, 30) : new(animation.LipSyncMouthOpening, animation.LipSyncOuterLipFollow);
    internal bool IsRecommended => MouthOpening == 70 && OuterLipFollow == 30;
    internal void Validate()
    {
        if (MouthOpening is < 0 or > MaximumMouthOpening || OuterLipFollow is < 0 or > 100)
            throw new InvalidDataException("Mouth opening must be between 0% and 120%. Outer lip follow must be between 0% and 100%.");
    }
    internal void Apply(AnimationCase animation)
    {
        Validate();
        if (animation.LipSyncConversionType == 2)
        {
            animation.NaturalMouthOpening = MouthOpening;
            return;
        }
        animation.LipSyncMouthOpening = MouthOpening;
        animation.LipSyncOuterLipFollow = OuterLipFollow;
    }
}
