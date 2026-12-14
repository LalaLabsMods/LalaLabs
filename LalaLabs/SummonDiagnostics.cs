using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal enum SummonDiagnosticKind { Skeleton, Animation, Model }
internal enum SummonTestResult { NotTested, Worked, Incorrect }

// This exporter constructs permitted numeric fields explicitly. Reviews, paths,
// filenames, names, exception messages and source hashes are never serialized.
internal static class SummonDiagnostics
{
    internal static JsonObject Create(Review review, SummonTestResult[] feedback, CancellationToken token,
        Func<byte[], byte[], CancellationToken, byte[]>? decodePredictive = null, string? selectedCaller = null)
    {
        if (!SummonConversion.HasDetected(review)) throw new UserNoticeException("No summon was detected.");
        if (feedback.Length != 3 || feedback.Any(f => !Enum.IsDefined(f))) throw new ArgumentException("Invalid test results.");
        var capture = SummonConversion.CaptureDiagnosticInputs(review, token);
        var inputs = capture.Inputs;
        var state = review.Summons!;
        var result = new JsonObject
        {
            ["SchemaVersion"] = 9, ["PluginVersion"] = typeof(SummonDiagnostics).Assembly.GetName().Version?.ToString(),
            ["Detected"] = true, ["AdjustmentAttempted"] = state.Attempted, ["UnsupportedCount"] = state.Unsupported,
            ["AdjustmentState"] = new JsonObject { ["Sizing"] = state.Sizing, ["Position"] = state.Position, ["Position2"] = state.Position2 },
            ["AdjustmentValues"] = new JsonObject { ["SizePercent"] = state.SizePercent,
                ["OffsetX"] = state.OffsetX, ["OffsetY"] = state.OffsetY, ["OffsetZ"] = state.OffsetZ },
            ["TesterResults"] = new JsonObject { ["Sizing"] = feedback[0].ToString(), ["Position"] = feedback[1].ToString(), ["Position2"] = feedback[2].ToString() },
        };
        // Local keys/model numbers only drive associations. Never serialize them,
        // hash them, or derive exported identifiers from their contents.
        string Id(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12];
        var groupIds = inputs.Select(i=>i.Group).Concat(capture.Links.Where(l=>l.Group>=0).Select(l=>l.Group))
            .Distinct().ToDictionary(g=>g,_=>Id("summon"));
        var spawnIds = capture.Links.Select(l=>l.Reference).Distinct().ToDictionary(r=>r,_=>Id("spawn"));
        var bodyIds = capture.Links.Select(l=>(l.Reference.Model,l.Reference.Body)).Distinct().ToDictionary(r=>r,_=>Id("body"));
        var variantIds = capture.Links.Select(l=>l.Reference).Distinct().ToDictionary(r=>r,_=>Id("variant"));
        var spawns = new JsonArray(); result["SpawnReferences"] = spawns;
        foreach (var reference in spawnIds.Keys)
        {
            var group = capture.Links.First(l=>l.Reference==reference).Group;
            spawns.Add(new JsonObject { ["Id"]=spawnIds[reference], ["SummonGroupId"]=groupIds.GetValueOrDefault(group),
                ["BodyId"]=bodyIds[(reference.Model,reference.Body)], ["VariantId"]=variantIds[reference],
                ["ResourceAssociation"]="ModelGroupOnly", ["GroupOmittedByLimit"]=group<0 });
        }
        var animationLinks = new JsonArray(); result["AnimationLinks"] = animationLinks;
        foreach (var caller in capture.Links.GroupBy(l=>l.CallerKey))
            animationLinks.Add(new JsonObject { ["Id"]=Id("animation"), ["Kind"]=caller.First().Kind,
                ["Selected"]=caller.Key==selectedCaller, ["ReadStatus"]="Read",
                ["SpawnIds"]=new JsonArray(caller.Select(l=>spawnIds[l.Reference]).Distinct().Select(s=>(JsonNode?)JsonValue.Create(s)).ToArray()) });
        if (selectedCaller is not null && !capture.Links.Any(l=>l.CallerKey==selectedCaller))
            animationLinks.Add(new JsonObject { ["Id"]=Id("animation"), ["Selected"]=true,
                ["ReadStatus"]=capture.UnreadableCallers.Contains(selectedCaller) ? "Unreadable" : "NoDirectSpawnReference",
                ["SpawnIds"]=new JsonArray() });
        result["AnimationLinkCoverage"]=new JsonObject { ["Scope"]="Direct PAP and emote timeline references across mod options; indirect links are not inferred",
            ["SelectedAnimationProvided"]=selectedCaller is not null, ["UnreadableTimelineCount"]=capture.UnreadableCallers.Length,
            ["ResourceGrouping"]="Groups collect resources for one model; body/variant references stay separate but exact per-variant resource ownership is not inferred" };
        var groups = new JsonArray(); result["Summons"] = groups;
        foreach (var groupId in groupIds.Keys)
        {
            token.ThrowIfCancellationRequested();
            var group = inputs.Where(i=>i.Group==groupId).ToArray();
            var row = new JsonObject { ["Id"] = groupIds[groupId] }; groups.Add(row);
            var resources = new JsonArray(); row["Resources"] = resources;
            var skeletons = group.Where(i => i.Kind == SummonDiagnosticKind.Skeleton && i.Original is not null).ToArray();
            var ids = new PapInspector.SummonBoneIds(); YasMotionTransfer.FaceRig? rig = null;
            if (skeletons.Length == 1)
            {
                row["Skeleton"] = PapInspector.SummonSkeletonEvidence(skeletons[0].Original!, ids, token);
                try
                {
                    rig = PapInspector.ReadSummonRig(skeletons[0].Original!);
                    row["RootDetection"] = rig.Parents.Count(p => p == -1) > 1 ? "MultipleRoots"
                        : rig.Names.Contains("n_root") ? "NamedRoot" : "HierarchyRoot";
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { }
            }
            row["SkeletonAssociation"] = skeletons.Length == 1 ? "SingleLocalSkeleton" : skeletons.Length == 0 ? "LocalSkeletonUnavailable" : "AmbiguousLocalSkeletons";
            foreach (var input in group)
            {
                token.ThrowIfCancellationRequested();
                var resource = new JsonObject { ["Id"] = "resource-" + Guid.NewGuid().ToString("N")[..12], ["Kind"] = input.Kind.ToString(),
                    ["ReadStatus"] = input.ReadStatus };
                resources.Add(resource);
                if (input.Original is null) continue;
                var localIds = skeletons.Length == 1 ? ids : new PapInspector.SummonBoneIds();
                var clipIds = new Dictionary<int, string>();
                JsonObject Evidence(byte[] bytes) => input.Kind switch
                {
                    SummonDiagnosticKind.Skeleton => PapInspector.SummonSkeletonEvidence(bytes, localIds, token),
                    SummonDiagnosticKind.Animation => PapInspector.SummonAnimationEvidence(bytes, localIds, skeletons.Length == 1, token, clipIds),
                    _ => PapInspector.SummonModelEvidence(bytes, localIds, token),
                };
                resource["Original"] = Evidence(input.Original);
                if (input.Kind == SummonDiagnosticKind.Animation
                    && resource["Original"]!["Clips"] is JsonArray originalClips
                    && originalClips.Any(c => c?["Encoding"]?.GetValue<string>() == "Predictive"))
                    resource["PredictiveDecode"] = SummonPredictiveDiagnostics.Inspect(input.Original,
                        skeletons.Length == 1 ? skeletons[0].Original : null, rig, localIds, clipIds, token, decodePredictive);
                if (input.Adjusted is { } adjusted)
                {
                    resource["Adjusted"] = Evidence(adjusted);
                    resource["ByteCountChanged"] = adjusted.Length != input.Original.Length;
                    resource["ContentChanged"] = !adjusted.AsSpan().SequenceEqual(input.Original);
                }
                // Match locally by content; export only permitted categories and counts, never hashes or names.
                var safetyHashes = new[] { ModScanner.Hash(input.Original), input.Adjusted is null ? "" : ModScanner.Hash(input.Adjusted) }.ToHashSet();
                resource["CrashPrevention"] = new JsonArray(AnimationSafetyLog.Snapshot()
                    .Where(e => safetyHashes.Contains(e.InputHash) || e.OutputHash is not null && safetyHashes.Contains(e.OutputHash))
                    .Select(e => (JsonNode)new JsonObject { ["Stage"] = e.Stage, ["Outcome"] = e.Outcome,
                        ["Code"] = e.Code, ["HighestBoneIndex"] = e.HighestBone, ["AvailableBoneCount"] = e.AvailableBones,
                        ["Repair"] = e.Repair }).ToArray());
                var checks = new JsonObject(); resource["CompatibilityChecks"] = checks;
                var failures = new JsonObject(); resource["CompatibilityFailures"] = failures;
                void Check(string method, Action operation)
                {
                    token.ThrowIfCancellationRequested();
                    try { operation(); checks[method] = "Supported"; }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    {
                        checks[method] = FailureCode(ex);
                        failures[method] = PapInspector.SummonFailureEvidence(ex, "AdjustmentValidation");
                    }
                }
                if (input.Kind == SummonDiagnosticKind.Skeleton)
                    Check("Sizing", () => PapInspector.ResizeSummonSkeleton(input.Original, token));
                else if (rig is null) checks["Status"] = "ReferenceSkeletonUnavailableOrAmbiguous";
                else if (input.Kind == SummonDiagnosticKind.Model)
                    Check("Sizing", () => SummonModelResize.Resize(input.Original, rig, token));
                else
                {
                    var repairs = new JsonObject(); resource["CompatibilityRepairs"] = repairs;
                    void CheckAnimation(string method, bool size, bool position, bool position2)
                    {
                        Check(method, () =>
                        {
                            var repaired = new JsonArray();
                            _ = PapInspector.AdjustSummon(input.Original, rig, size, position, token, position2,
                                bone => repaired.Add(localIds.Index(bone)));
                            if (repaired.Count > 0) repairs[method] = new JsonObject
                            { ["Method"] = "InvalidLeafTrackReferencePose", ["Bones"] = repaired };
                        });
                    }
                    CheckAnimation("Sizing", true, false, false);
                    CheckAnimation("Position", false, true, false);
                    CheckAnimation("Position2", false, false, true);
                    if (decodePredictive is not null && resource["PredictiveDecode"] is JsonObject decodedReport
                        && decodedReport["DecodedAdjustmentChecks"] is JsonObject decodedChecks)
                    {
                        var fallbacks = new JsonObject(); resource["CompatibilityFallbacks"] = fallbacks;
                        foreach (var method in new[] { "Sizing", "Position", "Position2" })
                            if (decodedChecks[method]?.GetValue<string>() == "Supported")
                            {
                                checks[method] = "Supported"; failures.Remove(method);
                                fallbacks[method] = "ValidatedPredictiveDecode";
                            }
                    }
                }
            }
        }
        result["ResourceCount"] = inputs.Length;
        if (inputs.Length == 0) result["Coverage"] = "DetectedButNoLocalResourcesFound";
        else result["Coverage"] = inputs.Any(i => i.ReadStatus == "ReportResourceLimit") ? "ResourceLimitReached" : "LocalResourcesInspected";
        return result;
    }

    private static string FailureCode(Exception ex)
    {
        // Messages are inspected locally only; neither messages nor types/stacks
        // from external data are copied into the shareable document.
        var message = ex.Message;
        if (message.Contains("root", StringComparison.OrdinalIgnoreCase)) return "UnsupportedRootHierarchy";
        if (message.Contains("spline", StringComparison.OrdinalIgnoreCase)) return "UnsupportedSplineLayout";
        if (message.Contains("vertex", StringComparison.OrdinalIgnoreCase)) return "UnsupportedVertexLayout";
        if (message.Contains("LOD", StringComparison.OrdinalIgnoreCase)) return "UnsupportedLodLayout";
        if (message.Contains("size limit", StringComparison.OrdinalIgnoreCase)) return "AdjustmentSizeLimit";
        if (message.Contains("skeleton", StringComparison.OrdinalIgnoreCase)) return "SkeletonCompatibilityFailed";
        return "UnsupportedResourceLayout";
    }

    internal static string Generate(string directory, Review review, SummonTestResult[] feedback, CancellationToken token,
        Func<byte[], byte[], CancellationToken, byte[]>? decodePredictive = null, string? selectedCaller = null)
    {
        var report = Create(review, feedback, token, decodePredictive, selectedCaller);
        var json = JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { WriteIndented = true });
        if (json.Length > 24 * 1024 * 1024) throw new UserNoticeException("The report exceeds its size limit.");
        token.ThrowIfCancellationRequested(); Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, $"LalaLabs-summons-{Guid.NewGuid():N}.zip");
        var temporary = target + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (var entry = zip.CreateEntry("report.json", CompressionLevel.Optimal).Open()) entry.Write(json);
                using var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open(), Encoding.UTF8);
                writer.Write("Schema 9: AnimationLinks connects anonymous caller IDs to SpawnReferences and Summons group IDs. Selected marks the timeline chosen locally by the tester. BodyId and VariantId distinguish spawn references without revealing original identifiers. ResourceAssociation is ModelGroupOnly: resources in a model group are not claimed to belong exclusively to one body or variant. NoDirectSpawnReference is not proof that an animation has no summon; indirect references are not inferred. Unreadable and limit counts indicate incomplete coverage. All identifiers are regenerated for each report.\n\n");
                writer.Write("LalaLabs summons technical report\n\nContains anonymous resource and bone IDs, skeleton hierarchy, numeric model/animation data, compatibility checks and tester results.\nSchema 8 explicitly supports predictive class versions 0 and 1 without relabelling them. SchemaInspectionComplete and Differences collect all required class/version/parent/field/tuple mismatches in one audit, even after a version mismatch. Only approved role labels and numeric context are included; source class/field names remain excluded. This rebuilds isolated predictive clips using an owned schema after validating required source classes, versions, parent types, field types and tuple sizes. Unrelated type-table ordering is ignored; unknown layouts are rejected with approved role labels and numeric expected/actual details. Clip indices and IDs now follow the container binding references, not object declaration order, so per-clip failures correlate with the correct motion. This records per-clip predictive decoding, isolation and whole-file rebuild validation for mixed multi-clip PAPs. PredictiveClips lists anonymous clip IDs and preflight/decode results; RebuildFailure identifies assembly failures separately from successfully decoded clips. The original clip order, info entries and complete timelines are preserved, with non-predictive motion payloads verified unchanged before adjustment. This includes validated predictive decoding using the game decoder and the local reference skeleton, after validating a known predictive schema. PredictiveDecode reports preflight/native/rebuild failures with safe codes, or decoded finite motion summaries and separate DecodedAdjustmentChecks. Native sampling remains on the game framework thread in small batches and can be cancelled. CompatibilityFallbacks identifies adjustment methods supported through validated predictive decoding. Report generation only tests in memory and never applies changes. No decoded PAP is included or written to the mod. Earlier fields include fixed failure stages/codes, numeric parser context and report-only recovery of fixed-width transform arrays containing non-finite values. NonFiniteTransforms counts NaN and positive/negative infinity across all stored frames, with at most 64 examples per clip. Frame, track and component indices are zero-based. Component order is position XYZW, rotation XYZW, scale XYZW; position W and scale W are classified as layout padding, without asserting that the game ignores them. Nearby summaries cover finite values on the same track/component within two frames, excluding the affected frame. Non-finite entries in transform samples are JSON null; component minima/maxima cover finite values only. Diagnostic recovery never implies compatibility or modifies an asset. CompatibilityRepairs identifies adjustments that succeed only after replacing a wholly non-finite leaf track with its validated skeleton reference pose; bone identifiers remain anonymous. Partially invalid tracks, roots and parent bones are not eligible. ByteOffset is relative to the embedded container; ContainerOffset locates it within the resource. FieldIndex counts present top-level fields, not a named schema identifier. Negative indices mean unavailable. A failure marks incomplete inspection, not proof that the original mod is broken.\nNo original assets, mod names, paths, filenames, bone names, source hashes or raw logs are included.\nIDs apply only within this report. Unsupported data is recorded as incomplete coverage, never inferred as supported.\nCompressed clips may have metadata coverage only. Unusual numeric structures can still be recognisable to someone familiar with the mod.\n");
            }
            token.ThrowIfCancellationRequested(); File.Move(temporary, target); return target;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
