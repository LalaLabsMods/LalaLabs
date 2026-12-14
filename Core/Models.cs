using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace LalaTrainer.Core;

public static class JsonData
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
    public static JsonObject Parse(string text) => JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
        { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
        ?? throw new InvalidDataException("Expected a JSON object.");
}

public sealed class TrainerState
{
    public int SchemaVersion { get; set; } = 1;
    public int NextModId { get; set; } = 1;
    public string ModRoot { get; set; } = "";
    public Dictionary<string, int> ModIds { get; set; } = [];
    public HashSet<int> Excluded { get; set; } = [];
    public List<ModReport> Reports { get; set; } = [];
    public ModSession? Active { get; set; }
    public List<MismatchStudy> MismatchStudies { get; set; } = [];
}

public sealed class ModSession
{
    public int GenderSchemaVersion { get; set; }
    public LalafellConversionSettings? GenderSettings { get; set; }
    public bool MismatchMode { get; set; }
    public bool AutomaticConversion { get; set; }
    public int ModId { get; set; }
    public bool IgnoreC0101 { get; set; }
    public string Directory { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public List<ModDocument> Documents { get; set; } = [];
    public List<TestOption> Options { get; set; } = [];
    public List<string> Formats { get; set; } = [];
    public bool Started { get; set; }
    public int Round { get; set; }
    public string Notes { get; set; } = "";
    public bool HadExistingLala { get; set; }
}

public sealed class ModDocument
{
    public string Path { get; set; } = "";
    public string DiskHash { get; set; } = "";
    public JsonObject Root { get; set; } = new();
}

public sealed class TestOption
{
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public int Document { get; set; }
    public string[] NodePath { get; set; } = [];
    public List<string> Formats { get; set; } = [];
    public List<AnimationCase> Animations { get; set; } = [];
    public List<string> GeneratedKeys { get; set; } = [];
    public bool HadExistingLala { get; set; }
    public bool ExistingTrial { get; set; }
    public bool Awaiting { get; set; }
    public bool Worked { get; set; }
    public bool Checked { get; set; }
    public bool EffectsIssue { get; set; }
    public int Attempt { get; set; }
    public string Status { get; set; } = "Ready";
    public string? BlockReason { get; set; }
}

public enum AnimationFeedback { NotTested, Worked, Failed }

public sealed class AnimationCase
{
    public List<ValidatedFacialCue> ValidatedFacialCues { get; set; } = [];
    public List<AnimationSafetyEvent> CrashPrevention { get; set; } = [];
    public bool SafetyBlocked { get; set; }
    public string? LastPreparationVersion { get; set; }
    public LalafellGender Gender { get; set; }
    public int VersionFamily { get; set; }
    public bool? LinkedGender { get; set; }
    public string? LinkedGenderNotice { get; set; }
    public string? PreparedSourceRace { get; set; }
    public int Id { get; set; }
    public string Destination { get; set; } = "";
    public List<Candidate> Candidates { get; set; } = [];
    public List<string> ExcludedSources { get; set; } = [];
    public List<string> PresentRaceCodes { get; set; } = [];
    public int CandidateIndex { get; set; } = -1;
    public List<string> TargetKeys { get; set; } = [];
    public List<string> GeneratedKeys { get; set; } = [];
    public bool HadExistingLala { get; set; }
    public bool ExistingTrial { get; set; }
    public bool Awaiting { get; set; }
    public bool Worked { get; set; }
    public bool Checked { get; set; }
    public AnimationFeedback Feedback { get; set; } = AnimationFeedback.NotTested;
    public bool AlternativesExhausted { get; set; }
    public bool ConversionSkipped { get; set; }
    public bool RestartConversion { get; set; }
    public DateTimeOffset? TrialPreparedUtc { get; set; }
    public bool EffectsIssue { get; set; }
    public int Attempt { get; set; }
    // Independent of conversion/source history: an explicit revert starts the
    // visible review counter at zero, even when the original trial is prepared.
    public int? ReviewTestAttempt { get; set; }
    public List<int> FailedFaceMethods { get; set; } = [];
    public string Status { get; set; } = "Ready";
    public string? BlockReason { get; set; }
    public string? PapContentFingerprint { get; set; }
    public List<PapTrialReport>? PapTrials { get; set; }
    public Dictionary<string, string>? PreparedTargetHashes { get; set; }
    public DisabledLalafellState? DisabledLalafell { get; set; }
    public BoneFilterState? BoneFilter { get; set; }
    public TailMovementState? TailMovement { get; set; }
    public AddedVfxState? AddedVfx { get; set; }
    public Dictionary<string,AudioMuteTimeline>? MutedAudio { get; set; }
    public AudioAdjustmentState? AudioAdjustment { get; set; }
    public List<FaceRetargetSource>? FaceSources { get; set; }
    public int FaceAdjustment { get; set; }
    public int FaceAdjustmentCount { get; set; }
    public bool FaceUsesVanilla { get; set; }
    public bool? FaceVanillaAvailable { get; set; }
    public bool FaceRetargetUnavailable { get; set; }
    public bool IsLipSync { get; set; }
    public VocalTiming? ManualVocalTiming { get; set; }
    public string? ResidentLipClip { get; set; }
    public bool ResidentLipUncompressed { get; set; }
    public bool LegacyLipSync { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MouthOnlyLipSync => ManualVocalTiming is not null || ResidentLipClip is not null || LegacyLipSync;
    public bool LipSyncDeferred { get; set; }
    public bool LipSyncFullFace { get; set; }
    public int LipSyncConversionType { get; set; } = 1;
    public bool LipSyncResumeAfterChat { get; set; }
    public int NaturalMouthOpening { get; set; } = 70;
    public int LipSyncMouthOpening { get; set; } = 70;
    public int LipSyncOuterLipFollow { get; set; } = 30;
    public List<string>? LipSyncBodyTargets { get; set; }
    public uint? AttachedExpression { get; set; }
    public string? AttachedExpressionName { get; set; }
    public CustomExpression? AttachedCustomExpression { get; set; }
    public bool? ExpressionFullAnimation { get; set; }
    public Dictionary<string, string>? ExpressionBasePaths { get; set; }
    public bool ExpressionReplacesLipSync { get; set; }
    public bool LipSyncExpressionEyesOnly { get; set; }
    public Dictionary<string, float[]>? VfxScaleBaseline { get; set; }
    public Dictionary<string, string>? VfxPrivateSources { get; set; }
    public bool VfxDetected { get; set; }
    public List<string>? VfxEffects { get; set; }
    public string? VfxDetectionSource { get; set; }
}

public sealed record FaceRetargetSource(string Target, string GamePath, string LocalPath);

public enum BoneFilterMode { RemoveAnimation, HoldNeutral }
public sealed record BoneFilterBaseline(string Path, string Hash);
public sealed record AudioMuteTrack(int Offset,short[] Original,short[] Muted);
public sealed record AudioMuteTimeline(string SoundSignature,AudioMuteTrack[] Tracks);
public sealed class BoneFilterState
{
    public List<string> Bones { get; set; } = [];
    public BoneFilterMode Mode { get; set; }
    public Dictionary<string, BoneFilterBaseline> Baselines { get; set; } = [];
    public Dictionary<string, string> Outputs { get; set; } = [];
    public List<PapTrialReport>? Trials { get; set; }
    public Dictionary<string, string>? PreparedHashes { get; set; }
    public bool ExistingTrial { get; set; }
    public string? Fingerprint { get; set; }
}

public sealed class DisabledLalafellState
{
    public Dictionary<string, string> Redirects { get; set; } = [];
    public Dictionary<string, string> Hashes { get; set; } = [];
    public bool Awaiting { get; set; }
    public AnimationFeedback Feedback { get; set; }
    public bool Worked { get; set; }
    public bool Checked { get; set; }
}

public sealed class Candidate
{
    public string Race { get; set; } = "";
    public List<string> SourceKeys { get; set; } = [];
    public Dictionary<string, string>? SourceFiles { get; set; }
}

// Export models deliberately contain no mod/option/animation names or paths.
public sealed class ModReport
{
    public int ModId { get; set; }
    public bool IgnoreC0101 { get; set; }
    public bool AutomaticConversion { get; set; }
    public int? RetestOfModId { get; set; }
    public int GroupingVersion { get; set; } = 1;
    public List<string> Formats { get; set; } = [];
    public List<OptionReport> Options { get; set; } = [];
    public List<RoundReport> Rounds { get; set; } = [];
    public string Completion { get; set; } = "InProgress";
}

public sealed class OptionReport
{
    public int OptionId { get; set; }
    public bool ExistingC1101 { get; set; }
    public List<string> Formats { get; set; } = [];
    public List<AnimationReport> Animations { get; set; } = [];
    public string Status { get; set; } = "Pending";
    public string? BlockReason { get; set; }
    public List<AttemptReport> Attempts { get; set; } = [];
}

public sealed class AnimationReport
{
    public int AnimationId { get; set; }
    public List<string> Available { get; set; } = [];
    public List<string> ExcludedSources { get; set; } = [];
    public List<string> PresentRaceCodes { get; set; } = [];
    public string Status { get; set; } = "Pending";
    public string? BlockReason { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TrialOrder { get; set; }
    public List<SkippedCandidateReport> SkippedCandidates { get; set; } = [];
}

public sealed class SkippedCandidateReport
{
    public string Race { get; set; } = "";
    public int? EquivalentToAttempt { get; set; }
    public int Round { get; set; }
    public string Reason { get; set; } = "AlreadyFailedMapping";
    public string MappingFingerprint { get; set; } = "";
    public string NormalizedMappingFingerprint { get; set; } = "";
}

public sealed class AttemptReport
{
    public string ResultSelection { get; set; } = "LegacyCheckbox";
    public string FeedbackGranularity { get; set; } = "Option";
    public int Attempt { get; set; }
    public int Round { get; set; }
    public bool ExistingSupport { get; set; }
    public DateTimeOffset PreparedUtc { get; set; }
    public DateTimeOffset? ReportedUtc { get; set; }
    public List<SourceReport> Sources { get; set; } = [];
    public string Result { get; set; } = "Pending";
    public bool EffectsOrAudioIssue { get; set; }
    public int? EquivalentToAttempt { get; set; }
    public string? MappingFingerprint { get; set; }
}

public sealed class SourceReport
{
    public int AnimationId { get; set; }
    public string? Race { get; set; }
    public bool HasFurtherCandidates { get; set; }
    public int? Attempt { get; set; }
    public bool? IsNewTrial { get; set; }
    public DateTimeOffset? PreparedUtc { get; set; }
    public string? Result { get; set; }
    public bool EffectsOrAudioIssue { get; set; }
    public string? MappingFingerprint { get; set; }
    public string? NormalizedMappingFingerprint { get; set; }
    public int? EquivalentToAttempt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PapContentFingerprint { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PapTrialReport>? PapTrials { get; set; }
}

public sealed record PapTrialReport(string SourceHash, string PreparedHash, string DeclaredModel,
    string PreparedModel, string DetectedProfile, string Method, string Inspection, string? Codec = null,
    bool LegacyFaceCueRemoved = false, bool BodyControlsExcluded = false, bool DefaultLalafellFace = false,
    bool NativeIdleLoopMetadata = false, bool OriginalFacialCuePreserved = false);

public sealed record ValidatedFacialResource(string GamePath, string Hash, string SkeletonPath, string SkeletonHash);
public sealed record ValidatedFacialCue(string BodyKey, string Motion, string Library, List<ValidatedFacialResource> Resources);

public sealed class RoundReport
{
    public int Round { get; set; }
    public string Action { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTimeOffset SubmittedUtc { get; set; }
}
