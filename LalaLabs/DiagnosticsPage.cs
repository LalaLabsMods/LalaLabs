using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;
using LalaTrainer.Runtime;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly SupportDiagnostics supportDiagnostics;
    private readonly Func<string, byte[]?> diagnosticGameFile;
    private Task<List<SupportFailure>>? diagnosticLoad;
    private bool diagnosticsOpen;
    private List<SupportFailure> diagnosticFailures = [];
    private SupportFailure? diagnosticSelected;
    private string diagnosticMod = "", diagnosticSearch = "", diagnosticNotes = "";
    private string? diagnosticReport;
    private string diagnosticDetail = "";
    private bool diagnosticGenerating;
    private int diagnosticProblem;
    private bool diagnosticAnonymise;
    private (ModEntry Mod, Review Review)? diagnosticPreparationContext;
    private static readonly string[] DiagnosticProblems = ["Incorrect movement / stretching", "Emote does not play", "Lip-sync or facial problem", "Other", "Couldn’t prepare / safety block"];
    private Task diagnosticRecordWrite = Task.CompletedTask;
    private void RequireDiagnosticsCapture()
    {
        if (!playbackSettings.EnableDiagnosticsCapture)
            throw new UserNoticeException("Enable diagnostics capture in Settings before creating reports.");
    }

    private void RecordDiagnosticResult(ModEntry mod, Review current, ReviewTest test, bool worked)
    {
        if (!playbackSettings.EnableDiagnosticsCapture) return;
        var epoch=playback.DiagnosticEpoch;
        var history = worked || !ReferenceEquals(activeReviewTest,test) ? [] : testPlaybackCaptures.ToArray();
        var trace = !worked && ReferenceEquals(activeReviewTest, test) ? playback.PlaybackTraceSnapshot() : null;
        // Conversion edits replace the review; feedback only changes result flags.
        // Take the heavy immutable copy on the serialized evidence worker.
        var ids = test.PlaybackAnimations.Select(a => a.Id).ToArray();
        var capturedRows = worked ? [] : test.PlaybackAnimations.Select(ExpressStore.Copy).ToArray();
        var prior = diagnosticRecordWrite;
        diagnosticRecordWrite = backgroundWork.Start(() => Task.Run(async () =>
        {
            try { await prior.ConfigureAwait(false); } catch (Exception) { }
            try
            {
                if(!playbackSettings.EnableDiagnosticsCapture||epoch!=playback.DiagnosticEpoch)return;
                var frozen = worked ? current : ExpressStore.Copy(current);
                if (!worked)
                {
                    var option = frozen.Session.Options.Single(o => o.Id == test.Option.Id);
                    foreach (var captured in capturedRows)
                    {
                        var index = option.Animations.FindIndex(a => a.Id == captured.Id);
                        if (index >= 0) option.Animations[index] = captured;
                    }
                }
                var snapshot = history.LastOrDefault()?.Complete().DeepClone().AsObject() ?? new JsonObject();
                if (!worked)
                {
                    snapshot["PlaybackTrace"] = trace;
                    snapshot["TestPlaybackHistory"] = new JsonArray(history.Select(h=>(JsonNode)h.Complete()).ToArray());
                    snapshot["TestPlaybackHistoryEvidence"] = history.Length == 0
                        ? "No active-test samples were retained. The test may have ended before capture or was recorded outside the review test workflow."
                        : "Initial and later active-test snapshots, including detected timeline transitions and settled playback. Up to eight retained snapshots from at most twelve captures. A timeline change alone does not prove the selected loop loaded; inspect per-asset comparisons and resource evidence.";
                    SupportDiagnostics.AddResourceRouteEvidence(snapshot,frozen.Session,test.Option.Id);
                }
                foreach (var id in ids)
                {
                    if(!playbackSettings.EnableDiagnosticsCapture||epoch!=playback.DiagnosticEpoch)return;
                    supportDiagnostics.Record(mod, frozen, test.Option.Id, id, snapshot, worked);
                }
            }
            catch (Exception ex) { log.Warning(ex, "LalaLabs could not save diagnostic playback evidence"); }
        }));
    }

    private void OpenDiagnostics(ModEntry? preparationMod = null, Review? preparationReview = null)
    {
        EndTest();
        diagnosticsOpen = true;
        if (!playbackSettings.EnableDiagnosticsCapture) { diagnosticLoad=null;return; }
        diagnosticSelected = null;
        diagnosticSearch = "";
        diagnosticMod = preparationMod?.Directory ?? "";
        diagnosticPreparationContext = preparationMod is not null && preparationReview is not null
            ? (preparationMod, preparationReview) : null;
        if (preparationMod is not null) diagnosticProblem = 4;
        var installed = browser.All.Mods.ToArray();
        var epoch=playback.DiagnosticEpoch;
        diagnosticLoad = backgroundWork.Start(() => Task.Run(async () =>
        {
            await diagnosticRecordWrite.ConfigureAwait(false);
            if(!playbackSettings.EnableDiagnosticsCapture||epoch!=playback.DiagnosticEpoch)return [];
            if (preparationMod is not null && preparationReview is not null)
            {
                return supportDiagnostics.LoadPreparationFailures(preparationMod, preparationReview);
            }
            foreach (var mod in installed)
            {
                if (lifetime.IsCancellationRequested||!playbackSettings.EnableDiagnosticsCapture||epoch!=playback.DiagnosticEpoch) break;
                try
                {
                    if (backups.HasBackup(mod) && backups.LoadReview(mod) is { } saved) supportDiagnostics.ImportSavedFailures(mod, saved);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                { log.Warning(ex, "LalaLabs could not inspect an older diagnostic failure record"); }
            }
            return supportDiagnostics.Load().Where(item => !item.Resolved && !item.Mod.IsMissing()).ToList();
        }));
    }

    private void DrawDiagnostics()
    {
        PadPlan(16);
        var start = ImGui.GetCursorScreenPos();
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##diagnostic-back", new Vector2(22, 26) * Scale); }
        finally { ImGui.PopStyleColor(); }
        DrawGlyph(FontAwesomeIcon.ChevronLeft, start + new Vector2(11, 13) * Scale, Accent);
        if (back) { diagnosticsOpen = false; return; }
        ImGui.SameLine();
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Diagnostics");
        if (!playbackSettings.EnableDiagnosticsCapture)
        {
            PadPlan(14);
            ImGui.TextWrapped("Diagnostics capture is turned off. Enable it in Settings, then reproduce the problem before creating a report.");
            PadPlan(12);
            if (DrawReviewButton("Open Settings",new Vector2(-1,34*Scale))) { diagnosticsOpen=false;helpOpen=false;OpenSettings(); }
            return;
        }
        PadPlan(10);
        ImGui.TextWrapped("Create a technical report for an animation that failed a test or couldn’t be prepared.");
        PadPlan(8);
        using (fonts?.Small.Push())
            ImGui.TextWrapped("Includes detailed motion analysis and your rendered character's skeleton. Original mod files are not included. Reports are saved locally for you to share.");
        PadPlan(12);
        if (diagnosticLoad is { IsCompleted: true } loaded)
        {
            diagnosticLoad = null;
            try { diagnosticFailures = loaded.GetAwaiter().GetResult(); }
            catch (Exception ex) { diagnosticFailures = []; Fail(ex); }
        }
        if (diagnosticLoad is not null || !diagnosticRecordWrite.IsCompleted)
        {
            ImGui.TextColored(Muted, "Loading diagnostic evidence…");
            return;
        }
        if (diagnosticFailures.Count == 0)
        {
            ImGui.TextWrapped("No failed tests or preparation issues recorded yet. For an animation that couldn’t be prepared, open its report option on the review page.");
        }
        else
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##diagnostic-search", "Find a mod", ref diagnosticSearch, 200);
            foreach (var mod in diagnosticFailures.Select(item => item.Mod).DistinctBy(mod => mod.Directory)
                .Where(mod => mod.Name.Contains(diagnosticSearch, StringComparison.OrdinalIgnoreCase)))
            {
                if (DrawReviewButton(FitSingleLine(mod.Name, ImGui.GetContentRegionAvail().X - 20 * Scale) + "##" + mod.Key,
                    new Vector2(-1, 30 * Scale), diagnosticMod == mod.Directory))
                { diagnosticMod = mod.Directory; diagnosticSelected = null; diagnosticReport = null; }
            }
            if (diagnosticMod.Length > 0)
            {
                PadPlan(12);
                ImGui.Checkbox("Anonymise mod and option names", ref diagnosticAnonymise);
                using (fonts?.Small.Push()) ImGui.TextWrapped("Applies to individual and all-blocked reports. Check notes for other identifying details.");
                if (DrawReviewButton("Export all blocked animations", new Vector2(-1, 32 * Scale)))
                    Run(GenerateBlockedDiagnostics);
                PadPlan(10);
                ImGui.TextUnformatted("Choose the animation with the issue");
                foreach (var failure in diagnosticFailures.Where(item => item.Mod.Directory == diagnosticMod))
                {
                    var option = failure.Review.Session.Options.Single(o => o.Id == failure.Option);
                    var animation = option.Animations.Single(a => a.Id == failure.Animation);
                    var label = $"{Label(animation).Name} · {ReviewOptionLabel(option.Label).Name} · {animation.Gender}";
                    if (DrawReviewButton(FitSingleLine(label, ImGui.GetContentRegionAvail().X - 20 * Scale) + "##" + failure.Id,
                        new Vector2(-1, 32 * Scale), diagnosticSelected?.Id == failure.Id))
                    { diagnosticSelected = failure; diagnosticReport = null; }
                    if (ImGui.IsItemHovered()) ShowTooltip(label);
                }
            }
        }
        if (diagnosticSelected is { } chosen)
        {
            PadPlan(12);
            using (fonts?.Small.Push()) ImGui.TextWrapped($"{(chosen.Character["PreparationFailure"]?.GetValue<bool>() == true ? "Preparation issue" : "Failed test")} recorded {chosen.TestedUtc.LocalDateTime:g}. Skipping or reverting does not remove this evidence.");
            ImGui.SetNextItemWidth(-1);
            ImGui.Combo("##diagnostic-problem", ref diagnosticProblem, DiagnosticProblems, DiagnosticProblems.Length);
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextMultiline("##diagnostic-notes", ref diagnosticNotes, 2000, new Vector2(-1, 65 * Scale));
            using (fonts?.Small.Push()) ImGui.TextWrapped("Optional: describe what happened. Your note is included in the report.");
            PadPlan(10);
            if (DrawPlanPrimary("Generate diagnostic report")) Run(() => GenerateDiagnostics(chosen));
        }
        if (diagnosticReport is not null)
        {
            PadPlan(10);
            ImGui.TextColored(Accent, "Report saved. Nothing was uploaded.");
            if (DrawReviewButton("Open report folder", new Vector2(-1, 32 * Scale))) OpenDiagnosticFolder();
        }
        PadPlan(12);
        if (DrawCenteredLink("Refresh diagnostic issues", FontAwesomeIcon.Sync))
            OpenDiagnostics(diagnosticPreparationContext?.Mod, diagnosticPreparationContext?.Review);
    }

    private void OpenDiagnosticFolder() => Run(() =>
    {
        Directory.CreateDirectory(supportDiagnostics.Reports);
        Process.Start(new ProcessStartInfo(supportDiagnostics.Reports) { UseShellExecute = true });
    });

    private void GenerateDiagnostics(SupportFailure selectedFailure)
    {
        RequireDiagnosticsCapture();
        if (!diagnosticFailures.Any(item => item.Id == selectedFailure.Id && !item.Resolved))
            throw new UserNoticeException("This animation is no longer eligible. Refresh the failed tests.");
        var diagnosticOption = selectedFailure.Review.Session.Options.Single(o => o.Id == selectedFailure.Option);
        var diagnosticAnimation = diagnosticOption.Animations.Single(a => a.Id == selectedFailure.Animation);
        var character = playback.CaptureDiagnostic(selectedFailure.Mod, selectedFailure.Review.Session, diagnosticOption,
            PosePlaybackSelection.RelatedAnimations(diagnosticOption, diagnosticAnimation)
                .Concat(SupportDiagnostics.FacialPlaybackEvidence(diagnosticOption,diagnosticAnimation)).Distinct().ToArray(), includeSourceSkeletons: true);
        var token = OperationToken;
        var problem = DiagnosticProblems[diagnosticProblem];
        var notes = diagnosticNotes;
        var anonymise = diagnosticAnonymise;
        var optionNames = selectedFailure.Review.Session.Options.Select(o => o.Label).ToArray();
        var animationName = Label(selectedFailure.Review.Session.Options.Single(o => o.Id == selectedFailure.Option)
            .Animations.Single(a => a.Id == selectedFailure.Animation)).Name;
        helpOpen = false;
        settingsOpen = false;
        diagnosticGenerating = true;
        screen = Screen.Analyse;
        StartStage("Creating diagnostic report…", .1f, RunDisk(() =>
        {
            try
            {
                if (!supportDiagnostics.Load().Any(item => item.Id == selectedFailure.Id && !item.Resolved))
                    throw new UserNoticeException("This animation is no longer eligible. Refresh the failed tests.");
                var report = BuildDiagnosticReport(selectedFailure, character.Complete(), animationName, problem, notes, token);
                return supportDiagnostics.SaveReport(report, selectedFailure.Mod.Directory, token, anonymise, optionNames);
            }
            finally { diagnosticGenerating = false; }
        }), path =>
        {
            diagnosticReport = path;
            helpOpen = diagnosticsOpen = true;
            screen = Screen.Welcome;
            Notify("Diagnostic report saved locally.", FontAwesomeIcon.CheckCircle);
        }, Screen.Welcome);
    }

    private JsonObject BuildDiagnosticReport(SupportFailure failure, JsonObject character, string animationName, string problem, string notes, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var current = ExpressStore.Copy(failure.Review);
        var option = current.Session.Options.Single(o => o.Id == failure.Option);
        var animation = option.Animations.Single(a => a.Id == failure.Animation);
        var preparationFailure = failure.Character["PreparationFailure"]?.GetValue<bool>() == true;
        var assets = new JsonArray();
        var attempts = new JsonArray();
        var analysedAssets = new Dictionary<string, JsonObject>();
        var retargetedAssets = new Dictionary<string, byte[]?>();
        byte[]? RetargetForReport(byte[] bytes, DiagnosticPap info, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var hash = ModScanner.Hash(bytes);
            if (!retargetedAssets.TryGetValue(hash, out var output))
            {
                output = RetargetPredictivePap(bytes, info, cancellation);
                retargetedAssets.Add(hash, output);
            }
            // Each independent planner owns its output, even when different race
            // aliases point to the same compressed source.
            return output?.ToArray();
        }
        void Inspect(byte[] bytes, string key, AnimationCase selectedAnimation, JsonObject entry)
        {
            token.ThrowIfCancellationRequested();
            var hash = ModScanner.Hash(bytes);
            var converted = selectedAnimation.PapTrials?.Any(trial => trial.PreparedHash == hash
                && trial.Method is "RetargetBody" or "RetargetCompressed" or "RetargetUncompressed" or "RetargetNofflebones" or "BodyNormalisation") == true;
            var cacheKey = hash + ":" + Regex.Match(key, @"(?i)/animation/(?<part>[af]\d{4})/").Groups["part"].Value + ":" + converted;
            if (!analysedAssets.TryGetValue(cacheKey, out var analysis))
            {
                analysis = new();
                SupportDiagnostics.KeepPartialAssetEvidence(analysis,
                    () => AnalyseDiagnosticAsset(bytes, key, selectedAnimation, character, analysis, token, sampleMotion: !preparationFailure));
                analysedAssets[cacheKey] = analysis;
            }
            foreach (var field in analysis) entry[field.Key] = field.Value?.DeepClone();
        }
        var report = new JsonObject
        {
            ["RepairPipeline"] = "original-v1",
            ["EvidenceKind"] = preparationFailure ? "PreparationFailure" : "FailedPlaybackTest",
            ["PlaybackTestStarted"] = preparationFailure ? JsonValue.Create(false) : null,
            ["PreparationRecordedUtc"] = preparationFailure ? failure.TestedUtc.ToString("O") : null,
            ["CrashPrevention"] = JsonSerializer.SerializeToNode(animation.CrashPrevention, JsonData.Options),
            ["PlaybackPreventedBySafetyChecks"] = animation.SafetyBlocked || animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true
                || animation.CrashPrevention.LastOrDefault()?.Outcome == "Blocked",
            ["CrashPreventionBlockReason"] = animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true ? animation.Status : null,
            ["AutomaticSafetyRepairs"] = JsonSerializer.SerializeToNode(animation.CrashPrevention.Where(e => e.Repair is not null), JsonData.Options),
            ["ValidatedFacialCues"] = JsonSerializer.SerializeToNode(animation.ValidatedFacialCues, JsonData.Options),
            ["CrashPreventionPolicy"] = "Managed validation before native sampling, installation and test playback. Repairs must pass revalidation; a passed check is not a guarantee against all native crashes.",
            ["RepairPipelineScope"] = "Active conversion engine. Previously prepared files remain unchanged until restored and reconverted.",
            ["SchemaVersion"] = 3, ["PluginVersion"] = typeof(Plugin).Assembly.GetName().Version?.ToString(),
            ["GeneratedUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["TestedUtc"] = preparationFailure ? null : failure.TestedUtc.ToString("O"),
            ["Mod"] = failure.Mod.Name, ["Animation"] = animationName, ["Option"] = option.Label,
            ["TargetGender"] = animation.Gender.ToString(), ["Targets"] = JsonSerializer.SerializeToNode(animation.TargetKeys),
            ["GenderSettings"] = JsonSerializer.SerializeToNode(current.Session.GenderSettings, JsonData.Options),
            ["Problem"] = problem, ["UserNote"] = notes, ["CharacterAtFailedTest"] = failure.Character.DeepClone(),
            ["CharacterAtReportGeneration"] = character.DeepClone(), ["Assets"] = assets, ["ConversionAttempts"] = attempts,
            ["PreviousTrials"] = JsonSerializer.SerializeToNode(animation.PapTrials, JsonData.Options),
            ["PriorStatus"] = animation.Status, ["PriorBlockReason"] = animation.BlockReason,
            ["LipSync"] = animation.IsLipSync, ["BoneFilter"] = JsonSerializer.SerializeToNode(animation.BoneFilter?.Bones),
            ["ResidentLipSync"] = animation.ResidentLipClip is null ? null : new JsonObject
            {
                ["Motion"] = animation.ResidentLipClip,
                ["UncompressedSource"] = animation.ResidentLipUncompressed,
                ["MouthOnly"] = animation.MouthOnlyLipSync,
                ["PrivateLibrary"] = animation.TargetKeys.Count==0 ? null : Path.GetFileNameWithoutExtension(animation.TargetKeys[0]),
                ["BodyTargets"] = JsonSerializer.SerializeToNode(animation.LipSyncBodyTargets),
                ["PreparedSourceGamePaths"] = JsonSerializer.SerializeToNode(animation.FaceSources?.Select(s=>s.GamePath).Distinct().ToArray()),
                ["MouthOpening"] = animation.LipSyncMouthOpening,
                ["ConversionType"] = animation.LipSyncConversionType,
                ["ResumeAfterChat"] = animation.LipSyncResumeAfterChat,
                ["NaturalMouthOpening"] = animation.NaturalMouthOpening,
                ["OuterLipFollow"] = animation.LipSyncOuterLipFollow,
            },
            ["Expression"] = animation.AttachedExpressionName,
        };
        var files = ModScanner.Files(current.Session, option);
        var facialEvidence=SupportDiagnostics.FacialPlaybackEvidence(option,animation);
        var residentEvidence=SupportDiagnostics.ResidentPlaybackEvidence(option,animation)
            .Concat(facialEvidence).Distinct().ToArray();
        var relatedAnimations = PosePlaybackSelection.RelatedAnimations(option, animation).Concat(residentEvidence).Distinct().ToArray();
        var selectedKeys=animation.TargetKeys.ToHashSet(StringComparer.Ordinal);
        var companionKeys = PosePlaybackSelection.CompanionKeys(option, animation)
            .Concat(residentEvidence.SelectMany(a=>a.TargetKeys).Where(k=>!selectedKeys.Contains(k))).Distinct(StringComparer.Ordinal).ToArray();
        var companionOwners = companionKeys.ToDictionary(key => key, key => relatedAnimations.FirstOrDefault(a =>
            a.TargetKeys.Any(target => ModScanner.Normalize(target) == key)) ?? animation, StringComparer.Ordinal);
        report["PlaybackCompanions"] = new JsonArray(companionKeys.Select(key => (JsonNode)new JsonObject
        {
            ["GamePath"] = key, ["AnimationId"] = companionOwners[key].Id,
            ["HasModMapping"] = files[key] is not null,
            ["ExpectedPreparedHash"] = companionOwners[key].PreparedTargetHashes?.GetValueOrDefault(key),
            ["PreviousTrials"] = JsonSerializer.SerializeToNode(companionOwners[key].PapTrials, JsonData.Options),
            ["Evidence"] = "Related pose start/loop, resident lip/body, or same-expression face-variant mapping. Include the actual rendered face variant; inspect runtime comparisons to establish playback."
        }).ToArray());
        var inputs = new List<(string Role, string Key, string Path)>();
        foreach (var candidate in animation.Candidates)
        foreach (var key in candidate.SourceKeys)
            if ((candidate.SourceFiles?.GetValueOrDefault(key) ?? files[key]?.GetValue<string>()) is { } path)
                inputs.Add(("Original conversion candidate", key, path));
        foreach (var source in animation.FaceSources ?? []) inputs.Add(("Original facial source", source.GamePath, source.LocalPath));
        foreach(var related in facialEvidence.Where(a=>a!=animation))
        {
            foreach(var candidate in related.Candidates)
            foreach(var key in candidate.SourceKeys)
                if((candidate.SourceFiles?.GetValueOrDefault(key) ?? files[key]?.GetValue<string>()) is {} path)
                    inputs.Add(("Companion original facial source",key,path));
            foreach(var source in related.FaceSources ?? []) inputs.Add(("Companion original facial source",source.GamePath,source.LocalPath));
        }
        foreach (var key in animation.TargetKeys)
            if (files[key]?.GetValue<string>() is { } path) inputs.Add((preparationFailure ? "Configured target at preparation failure" : "Failed converted output", key, path));
        foreach (var key in companionKeys)
            if (files[key]?.GetValue<string>() is { } path) inputs.Add(("Companion prepared output", key, path));
        var originals = backups.OriginalRedirects(failure.Mod, current).GetValueOrDefault(option.Id);
        if (originals is not null)
            foreach (var key in animation.TargetKeys)
                if (originals.TryGetValue(key, out var path)) inputs.Add(("Original authored target", key, path));
        if (originals is not null)
            foreach (var key in companionKeys)
                if (originals.TryGetValue(key, out var path)) inputs.Add(("Original companion target", key, path));
        // Prefer the output role when a race alias and selected output share a file.
        var unique = inputs.OrderBy(input => input.Role is "Failed converted output" or "Companion prepared output" ? 0 : 1)
            .DistinctBy(input => (input.Key, input.Path)).ToArray();
        for (var index = 0; index < unique.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var input = unique[index];
            Volatile.Write(ref diagnosticDetail, $"Analysing animation file {index + 1} of {unique.Length}…");
            var entry = new JsonObject { ["Role"] = input.Role, ["GamePath"] = input.Key };
            var owner = companionOwners.GetValueOrDefault(input.Key) ?? animation;
            entry["AnimationId"] = owner.Id;
            assets.Add(entry);
            var assetWatch = Stopwatch.StartNew();
            try
            {
                var path = SampleCollector.ResolveLocalPap(current.Session.Directory, input.Path);
                using var stream = File.OpenRead(path);
                if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("PAP exceeds the 32 MiB diagnostic safety limit.");
                var bytes = new byte[checked((int)stream.Length)];
                stream.ReadExactly(bytes);
                entry["MatchesFailedPreparedHash"] = owner.PreparedTargetHashes?.TryGetValue(input.Key, out var expected) == true
                    ? JsonValue.Create(ModScanner.Hash(bytes) == expected) : null;
                Inspect(bytes, input.Key, owner, entry);
                var pap = PapInspector.InspectDiagnostic(bytes, 8_000_000, allowPredictivePadding: true);
                entry["PlaybackAtFailedTest"] = SupportDiagnostics.PlaybackComparison(failure.Character, pap, input.Key);
                entry["PlaybackDuringTest"] = SupportDiagnostics.PlaybackHistoryComparison(failure.Character, pap, input.Key);
                entry["PlaybackAtReportGeneration"] = SupportDiagnostics.PlaybackComparison(character, pap, input.Key);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { entry["Unavailable"] = SupportDiagnostics.Redact(ex.Message, failure.Mod.Directory); entry["ExceptionType"] = ex.GetType().Name; }
            finally { entry["ElapsedSeconds"] = assetWatch.Elapsed.TotalSeconds; }
        }
        // Run the real planner on clones. Writer.Write/backup Prepare/playback are never called.
        var candidates = animation.Candidates.Select(candidate => (Candidate: (Candidate?)candidate, FullFace: false)).ToList();
        if (candidates.Count == 0) candidates.Add((null, false));
        if (animation.IsLipSync) candidates.AddRange(candidates.ToArray().Select(candidate => (candidate.Candidate, true)));
        // Preparation reports inspect the rejected input without retrying native
        // conversion or sampling the unsafe asset merely to export evidence.
        var count = preparationFailure ? 0 : Math.Min(32, candidates.Count);
        if (preparationFailure) report["ConversionReplayUnavailable"] = "Preparation failure: saved validation events retained; native sampling and conversion replay were not run.";
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref diagnosticDetail, $"Checking conversion alternative {index + 1} of {count}…");
            try
            {
                var faces = facialConversion.ForPreparation(token);
                var planned = SupportDiagnostics.PlanCandidate(current, option.Id, animation.Id, candidates[index].Candidate,
                    candidates[index].FullFace, token, faces, RetargetForReport);
                var sandbox = planned.Review;
                var testOption = sandbox.Session.Options.Single(o => o.Id == option.Id);
                var result = planned.Review.Session.Options.Single(o => o.Id == option.Id).Animations.Single(a => a.Id == animation.Id);
                attempts.Add(new JsonObject { ["Attempt"] = index + 1, ["Status"] = result.Status, ["BlockReason"] = result.BlockReason,
                    ["SourceRace"] = candidates[index].Candidate?.Race, ["FullFace"] = candidates[index].FullFace,
                    ["Trials"] = JsonSerializer.SerializeToNode(result.PapTrials, JsonData.Options), ["StagedBytes"] = planned.Writer.StagedBytes });
                foreach (var key in result.TargetKeys)
                    if (ModScanner.Files(sandbox.Session, testOption)[key]?.GetValue<string>() is { } preparedPath)
                    {
                        var entry = new JsonObject { ["Role"] = $"In-memory conversion attempt {index + 1}", ["GamePath"] = key };
                        assets.Add(entry);
                        Inspect(planned.Writer.ReadPreparedAsset(preparedPath), key, result, entry);
                    }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { attempts.Add(new JsonObject { ["Attempt"] = index + 1, ["Unavailable"] = SupportDiagnostics.Redact(ex.Message, failure.Mod.Directory) }); }
        }
        report["Coverage"] = preparationFailure
            ? "Preparation failure: readable candidates and configured targets are inspected using managed parsers. Includes binding indices, compressed structure, reference skeletons, saved validation events and available uncompressed motion. ManagedFailureStructure separately measures declared/stored track dimensions and complete stored frames without assuming a rig or accepting the animation. A malformed binding-name placeholder is diagnostic-only; schema strings remain strict. Compressed motion was not sampled natively and conversion was not replayed. No animation was loaded for playback or written to the mod. Some repairs may require additional evidence; this report does not prove a safe fix."
            : "Every readable source/output is inspected. All decoded frames contribute to motion ranges; at most nine representative transforms per track are exported. Native sampling only runs for validated supported layouts. Unknown formats are reported, never forced into a guessed skeleton. Up to 32 independent source conversion attempts run in memory using the real conversion checks; no output files are written to the mod. These checks do not prove in-game playback will work.";
        report["ConversionAttemptsOmittedByLimit"] = preparationFailure ? 0 : candidates.Count - count;
        if (preparationFailure) report["ConversionAttemptsSkippedForPreparationReport"] = candidates.Count;
        report["ElapsedSeconds"] = watch.Elapsed.TotalSeconds;
        return report;
    }

    private void AnalyseDiagnosticAsset(byte[] bytes, string key, AnimationCase animation, JsonObject character, JsonObject entry, CancellationToken token,
        bool sampleMotion = true)
    {
        var info = PapInspector.InspectDiagnostic(bytes, 8_000_000, allowPredictivePadding: true);
        entry["PAP"] = JsonSerializer.SerializeToNode(info, JsonData.Options);
        if (!sampleMotion || info.Motions.Count == 0 || info.Motions.Any(m => m.TrackToBone.Length != m.Tracks))
            entry["ManagedFailureStructure"] = PapInspector.PreparationStructureEvidence(bytes, token);
        if(animation.ResidentLipClip is not null)
        {
            try
            {
                entry["ResidentLipClipCandidates"]=JsonSerializer.SerializeToNode(PapInspector.ResidentLipClips(bytes));
                // A resident facial library is not a body schedule. Do not let
                // its independent timelines prevent exporting the source rig.
                if(key.Contains("/animation/a",StringComparison.Ordinal))
                    entry["ScheduledLipClips"]=JsonSerializer.SerializeToNode(PapInspector.ScheduledLipClips(bytes));
                if(key.Contains("/resident/face.pap",StringComparison.Ordinal)
                    && info.Motions.Any(m=>m.Codec=="hkaInterleavedUncompressedAnimation" && m.Tracks==22 && m.Duration>=10))
                {
                    var model=info.DeclaredModel.ToLowerInvariant();
                    var legacy=model switch{"c0101"=>"f0206","c0701"=>"f0203","c0801"=>"f0204",_=>null};
                    if(legacy is not null)
                    {
                        var path=$"chara/human/{model}/skeleton/face/{legacy}/skl_{model}{legacy}.sklb";
                        var reference=diagnosticGameFile(path) ?? throw new InvalidDataException("Legacy mouth reference unavailable.");
                        var legacyRig=PapInspector.ReadFaceRig(reference);
                        entry["LegacyMouthSourceReference"]=new JsonObject{["GamePath"]=path,["Hash"]=ModScanner.Hash(reference),
                            ["Rig"]=JsonSerializer.SerializeToNode(legacyRig),["Scope"]="Retained legacy source rig used for mouth transfer; not the receiving modern face."};
                        entry["LegacyMouthMotion"]=JsonSerializer.SerializeToNode(PapInspector.AnalyseUncompressed(bytes,legacyRig.Names,token));
                    }
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex) when(ex is not OutOfMemoryException){entry["ResidentLipEvidenceUnavailable"]=ex.Message;}
        }
        entry["BodyProfileChecks"] = JsonSerializer.SerializeToNode(PapInspector.Inspect(bytes), JsonData.Options);
        entry["Length"] = bytes.Length;
        entry["ContainsLipSyncTimeline"] = PapInspector.IsLipSyncClip(bytes);
        if (PapInspector.IsC1401Predictive(info))
        {
            try
            {
                var clip = PapInspector.PrepareC1401Predictive(bytes, token);
                entry["C1401BodyRepair"] = new JsonObject { ["PreflightAccepted"] = true, ["Frames"] = clip.Frames,
                    ["ReferenceBones"] = 105, ["RetainedBoneIndices"] = "1..104",
                    ["Evidence"] = "Report-verified neutral primary game hierarchy and stored offsets; all animated bones map to the known body hierarchy" };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { entry["C1401BodyRepair"] = new JsonObject { ["PreflightAccepted"] = false, ["Reason"] = ex.Message }; }
        }
        if (PapInspector.IsCommonBodyPredictive(info))
        {
            try
            {
                var common = PapInspector.PrepareCommonBodyPredictive(bytes, token);
                entry[info.DeclaredModel + "CommonBodyRepair"] = new JsonObject { ["PreflightAccepted"] = true, ["Frames"] = common.Frames,
                    ["DecodedStorageBones"] = common.EncodedBones, ["RetainedBoneIndices"] = "1..99", ["OmittedExtensionTracks"] = 67,
                    ["Evidence"] = "Verified source common hierarchy and stored offsets; extension slots are decoder storage only and cannot enter repaired output" };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { entry[info.DeclaredModel + "CommonBodyRepair"] = new JsonObject { ["PreflightAccepted"] = false, ["Reason"] = ex.Message }; }
        }
        if (info.DeclaredModel is "C0801" or "C0101" or "C0601" or "C0901" && info.Motions.Any(m => m.Codec == "hkaQuantizedAnimation"))
            entry["NofflebonesConversion"] = JsonSerializer.SerializeToNode(PapInspector.NofflebonesConversionEvidence(bytes, token));
        if (PapInspector.IsNofflebonesPredictive(info))
        {
            try
            {
                var clip = PapInspector.PrepareNofflebonesPredictive(bytes, token);
                entry["NofflebonesConversion"] = new JsonObject { ["PreflightAccepted"] = true, ["Frames"] = clip.Frames,
                    ["SourceModel"] = clip.Model, ["SourceReferenceBones"] = 449,
                    ["SamplingStorageBones"] = clip.SamplingBones,
                    ["Decoder"] = "Validated predictive sampling with the reviewed Nofflebones source rig" };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { entry["NofflebonesConversion"] = new JsonObject { ["PreflightAccepted"] = false, ["Reason"] = ex.Message }; }
        }
        if (info.Motions.Any(m => m.Codec != "hkaInterleavedUncompressedAnimation"))
        {
            try { entry["CompressedStructure"] = PapInspector.CompressedDiagnosticStructure(bytes, info, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { entry["CompressedStructureUnavailable"] = ex.Message; }
        }
        if (info.Motions.Count == 1 && info.Motions[0].Codec == "hkaPredictiveCompressedAnimation")
        {
            try { entry["PredictiveReferenceEvidence"] = PapInspector.PredictiveReferenceEvidence(bytes, info, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { entry["PredictiveReferenceEvidenceUnavailable"] = ex.Message; }
        }
        try
        {
            entry["LinkedVfx"] = JsonSerializer.SerializeToNode(PapInspector.VfxReferences(bytes).Paths);
            entry["Timelines"] = JsonSerializer.SerializeToNode(PapInspector.SupportTimeline(bytes));
            entry["AnimationInfoEntries"] = PapInspector.SupportPapEntries(bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { entry["TimelineUnavailable"] = ex.Message; }
        YasMotionTransfer.FaceRig? rig = null;
        byte[]? skeleton = null;
        try
        {
            var part = Regex.Match(key, @"(?i)/animation/(?<part>[af]\d{4})/").Groups["part"].Value;
            if (part.Length == 0) throw new InvalidDataException("Unknown animation skeleton path.");
            var face = part.StartsWith('f');
            var model = info.DeclaredModel.ToLowerInvariant();
            var code = face ? part : "b0001";
            var gamePath = $"chara/human/{model}/skeleton/{(face ? "face" : "base")}/{code}/skl_{model}{code}.sklb";
            skeleton = diagnosticGameFile(gamePath);
            if (skeleton is not null)
            {
                try { entry["GameSkeletonDefinitions"] = PapInspector.DiagnosticSkeletonDefinitions(skeleton, token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { entry["GameSkeletonDefinitionsUnavailable"] = ex.Message; }
                if (!face && entry["PredictiveReferenceEvidence"] is JsonObject predictiveEvidence)
                {
                    try
                    {
                        var primary = PapInspector.ReadPrimaryBodyRig(skeleton);
                        PapInspector.AddPredictiveReferenceComparison(predictiveEvidence, info.DeclaredModel,
                            "Declared-model primary game skeleton", primary.Rest);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { entry["PredictiveGameReferenceUnavailable"] = ex.Message; }
                }
            }
            var converted = !face && animation.PapTrials?.Any(trial => trial.PreparedHash == info.FileHash
                && trial.Method is "RetargetBody" or "RetargetCompressed" or "RetargetUncompressed" or "RetargetNofflebones" or "BodyNormalisation") == true;
            var compactEditingReference = !face && PapInspector.IsCompactBodyEditing(info);
            var compactC0201Reference = !face && PapInspector.IsCompactC0201Predictive(info);
            var c1401Reference = !face && PapInspector.IsC1401Predictive(info);
            if (compactEditingReference)
            {
                _ = PapInspector.PrepareCompactBodyEditing(bytes, token);
                skeleton = PapInspector.ReadCompactBodySamplingSkeleton(info.DeclaredModel);
            }
            if (compactC0201Reference)
            {
                _ = PapInspector.PrepareCompactC0201(bytes, token);
                skeleton = PapInspector.ReadCompactBodySamplingSkeleton("C0201");
            }
            if (c1401Reference)
            {
                _ = PapInspector.PrepareC1401Predictive(bytes, token);
                skeleton = PapInspector.ReadC1401SamplingSkeleton(token);
            }
            var retainedCompactEditing = !face && info.Motions.Count == 1 && info.DeclaredModel is ("C0101" or "C0801")
                && info.Motions.SingleOrDefault()?.Codec == "hkaInterleavedUncompressedAnimation"
                && animation.PapTrials?.Any(t => t.PreparedHash == info.FileHash && t.PreparedModel == info.DeclaredModel
                    && t.DetectedProfile == $"Compact{info.DeclaredModel}Editing") == true;
            var uncompressedCompactEditing = !face && (retainedCompactEditing || PapInspector.IsCompactC0801UncompressedEditing(info));
            if (uncompressedCompactEditing && !retainedCompactEditing) PapInspector.ValidateCompactC0801UncompressedEditing(bytes, token);
            var bodyReference = !face && AutomaticConversion.CompressedRetargetModels.Contains(info.DeclaredModel);
            var quantizedBodyReference = !converted && !face && info.DeclaredModel is ("C0601" or "C0901")
                && entry["NofflebonesConversion"]?["PreflightAccepted"]?.GetValue<bool>() == true;
            var noffleReference = !converted && !face && !quantizedBodyReference && entry["NofflebonesConversion"]?["PreflightAccepted"]?.GetValue<bool>() == true;
            var genericNativeBody=!converted&&!face&&PapInspector.IsGenericNativeElezenBody(info);
            // Use exactly the pinned source passed to conversion's native sampler, including
            // its extension bones. The game's base skeleton can have only 106 bones.
            if (bodyReference) skeleton = PapSampling.ReadBodySkeleton(info.DeclaredModel);
            if (noffleReference) skeleton = PapInspector.ReadNofflebonesSamplingSkeleton(info.DeclaredModel,
                PapInspector.PrepareNofflebonesPredictive(bytes, token).SamplingBones, token);
            var sharedBody = quantizedBodyReference ? PapInspector.QuantizedBodySourceReference(info.DeclaredModel) : null;
            rig = compactEditingReference || uncompressedCompactEditing ? PapInspector.CompactBodyEditingRig(info.DeclaredModel)
                : compactC0201Reference || c1401Reference ? PapInspector.ReadPrimaryBodyRig(skeleton!)
                : sharedBody is not null ? new($"verified-{info.DeclaredModel}-body-only", sharedBody.Names, sharedBody.Parents, sharedBody.Rest)
                : converted ? YasMotionTransfer.ConvertedBodyRig() : bodyReference || noffleReference
                ? PapInspector.ReadPrimaryBodyRig(skeleton ?? throw new InvalidDataException("Reference skeleton unavailable."))
                : genericNativeBody ? PapInspector.ReadEditingRig(skeleton ?? throw new InvalidDataException("Reference skeleton unavailable."),info.Motions[0].Binding,info.DeclaredModel)
                : PapInspector.ReadBoneFilterRig(skeleton ?? throw new InvalidDataException("Reference skeleton unavailable."));
            entry["ReferenceSkeleton"] = JsonSerializer.SerializeToNode(rig);
            entry["SkeletonEvidence"] = compactEditingReference ? $"Verified 167-bone {info.DeclaredModel} editing reference; validated compact or reported sparse spline layout, without proportion retargeting"
                : compactC0201Reference ? "Pinned full C0201 source reference; compact predictive schema, binding and stored body proportions validated before sampling"
                : c1401Reference ? "Verified 105-bone C1401 primary game reference; all animated bone identities and hierarchy verified, stored body offsets validated before sampling"
                : uncompressedCompactEditing ? $"Verified 167-bone {info.DeclaredModel} editing reference; complete validated uncompressed layout or hash-bound saved edit, without proportion retargeting"
                : converted ? "Confirmed conversion method uses embedded C0101 reference"
                : quantizedBodyReference ? $"Reviewed {info.DeclaredModel} shared body reference; only indices below 154 are accepted, no Nofflebones helper reference is inferred"
                : noffleReference ? "Reviewed 449-bone Nofflebones source reference matching the PAP's declared model; only its encoded bone range is animated"
                : bodyReference ? "Pinned primary 167-bone source reference used by body conversion; custom source compatibility still requires playback testing"
                : genericNativeBody ? "Declared-model container's uniquely active native body rig; conversion separately requires exact native motion identity before sampling"
                : "Inferred from PAP model and game path; custom skeleton compatibility is not proven";
            var actual = ((character["Skeletons"] as JsonArray) ?? []).OfType<JsonObject>()
                .SelectMany(partial => (partial["Names"] as JsonArray ?? []).Select(name => name?.GetValue<string>() ?? "")).ToHashSet();
            if (actual.Count > 0)
                entry["ReferenceBonesMissingFromCurrentCharacter"] = JsonSerializer.SerializeToNode(rig.Names.Where(name => !actual.Contains(name)).ToArray());
            else entry["CharacterComparisonUnavailable"] = "No validated current character skeleton was captured; missing bones cannot be inferred.";
            entry["UnmappedBoneIndices"] = JsonSerializer.SerializeToNode(info.Motions.SelectMany(m => m.TrackToBone).Where(bone => bone < 0 || bone >= rig.Names.Length).Distinct().ToArray());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { entry["SkeletonUnavailable"] = ex.Message; }
        token.ThrowIfCancellationRequested();
        var motion = new JsonArray();
        entry["DetailedMotion"] = motion;
        if (info.Motions.Count == 1 && info.Motions[0].Codec == "hkaSplineCompressedAnimation")
        {
            try { entry["SplineStructure"] = JsonSerializer.SerializeToNode(PapInspector.SplineBodyDiagnosticSummary(bytes, info,
                PapInspector.IsGenericNativeElezenBody(info)?rig?.Names.Length:null)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { entry["SplineStructureUnavailable"] = ex.Message; }
        }
        try
        {
            foreach (var decoded in PapInspector.AnalyseUncompressed(bytes, rig?.Names ?? [], token)) motion.Add(JsonSerializer.SerializeToNode(decoded));
            if (!sampleMotion)
            {
                entry["NativeSamplingSkipped"] = "Preparation failure: managed structure and uncompressed motion evidence only. The rejected animation was not loaded or sampled natively.";
                return;
            }
            if (info.Motions.Any(m => m.Codec != "hkaInterleavedUncompressedAnimation"))
            {
                if (PapInspector.IsC1401Predictive(info) && rig?.Names.Length == 105 && skeleton is not null)
                {
                    var clip = PapInspector.PrepareC1401Predictive(bytes, token);
                    var samplingInfo = PapInspector.InspectDiagnostic(clip.Source, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
                    var samples = SamplePersistentRig(clip.Source, samplingInfo, skeleton, clip.Frames, rig, token);
                    entry["SamplingValidation"] = "C1401 predictive schema, bindings and stored offsets validated against the full 105-bone source reference";
                    motion.Add(JsonSerializer.SerializeToNode(PapInspector.AnalyseSamples(0, samples.Poses, samples.Bones, rig.Names, token)));
                    entry["MotionStatus"] = "Confirmed decoded C1401 predictive motion measurements";
                    return;
                }
                if ((PapInspector.IsCompactBodyEditing(info) || PapInspector.IsCompactC0201Predictive(info))
                    && rig?.Names.Length == 167 && skeleton is not null)
                {
                    var clip = PapInspector.IsCompactC0201Predictive(info) ? PapInspector.PrepareCompactC0201(bytes, token)
                        : PapInspector.PrepareCompactBodyEditing(bytes, token);
                    var samplingInfo = PapInspector.InspectDiagnostic(clip.Source, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
                    var compactSamples = SamplePersistentRig(clip.Source, samplingInfo, skeleton, clip.Frames, rig, token);
                    entry["SamplingValidation"] = "Compact predictive or sparse spline schema, bindings and encoded data validated against the full editing reference";
                    motion.Add(JsonSerializer.SerializeToNode(PapInspector.AnalyseSamples(0, compactSamples.Poses, compactSamples.Bones, rig.Names, token)));
                    entry["MotionStatus"] = "Confirmed decoded full-reference editing motion measurements";
                    return;
                }
                if (PapInspector.IsNofflebonesPredictive(info) && rig?.Names.Length is 449 or 450 && skeleton is not null)
                {
                    var clip = PapInspector.PrepareNofflebonesPredictive(bytes, token);
                    var samplingInfo = PapInspector.InspectDiagnostic(clip.Source, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
                    var noffleSamples = SamplePersistentRig(clip.Source, samplingInfo, skeleton, clip.Frames, rig, token);
                    entry["SamplingValidation"] = "Predictive Nofflebones schema and sample tables validated against the reviewed source rig";
                    motion.Add(JsonSerializer.SerializeToNode(PapInspector.AnalyseSamples(0, noffleSamples.Poses, noffleSamples.Bones, rig.Names, token)));
                    entry["MotionStatus"] = "Confirmed decoded predictive Nofflebones motion measurements";
                    return;
                }
                if (rig is null || skeleton is null || rig.Names.Length is < 2 or > 512
                    || info.ModelType != 0 || info.Variant != 0 || info.PapAnimationCount != 1
                    || info.Motions.SingleOrDefault() is not { Codec: "hkaPredictiveCompressedAnimation" or "hkaSplineCompressedAnimation", Blend: 0 })
                    throw new InvalidDataException("Compressed sampling unavailable for this layout. Metadata and binding evidence are retained.");
                var spline = info.Motions.Single().Codec == "hkaSplineCompressedAnimation";
                var frames = spline ? PapInspector.SplineBodyFrameCount(bytes, info, token)
                    : PapInspector.PredictiveDiagnosticFrameCount(bytes, info, rig.Names.Length);
                entry["SamplingValidation"] = spline ? $"Validated spline body schema, bindings and encoded blocks; {frames} frames"
                    : PapInspector.PredictiveDiagnosticSummary(bytes, info);
                var sampled = SamplePersistentRig(bytes, info, skeleton, frames, rig, token);
                motion.Add(JsonSerializer.SerializeToNode(PapInspector.AnalyseSamples(0, sampled.Poses, sampled.Bones, rig.Names, token)));
            }
            entry["MotionStatus"] = motion.Count > 0 ? "Confirmed decoded motion measurements" : "No supported motion decoded";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { entry["MotionUnavailable"] = ex.Message; }
    }
}
