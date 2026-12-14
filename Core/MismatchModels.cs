namespace LalaTrainer.Core;

// Paths/option labels stay only in private resume state; Storage exports anonymous IDs.
public sealed class MismatchStudy
{
    public string Mode { get; set; } = "HeaderMismatch";
    public int ModId { get; set; }
    public int? RetestOfModId { get; set; }
    public DateTimeOffset ScannedUtc { get; set; }
    public string Completion { get; set; } = "InProgress";
    public string Notes { get; set; } = "";
    public List<MismatchTest> Tests { get; set; } = [];
}
public sealed class MismatchTest
{
    public List<int> SharedFileTestIds { get; set; } = [];
    public int Id { get; set; }
    public int OptionId { get; set; }
    public int AnimationId { get; set; }
    public List<string> SourceRaces { get; set; } = [];
    public string LocalPath { get; set; } = "";
    public List<string> TargetKeys { get; set; } = [];
    public PapFinding Finding { get; set; } = new();
    public string? PatchedPath { get; set; }
    public string? PatchedHash { get; set; }
    public DateTimeOffset? PreparedUtc { get; set; }
    public DateTimeOffset? ReportedUtc { get; set; }
    public string Result { get; set; } = "Inspected";
    public string Notes { get; set; } = "";
}

