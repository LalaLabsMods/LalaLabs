using LalaTrainer.Core;

namespace LalaLabs;

// UI-only choices. Never write these into the installed review until Apply succeeds.
internal sealed class LipSyncPendingSettings
{
    internal bool FullFace;
    internal int Type;
    internal bool ResumeChat;
    internal int OriginalOpening;
    internal int NaturalOpening;
    internal int OuterFollow;
    internal bool Expanded;
    internal bool Chosen;
    internal LipSyncPendingSettings(AnimationCase a)
    {
        FullFace = !a.MouthOnlyLipSync && a.LipSyncFullFace;
        Type = a.LipSyncConversionType;
        ResumeChat = a.LipSyncResumeAfterChat;
        OriginalOpening = a.LipSyncMouthOpening;
        NaturalOpening = a.NaturalMouthOpening;
        OuterFollow = a.LipSyncOuterLipFollow;
        Expanded = false;
    }
    internal LipSyncAdjustment Adjustment => Type == 2 ? new(NaturalOpening, 30) : new(OriginalOpening, OuterFollow);
    internal static LipSyncAdjustment StoredAdjustment(AnimationCase a, int type) => type == 2
        ? new(a.NaturalMouthOpening, 30) : new(a.LipSyncMouthOpening, a.LipSyncOuterLipFollow);
    internal bool TuningChanged(IEnumerable<AnimationCase> animations) => animations.Any(a => Adjustment != StoredAdjustment(a, Type));
    internal bool Pending(IEnumerable<AnimationCase> animations, bool prepared) => !prepared && Chosen
        || animations.Any(a => FullFace != a.LipSyncFullFace || Type != a.LipSyncConversionType || ResumeChat != a.LipSyncResumeAfterChat
            || Adjustment != StoredAdjustment(a, Type));
}
