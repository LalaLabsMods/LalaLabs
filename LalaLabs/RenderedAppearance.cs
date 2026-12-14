using LalaTrainer.Core;

namespace LalaLabs;

internal static class RenderedAppearance
{
    internal static bool IsLalafell(ushort raceSexId) => raceSexId is 1101 or 1201;
    internal static LalafellGender Gender(ushort raceSexId) => raceSexId switch
    {
        1101 => LalafellGender.Male,
        1201 => LalafellGender.Female,
        _ => throw new UserNoticeException("Automatic playback testing requires a rendered Lalafell character."),
    };
}

