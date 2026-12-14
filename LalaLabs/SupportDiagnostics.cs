using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;
using LalaTrainer.Runtime;

namespace LalaLabs;

internal sealed class SupportFailure
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset TestedUtc { get; set; } = DateTimeOffset.UtcNow;
    public ModEntry Mod { get; set; } = null!;
    public Review Review { get; set; } = new();
    public int Option { get; set; }
    public int Animation { get; set; }
    public bool Resolved { get; set; }
    public JsonObject Character { get; set; } = new();
}

internal sealed partial class SupportDiagnostics(string directory)
{
    internal static bool IsPreparationUnavailable(TestOption option, AnimationCase animation) =>
        !animation.ConversionSkipped && animation.DisabledLalafell is null
        && (animation.SafetyBlocked || animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true
            || new ReviewTest(option, [animation]).AutomaticallyUnavailable);

    internal static JsonObject PreparationEvidence(AnimationCase animation) => new()
    {
        ["PreparationFailure"] = true,
        ["Unavailable"] = "Animation preparation failed or was blocked. No playback test was started for this record.",
        ["Status"] = animation.Status,
        ["BlockReason"] = animation.BlockReason,
        ["Evidence"] = "Saved preparation state and validation events; no failed-playback character snapshot exists.",
    };

    internal static AnimationCase[] ResidentPlaybackEvidence(TestOption option,AnimationCase selected)
    {
        var selectedKeys=selected.TargetKeys.ToHashSet(StringComparer.Ordinal);
        var lips=option.Animations.Where(a=>a.Gender==selected.Gender && a.ResidentLipClip is not null
            && (selected.ResidentLipClip is { } clip ? a.ResidentLipClip==clip
                : a.LipSyncBodyTargets?.Any(selectedKeys.Contains)==true)).ToArray();
        var bodyKeys=lips.SelectMany(a=>a.LipSyncBodyTargets ?? []).ToHashSet(StringComparer.Ordinal);
        return lips.Concat(option.Animations.Where(a=>a.Gender==selected.Gender && a.TargetKeys.Any(bodyKeys.Contains)))
            .Where(a=>!a.SafetyBlocked && a.DisabledLalafell is null && !a.ConversionSkipped && ReviewTest.HasPlaybackMapping(a))
            .Distinct().ToArray();
    }

    internal static AnimationCase[] FacialPlaybackEvidence(TestOption option,AnimationCase selected)
    {
        if(selected.IsLipSync)return [];
        var clips=selected.TargetKeys.Where(k=>k.Contains("/animation/f",StringComparison.Ordinal)
            && k.Contains("/nonresident/",StringComparison.Ordinal)).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        if(clips.Count==0)return [];
        return option.Animations.Where(a=>a.Gender==selected.Gender && !a.SafetyBlocked && a.DisabledLalafell is null
            && !a.ConversionSkipped && ReviewTest.HasPlaybackMapping(a) && a.TargetKeys.Any(k=>
                k.Contains("/animation/f",StringComparison.Ordinal) && k.Contains("/nonresident/",StringComparison.Ordinal)
                && clips.Contains(Path.GetFileName(k)))).ToArray();
    }

    internal static void KeepPartialAssetEvidence(JsonObject entry, Action analyse)
    {
        try { analyse(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            entry["AnalysisUnavailable"] = ex.Message;
            entry["AnalysisExceptionType"] = ex.GetType().Name;
        }
    }
    internal static string Redact(string text, string modDirectory)
    {
        if (modDirectory.Length > 0) text = text.Replace(modDirectory, "[mod folder]", StringComparison.OrdinalIgnoreCase)
            .Replace(modDirectory.Replace('\\', '/'), "[mod folder]", StringComparison.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0) text = text.Replace(home, "[user folder]", StringComparison.OrdinalIgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(text, @"(?i)[a-z]:[\\/][^\r\n""<>]*", "[local path]");
    }

    internal static JsonObject PlaybackComparison(JsonObject character, DiagnosticPap pap, string gamePath)
    {
        var targets = (character["PenumbraResolvedTargets"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(target => target["GamePath"]?.GetValue<string>() == gamePath).ToArray();
        var controls = (character["RuntimePlayback"]?["Partials"] as JsonArray ?? []).OfType<JsonObject>()
            .SelectMany(partial => (partial["Controls"] as JsonArray ?? []).OfType<JsonObject>()).ToArray();
        var matches = new JsonArray();
        foreach (var control in controls.Where(control => control["Unavailable"] is null))
        {
            var resource = control["PapResource"] as JsonObject;
            var sameBuffer = resource?["LoadedPapHash"]?.GetValue<string>() == pap.FileHash;
            var header = resource?["LoadedHeader"]?.Deserialize<LoadedPapHeader>();
            var selectedPath = targets.Any(target => target["ResolvedPathHash"]?.GetValue<string>() == resource?["PathHash"]?.GetValue<string>()
                && resource?["PathHash"] is not null && target["ExpectedFileHash"]?.GetValue<string>() == pap.FileHash);
            var bones = control["TrackToBone"]?.Deserialize<short[]>() ?? [];
            var structural = pap.Motions.Any(motion => motion.Tracks == control["Tracks"]?.GetValue<int>()
                && motion.Binding == control["Binding"]?.GetValue<string>() && motion.Blend == control["Blend"]?.Deserialize<int>()
                && Math.Abs(motion.Duration - (control["Duration"]?.GetValue<float>() ?? -1)) < .0001f
                && motion.TrackToBone.SequenceEqual(bones));
            if (!sameBuffer && !selectedPath && !structural) continue;
            var ownership = resource?["PlayingBindingBelongsToPap"]?.GetValue<bool>() == true;
            matches.Add(new JsonObject
            {
                ["Slot"] = control["Slot"]?.DeepClone(), ["Control"] = control["Control"]?.DeepClone(),
                ["ExactLoadedPapHashMatches"] = sameBuffer && ownership,
                ["LoadedHeaderMatches"] = header is not null ? JsonValue.Create(header.Matches(pap)) : null,
                ["EffectiveResolvedPathMatches"] = selectedPath, ["StructuralBindingMatches"] = structural,
                ["PlayingBindingBelongsToPap"] = ownership, ["MapperId"] = control["MapperId"]?.DeepClone(),
                ["Evidence"] = sameBuffer && ownership ? "Exact loaded PAP buffer hash and verified playing binding ownership"
                    : selectedPath && ownership && header?.Matches(pap) == true ? "Resolved path, parsed header and playing binding match; full motion identity unverified"
                    : "Partial structural/path evidence only; exact animation identity is not proven",
            });
        }
        return new() { ["MatchingControls"] = matches, ["Status"] = controls.Length == 0
            ? "Live playback evidence unavailable. Retest this animation to capture it."
            : matches.Count == 0 ? "No captured playing control matched this asset" : "Captured evidence matched; inspect strength of each match" };
    }

    internal static JsonObject PlaybackHistoryComparison(JsonObject character, DiagnosticPap pap, string gamePath)
    {
        var comparisons = new JsonArray();
        foreach(var sample in (character["TestPlaybackHistory"] as JsonArray ?? []).OfType<JsonObject>().Take(8))
        {
            var comparison = PlaybackComparison(sample,pap,gamePath);
            comparison["CapturedUtc"] = sample["CapturedUtc"]?.DeepClone();
            comparison["ActivePose"] = sample["ActivePose"]?.DeepClone();
            comparison["TestContext"] = sample["TestContext"]?.DeepClone();
            comparisons.Add(comparison);
        }
        return new JsonObject { ["Samples"] = comparisons, ["Status"] = comparisons.Count == 0
            ? "No active-test playback history was recorded. Retest using this diagnostic version."
            : comparisons.OfType<JsonObject>().Any(c=>(c["MatchingControls"] as JsonArray)?.Count>0)
                ? "At least one active-test snapshot has matching evidence; inspect its strength and mapper."
                : "None of the active-test snapshots matched this asset. Do not infer a conversion failure from configured redirects alone." };
    }

    internal static Conversion PlanCandidate(Review current, int optionId, int animationId, Candidate? candidate,
        bool fullFace, CancellationToken token, FacialConversion faces,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sample = null)
    {
        token.ThrowIfCancellationRequested();
        var sandbox = ExpressStore.Copy(current);
        var option = sandbox.Session.Options.Single(o => o.Id == optionId);
        var animation = option.Animations.Single(a => a.Id == animationId);
        animation.DisabledLalafell = null;
        animation.ConversionSkipped = false;
        animation.BoneFilter = null;
        animation.TailMovement = null;
        animation.FaceSources = null;
        animation.CandidateIndex = -1;
        animation.Candidates = candidate is not null ? [ExpressStore.Copy(candidate)] : [];
        animation.LipSyncFullFace = fullFace;
        if (candidate is not null)
            foreach (var key in animation.TargetKeys) ModScanner.Files(sandbox.Session, option).Remove(key);
        var planned = new Conversion(sandbox, new AutomaticConversion(sandbox.Session, token, sample), faces);
        if (!faces.Prepare(planned, option, animation, cycle: true))
            planned.Writer.Prepare(option, animation, sandbox.History.Single(h => h.OptionId == optionId), firstRound: true);
        return planned;
    }

    internal string SaveReport(JsonObject report, string modDirectory, CancellationToken token,
        bool anonymiseNames = false, IEnumerable<string>? optionNames = null)
    {
        token.ThrowIfCancellationRequested();
        if (anonymiseNames) report = AnonymiseNames(report, optionNames);
        Directory.CreateDirectory(Reports);
        var name = $"LalaLabs-diagnostic-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
        var path = Path.Combine(Reports, name);
        var temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                void Write(string entry, string text)
                {
                    token.ThrowIfCancellationRequested();
                    using var writer = new StreamWriter(zip.CreateEntry(entry, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                    writer.Write(Redact(text, modDirectory));
                }
                Write("report.json", report.ToJsonString(JsonData.Options));
                Write("summary.txt", Summarize(report));
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
            return path;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string Summarize(JsonObject report)
    {
        var text = new StringBuilder($"LalaLabs animation diagnostic\nVersion: {report["PluginVersion"]}\nRepair pipeline: {report["RepairPipeline"] ?? "original-v1"}\nMod: {report["Mod"]}\nAnimation: {report["Animation"]}\nOption: {report["Option"]}\nTarget: {report["TargetGender"]}\nProblem: {report["Problem"]}\nUser note: {report["UserNote"]}\n\n");
        if (report["EvidenceKind"]?.GetValue<string>() == "PreparationFailure")
            text.AppendLine("Preparation failure: no playback test was started. Native sampling and conversion replay were not run for this report.\n");
        if (report["Anonymity"] is not null) text.AppendLine("Anonymity: mod and option names redacted.\n");
        foreach (var safety in (report["CrashPrevention"] as JsonArray ?? []).OfType<JsonObject>())
            text.AppendLine($"Safety: {safety["Stage"]} / {safety["Outcome"]} / {safety["Code"]}: {safety["Reason"]}; repair: {safety["Repair"] ?? "none"}; highest bone: {safety["HighestBone"]}; receiving bones: {safety["AvailableBones"]}");
        foreach (var cue in (report["ValidatedFacialCues"] as JsonArray ?? []).OfType<JsonObject>())
            text.AppendLine($"Validated original facial cue: {cue["Motion"]}; {cue["Resources"]?.AsArray().Count ?? 0} face resource variants verified. Playback revalidates the resolved animation and receiving skeleton.");
        foreach (var label in new[] { "CharacterAtFailedTest", "CharacterAtReportGeneration" })
            if (report[label] is JsonObject character)
                text.AppendLine($"{label}: {character["Race"]} / {character["Gender"]} / {character["RenderedModel"]} {character["Unavailable"]}");
        foreach (var asset in (report["Assets"] as JsonArray ?? []).OfType<JsonObject>())
        {
            text.AppendLine($"\n{asset["Role"]}: {asset["GamePath"]}");
            if (asset["PAP"] is JsonObject pap)
            {
                text.AppendLine($"  Model: {pap["DeclaredModel"]}; PAP animations: {pap["PapAnimationCount"]}; hash: {pap["FileHash"]}");
                foreach (var motion in (pap["Motions"] as JsonArray ?? []).OfType<JsonObject>())
                    text.AppendLine($"  Motion {motion["Index"]}: {motion["Codec"]}, {motion["Tracks"]} tracks, {motion["Duration"]} seconds");
            }
            foreach (var field in new[] { "SkeletonEvidence", "Unavailable", "AnalysisUnavailable", "SkeletonUnavailable", "MotionStatus", "MotionUnavailable", "TimelineUnavailable" })
                if (asset[field] is { } value) text.AppendLine($"  {field}: {value}");
            if (asset["ManagedFailureStructure"] is JsonObject failureStructure)
            {
                text.AppendLine($"  Managed failure inspection: {failureStructure["Status"]}; diagnostic recovery: {failureStructure["DiagnosticRecovery"]}");
                if (failureStructure["ParserFailure"] is JsonObject failure)
                    text.AppendLine($"  Parser failure: {failure["Code"]}; stage: {failure["Stage"]}; byte: {failure["ByteOffset"]}; object: {failure["ObjectIndex"]}; field role: {failure["FieldRole"]}");
                foreach (var clip in (failureStructure["Clips"] as JsonArray ?? []).OfType<JsonObject>())
                    text.AppendLine($"  Stored clip {clip["Index"]}: {clip["DeclaredTransformTracks"]} declared tracks, {clip["BindingCount"]} bindings, {clip["StoredTransformCount"]} transforms; {clip["CompleteFrames"]} complete frames; remainder {clip["TransformRemainder"]}; {clip["Status"]}");
            }
            if (asset["CompressedStructure"] is JsonObject structure)
                text.AppendLine($"  Compressed structure: {(structure["Schemas"] as JsonArray)?.Count ?? 0} schemas; {(structure["EmbeddedSkeletons"] as JsonArray)?.Count ?? 0} embedded skeletons; raw motion payload omitted");
            if (asset["CompressedStructureUnavailable"] is { } unavailable) text.AppendLine($"  Compressed structure unavailable: {unavailable}");
            if (asset["GameSkeletonDefinitions"] is JsonObject definitions)
                text.AppendLine($"  Game skeleton definitions: {(definitions["Skeletons"] as JsonArray)?.Count ?? 0} rigs inspected separately");
            if (asset["UnmappedBoneIndices"] is JsonArray unmapped) text.AppendLine($"  Unmapped binding indices: {unmapped.Count}");
            foreach (var motion in (asset["DetailedMotion"] as JsonArray ?? []).OfType<JsonObject>())
                text.AppendLine($"  Detailed motion: {motion["FramesAnalysed"]} frames, {(motion["Tracks"] as JsonArray)?.Count ?? 0} tracks measured");
            foreach (var field in new[] { "PlaybackAtFailedTest", "PlaybackAtReportGeneration" })
                if (asset[field] is JsonObject playback)
                    text.AppendLine($"  {field}: {playback["Status"]}; {(playback["MatchingControls"] as JsonArray)?.Count ?? 0} matching controls");
            if(asset["PlaybackDuringTest"] is JsonObject history)
            {
                text.AppendLine($"  PlaybackDuringTest: {history["Status"]}");
                foreach(var sample in (history["Samples"] as JsonArray ?? []).OfType<JsonObject>())
                    text.AppendLine($"    {sample["CapturedUtc"]}: {sample["Status"]}; pose {sample["ActivePose"]?.ToJsonString()}");
            }
        }
        foreach (var attempt in (report["ConversionAttempts"] as JsonArray ?? []).OfType<JsonObject>())
            text.AppendLine($"\nConversion {attempt["Attempt"]}, source {attempt["SourceRace"]}: {attempt["Status"]} {attempt["BlockReason"]} {attempt["Unavailable"]}");
        text.AppendLine($"\nCoverage: {report["Coverage"]}\nAnalysis time: {report["ElapsedSeconds"]} seconds");
        text.AppendLine("\nDetailed measurements are in report.json. Original mod files, account names and character names are not included. No mod changes or automatic playback were performed.");
        return text.ToString();
    }
}
