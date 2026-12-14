using LalaTrainer.Core;

namespace LalaLabs;

internal static class ConversionAdjustments
{
    internal static void Reapply(Conversion conversion, CancellationToken token,
        Action<Conversion, CancellationToken> boneFilters)
    {
        VfxConversion.Reapply(conversion, token);
        boneFilters(conversion, token);
        VfxAttachmentConversion.Reapply(conversion, token);
        AudioAdjustmentConversion.Reapply(conversion, token);
        AudioMuteConversion.Reapply(conversion, token);
    }
}
