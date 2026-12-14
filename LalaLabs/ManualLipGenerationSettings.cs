using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record ManualLipGenerationSettings(int Opening,double OffsetSeconds,bool ResumeChat)
{
    internal static ManualLipGenerationSettings From(VocalTiming timing,bool resumeChat)
        =>new(timing.Opening,timing.OffsetSeconds,resumeChat);
    internal static ManualLipGenerationSettings From(AnimationCase animation)
        =>new(animation.NaturalMouthOpening,animation.ManualVocalTiming?.OffsetSeconds??0,animation.LipSyncResumeAfterChat);
    internal void Apply(VocalTiming timing,ref bool resumeChat)
    {timing.Opening=Opening;timing.OffsetSeconds=OffsetSeconds;resumeChat=ResumeChat;}
}
