using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

// The draft is kept apart from saved preferences until the user confirms the choice.
internal sealed class IntroductionSetup(PlaybackSettings settings)
{
    internal const int CurrentStudioWelcomeVersion = 3;
    internal static bool NeedsStudioWelcome(PlaybackSettings settings) => settings.StudioWelcomeVersion < CurrentStudioWelcomeVersion;
    internal static PlaybackSettings EnterStudio(PlaybackSettings current)
    {
        var updated = JsonSerializer.Deserialize<PlaybackSettings>(JsonSerializer.Serialize(current))!;
        updated.StudioWelcomeVersion = Math.Max(updated.StudioWelcomeVersion, CurrentStudioWelcomeVersion);
        return updated;
    }
    public bool Male { get; set; } = settings.LalafellConversion.Male;
    public bool Female { get; set; } = settings.LalafellConversion.Female;
    public bool CanComplete => Male || Female;
    public PlaybackSettings Confirm(PlaybackSettings current)
    {
        if (!CanComplete) throw new UserNoticeException("Choose at least one Lalafell gender.");
        var updated = JsonSerializer.Deserialize<PlaybackSettings>(JsonSerializer.Serialize(current))!;
        updated.LalafellConversion.Male = Male;
        updated.LalafellConversion.Female = Female;
        updated.LalafellConversion.Validate();
        updated.IntroductionCompleted = true;
        return updated;
    }
}
