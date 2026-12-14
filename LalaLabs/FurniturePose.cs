namespace LalaLabs;

internal enum FurnitureStance { ChairSit, Doze }
internal sealed record FurniturePose(FurnitureStance Stance, int Pose, string? SeatedCommand = null)
{
    internal string? SeatedName => SeatedCommand switch { "/doze" => "Doze", "/clap" => "Clap", "/wave" => "Wave", _ => null };
    internal int EntryPose(int? currentChairPose) => SeatedCommand is null ? PlaybackPose : currentChairPose ?? 0;
    // Filename numbers are labels, not a reliable doze pose-index mapping.
    // Doze playback searches the current character's available poses and
    // verifies the loaded target instead of assuming a numeric offset.
    internal int PlaybackPose => Pose;
    internal const string DisabledNotice = "Sit / Doze anywhere setting is disabled. Manual emote triggering is required for this test";
    internal static FurniturePose? Find(string path)
    {
        path = path.Replace('\\', '/').ToLowerInvariant();
        if (!path.Contains("/bt_common/emote/", StringComparison.Ordinal) || !path.EndsWith(".pap", StringComparison.Ordinal)) return null;
        var file = Path.GetFileNameWithoutExtension(path);
        // These exact body targets are chair variants of ordinary emotes, not
        // bed doze or cpose slots. The command must be sent after chair entry.
        var seatedCommand = file switch { "s_doze" => "/doze", "s_clap" => "/clap", "s_goodbye_st" => "/wave", _ => null };
        if (seatedCommand is not null && path.Contains("/animation/a", StringComparison.Ordinal))
            return new(FurnitureStance.ChairSit, 0, seatedCommand);
        // The default chair pose has no s_pose00 filename. Route it through
        // the same stance/cpose selector instead of sending /lounge alone,
        // which can leave the character on their saved nonzero chair pose.
        if (file == "sit") return new(FurnitureStance.ChairSit, 0);
        // The base Sleep entry/loop belongs to the same bed stance as l_poseXX,
        // but its hidden emote row may have no text command in the game sheets.
        if (file is "bed_liedown_start" or "bed_liedown_loop") return new(FurnitureStance.Doze, 0);
        var stance = file.StartsWith("s_pose", StringComparison.Ordinal) ? FurnitureStance.ChairSit
            : file.StartsWith("l_pose", StringComparison.Ordinal) ? FurnitureStance.Doze : (FurnitureStance?)null;
        if (stance is null || file.Length < 8 || !int.TryParse(file.AsSpan(6, 2), out var pose)
            || file.Length > 8 && file[8] != '_') return null;
        return new(stance.Value, pose);
    }
}

internal sealed class PlaybackSettings
{
    public bool EnableSafetyList { get; set; } = true;
    public bool EnableDiagnosticsCapture { get; set; }
    public bool IntroductionCompleted { get; set; }
    public int StudioWelcomeVersion { get; set; }
    public LalaTrainer.Core.LalafellConversionSettings LalafellConversion { get; set; } = new();
    public bool SitDozeAnywhere { get; set; } = true;
    public bool StartMinimised { get; set; }
    public bool ShowMinimisedBot { get; set; } = true;
    public bool BackupModsAsPmp { get; set; }
    public HashSet<string> FavouriteBones { get; set; } = new(StringComparer.Ordinal);
    public List<LalaTrainer.Core.BoneFilterPreset> BoneFilterPresets { get; set; } = [];
    public bool StarterBonePresetsInitialized { get; set; }
    public LalaTrainer.Core.TailMovementSettings? TailMovementDefaults { get; set; }
}
