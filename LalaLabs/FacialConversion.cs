using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class FacialConversion(Func<string, byte[]?> readGameFile, CancellationToken token = default,
    Func<byte[], DiagnosticPap, byte[], CancellationToken, (object?[] Poses, int[] Bones)>? sampleFace = null,
    FacePreparationCache? preparationCache = null)
{
    private CancellationToken PreparationToken=>token;
    internal Func<string, byte[]?> NativeGameFile => readGameFile;
    internal FacialConversion ForPreparation(CancellationToken operationToken) => new(readGameFile, operationToken, sampleFace, new());
    internal void ClearPreparationCache() => preparationCache?.Clear();
    internal static void RouteLipTracks(Conversion conversion, AnimationCase? only = null,CancellationToken? cancellation=null)
    {
        try { RouteLipTracksCore(conversion, only,cancellation??conversion.Faces?.PreparationToken??default); }
        catch (InvalidDataException ex) when (ex.Message == PapInspector.LipChatRecoveryScheduleNotice)
        { throw new UserNoticeException(ex.Message + " Your previous version is unchanged."); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException or InvalidCastException)
        { throw new UserNoticeException("Lip-sync playback could not be prepared: " + ex.Message + " Your previous version is unchanged."); }
    }
    private static void RouteLipTracksCore(Conversion conversion, AnimationCase? only,CancellationToken operationToken)
    {
        var review = conversion.Review;
        operationToken.ThrowIfCancellationRequested();
        foreach (var (option, animation) in review.Rows.Where(row => (only is null || ReferenceEquals(row.Animation, only))
            && !row.Animation.SafetyBlocked && row.Animation.IsLipSync && row.Animation.Awaiting
            && row.Animation.PapTrials?.Any(trial => trial.Method is "LipSyncMouthOnly" or "LipSyncFullFace") == true))
        {
            operationToken.ThrowIfCancellationRequested();
            var files = ModScanner.Files(review.Session, option);
            var library = Path.GetFileNameWithoutExtension(animation.TargetKeys[0]);
            var residentSchedule=animation.ResidentLipUncompressed ? ResidentBodyTemplate(conversion,option,animation,operationToken) : null;
            // Routing is independent of track filtering: Full Face retains its eyes/brows/cheeks
            // while using the same independently playing lip category as Mouth Only.
            var replacements = new Dictionary<string, byte[]>();
            var faceChanged = false;
            PapInspector.LipSegments? segmentPlan = null;
            foreach (var key in animation.TargetKeys)
            {
                operationToken.ThrowIfCancellationRequested();
                var original = conversion.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                var routed = animation.LipSyncResumeAfterChat && PapInspector.HasSegmentedLipIdentity(original)
                    || animation.ResidentLipUncompressed && PapInspector.InspectDiagnostic(original).PapAnimationCount>1
                    ? original : PapInspector.RouteLipTrack(original, library, facial: true, originalMotion: animation.ResidentLipClip);
                if (animation.LipSyncResumeAfterChat)
                {
                    var segmented = PapInspector.SegmentLipFace(routed, operationToken);
                    if (segmentPlan is not null && segmentPlan != segmented.Plan)
                        throw new InvalidDataException("The facial variants have different lip-sync timings.");
                    segmentPlan = segmented.Plan; routed = segmented.Bytes;
                }
                replacements[ModScanner.Normalize(key)] = routed;
                faceChanged |= !original.AsSpan().SequenceEqual(routed);
            }
            if (faceChanged) conversion.Writer.PrepareAssets(option, animation, review.History.Single(h => h.OptionId == option.Id),
                replacements, "LipTrackRouting", preserveBody: true);
            foreach (var (bodyOption, body) in review.Rows.Where(row => !row.Animation.SafetyBlocked && ExpressionConversion.IsBody(row.Animation)
                && !ExpressionConversion.ReplacesLipSync(row.Animation)
                && (row.Animation.Gender == LalafellGender.Shared || row.Animation.Gender == animation.Gender)
                && (row.Animation.Awaiting || animation.ResidentLipClip is not null && ReviewTest.HasPlaybackMapping(row.Animation))
                && row.Animation.TargetKeys.Any(key => animation.LipSyncBodyTargets?.Contains(key) == true)
                // Ear/no-ear song options carry their own body and face. Do not rewrite a sibling's dance
                // when switching this option, while still supporting a separate shared body settings group.
                && (row.Option.Id == option.Id || !row.Option.Animations.Any(face => face.IsLipSync
                    && Path.GetFileNameWithoutExtension(face.TargetKeys[0]) == library))))
            {
                var bodyFiles = ModScanner.Files(review.Session, bodyOption);
                var filteredBody = body.BoneFilter is { Outputs.Count: > 0 } filter
                    && filter.Outputs.All(p => bodyFiles[p.Key]?.GetValue<string>() == p.Value);
                var bodyReplacements = new Dictionary<string, byte[]>();
                var changed = false;
                foreach (var key in body.TargetKeys)
                {
                    operationToken.ThrowIfCancellationRequested();
                    var original = conversion.Writer.ReadPreparedAsset(bodyFiles[key]!.GetValue<string>());
                    if (bodyOption.Animations.Any(a => a.ManualVocalTiming is not null && !a.ConversionSkipped
                        && a.LipSyncBodyTargets?.Contains(key) == true)
                        && !PapInspector.BodyLipLibraryMatches(PapInspector.ManualLipBodySource(original), library))
                        continue; // A previous lip option must not overwrite a newly created connection.
                    var routed = residentSchedule is not null
                        ? PapInspector.RouteUncompressedResidentBody(original,residentSchedule,animation.ResidentLipClip!,library,operationToken)
                        : PapInspector.RouteLipTrack(original, library, facial: false, originalMotion: animation.ResidentLipClip);
                    routed = PapInspector.ScheduleLipSegments(routed, library, segmentPlan, operationToken);
                    bodyReplacements[ModScanner.Normalize(key)] = routed;
                    changed |= !original.AsSpan().SequenceEqual(routed);
                }
                if (changed)
                {
                    conversion.Writer.PrepareAssets(bodyOption, body, review.History.Single(h => h.OptionId == bodyOption.Id),
                        bodyReplacements, "LipTrackRouting", preserveBody: true);
                    if (filteredBody && animation.ManualVocalTiming is not null) ManualLipConversion.RebaseFilteredBody(conversion, bodyOption, body, operationToken);
                }
            }
        }
    }

    [GeneratedRegex(@"^chara/human/(?<race>c\d{4})/animation/(?<face>f\d{4})/nonresident/(?<clip>[^/]+)\.pap$", RegexOptions.CultureInvariant)]
    private static partial Regex FacePath();

    internal static bool IsFace(AnimationCase animation) => animation.TargetKeys.Count > 0
        && animation.TargetKeys.All(key => FacePath().IsMatch(ModScanner.Normalize(key)));

    internal static ushort? FaceSkeletonId(string path)
    {
        var match = Regex.Match(ModScanner.Normalize(path), @"^chara/human/c\d{4}/skeleton/face/f(?<id>\d{4})/skl_c\d{4}f\k<id>\.sklb$", RegexOptions.CultureInvariant);
        return match.Success && ushort.TryParse(match.Groups["id"].Value, out var id) && id > 0 ? id : null;
    }

    internal static Dictionary<string, string> PlaybackTargets(Dictionary<string, string> expected, ushort faceSkeletonId,
        LalafellGender? gender = null)
    {
        var face = $"f{faceSkeletonId:D4}";
        var targets = expected.Where(pair =>
        {
            var match = FacePath().Match(ModScanner.Normalize(pair.Key));
            return !match.Success || match.Groups["face"].Value == face
                && (gender is null || gender == LalafellGender.Shared || match.Groups["race"].Value == LalafellVersions.Race(gender.Value));
        }).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0)
            throw new UserNoticeException("This option has no facial animation for your current face.");
        return targets;
    }

    internal static bool CanCycle(AnimationCase animation) => IsFace(animation)
        && (animation.IsLipSync || animation.FaceVanillaAvailable != false) && !animation.FaceRetargetUnavailable
        && (animation.IsLipSync || NextExpressionMethod(animation) is not null);

    internal static int? NextExpressionMethod(AnimationCase animation)
    {
        if(animation.ExistingTrial) return 0;
        var count=animation.FaceAdjustmentCount;
        if(count==0) return animation.FaceUsesVanilla && (animation.FaceSources is {Count:>0} || animation.Candidates.Count>0) ? 0 : null;
        for(var method=0;method<count;method++)
            if(!animation.FailedFaceMethods.Contains(method)
                && (animation.FaceUsesVanilla || method!=animation.FaceAdjustment)) return method;
        return null;
    }

    public void CheckVanillaTargets(Review review)
    {
        FindResidentLipSyncs(review);
        var available = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, animation) in review.Rows.Where(row => IsFace(row.Animation)))
        {
            animation.FaceVanillaAvailable = animation.TargetKeys.All(key =>
            {
                token.ThrowIfCancellationRequested();
                if (!available.TryGetValue(key, out var found))
                    available[key] = found = readGameFile(ModScanner.Normalize(key)) is { Length: > 0 and <= 8 * 1024 * 1024 };
                return found;
            });
        }
        FindLipSyncs(review);
        FindLegacyStandaloneLipSyncs(review);
        RemoveUnavailableLipTargets(review);
    }

    private void FindLipSyncs(Review review)
    {
        // Songs may replace a vanilla expression library (for example happysmile).
        // Its name being available in game does not make the authored performance
        // a short vanilla expression. Require the body link and long-clip evidence.
        var custom = review.Rows.Where(row => IsFace(row.Animation)
            && row.Animation.ResidentLipClip is null).ToArray();
        if (custom.Length == 0) return;
        var clips = custom.Select(row => Path.GetFileNameWithoutExtension(row.Animation.TargetKeys[0])).Distinct().ToArray();
        var links = clips.ToDictionary(clip => clip, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var timelines = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var header = new byte[26];
        foreach (var (option, body) in review.Rows.Where(row => ExpressionConversion.IsBody(row.Animation)))
        {
            token.ThrowIfCancellationRequested();
            var files = ModScanner.Files(review.Session, option);
            foreach (var key in body.TargetKeys.Concat(body.Candidates.SelectMany(candidate => candidate.SourceKeys)))
            {
                if (files[key]?.GetValue<string>() is not { } relative) continue;
                try
                {
                    var path = SampleCollector.ResolveLocalPap(review.Session.Directory, relative);
                    if (!timelines.TryGetValue(path, out var timeline))
                    {
                        using var stream = File.OpenRead(path);
                        stream.ReadExactly(header);
                        if (!header.AsSpan(0, 4).SequenceEqual("pap "u8)) continue;
                        var start = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(22));
                        if (start < 26 || start > stream.Length || stream.Length - start > 2 * 1024 * 1024) continue;
                        stream.Position = start;
                        timeline = new byte[checked((int)(stream.Length - start))];
                        stream.ReadExactly(timeline);
                        timelines[path] = timeline;
                    }
                    foreach (var clip in clips)
                        if (timeline.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes($"cfxf_{clip}\0")) >= 0)
                            links[clip].UnionWith(body.TargetKeys);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { }
            }
        }
        var motionChecks = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, animation) in custom)
        {
            // Authored rows have an explicit body connection and marker source.
            // Their scheduler may contain only cfxl names after replacement;
            // legacy cfxf string discovery must not reclassify them as expressions.
            if (animation.ManualVocalTiming is not null) continue;
            var linked = links[Path.GetFileNameWithoutExtension(animation.TargetKeys[0])];
            animation.IsLipSync = linked.Count > 0 && animation.Candidates.SelectMany(candidate => candidate.SourceKeys)
                .Concat(animation.TargetKeys).Distinct(StringComparer.OrdinalIgnoreCase).Any(key =>
            {
                token.ThrowIfCancellationRequested();
                if (ModScanner.Files(review.Session, option)[key]?.GetValue<string>() is not { } relative) return false;
                try
                {
                    var path = SampleCollector.ResolveLocalPap(review.Session.Directory, relative);
                    if (motionChecks.TryGetValue(path, out var found)) return found;
                    if (new FileInfo(path).Length > PapInspector.LipSyncByteLimit) return motionChecks[path] = false;
                    var content = File.ReadAllBytes(path);
                    // A saved recovery library contains many short clips instead
                    // of one long song; retain detection only for our known layout
                    // with retained original sources, never adopt it as a source.
                    return motionChecks[path] = PapInspector.IsLipSyncClip(content)
                        || animation.ManualVocalTiming is not null && PapInspector.HasSegmentedLipIdentity(content)
                        || animation.LipSyncResumeAfterChat && animation.FaceSources is { Count: > 0 }
                            && PapInspector.HasSegmentedLipIdentity(content);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { return false; }
            });
            animation.LipSyncBodyTargets = linked.Order(StringComparer.Ordinal).ToList();
            if (animation.IsLipSync && animation.HadExistingLala && animation.FaceSources is null)
            {
                // Preserve authored Lalafell files before any expression or tuning changes.
                // Never adopt a previously generated output as an original source.
                var originals = animation.TargetKeys.Where(key => ModScanner.Files(review.Session, option)[key] is not null)
                    .Select(key => new FaceRetargetSource(ModScanner.Normalize(key), ModScanner.Normalize(key),
                        ModScanner.Files(review.Session, option)[key]!.GetValue<string>())).ToList();
                if (originals.Count == animation.TargetKeys.Count && originals.All(source =>
                    !ModScanner.Normalize(source.LocalPath).StartsWith("lalatrainer-all-mods/", StringComparison.Ordinal)))
                    animation.FaceSources = originals;
            }
        }
    }

    public bool Prepare(Conversion conversion, TestOption option, AnimationCase animation, bool cycle = false, bool vanilla = false)
    {
        token.ThrowIfCancellationRequested();
        if (animation.SafetyBlocked || animation.ConversionSkipped) return true;
        if (!IsFace(animation)) return false;
        if (animation.IsLipSync && (cycle || vanilla))
        {
            // Saved reviews can predate target filtering. Recheck on an explicit
            // mode change too, without touching original mod files or redirects.
            RemoveUnavailableLipTargets(option.Animations);
            if (animation.ConversionSkipped) return true;
        }
        if (!LalafellVersions.Enabled(conversion.Review.Session, animation)) return true;
        animation.LastPreparationVersion = AutomaticConversion.PreparationVersion;
        if (!cycle && !vanilla && animation.IsLipSync && !animation.HadExistingLala && !ReviewTest.HasPlaybackMapping(animation))
        {
            animation.LipSyncDeferred = true;
            animation.Awaiting = false;
            animation.Status = animation.MouthOnlyLipSync ? "Choose Mouth Only to prepare this lip sync."
                : "Choose Full Face or Mouth Only to prepare lip sync.";
            animation.BlockReason = null;
            return true;
        }
        var session = conversion.Review.Session;
        var history = conversion.Review.History.Single(item => item.OptionId == option.Id);
        var files = ModScanner.Files(session, option);
        if (!cycle && !vanilla && animation.HadExistingLala) return false;
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<FaceRetargetSource>();
        var shapeAvailable = true;
        var legacyWorryPrepared = false;
        if(cycle && !animation.IsLipSync && animation.Feedback==AnimationFeedback.Failed
            && !animation.ExistingTrial && !animation.FaceUsesVanilla && animation.FaceAdjustmentCount>0
            && !animation.FailedFaceMethods.Contains(animation.FaceAdjustment))
            animation.FailedFaceMethods.Add(animation.FaceAdjustment);
        var nextMethod=!animation.IsLipSync && cycle && !vanilla ? NextExpressionMethod(animation) : 0;
        if(nextMethod is null)
        {
            animation.AlternativesExhausted=true;
            animation.Status="No alternative facial adjustments remain.";
            return true;
        }
        var method=vanilla ? animation.FaceAdjustment : nextMethod.Value;
        try
        {
            if (animation.IsLipSync)
            {
                LipSyncAdjustment.From(animation).Validate();
                if (animation.LipSyncConversionType is not (1 or 2)) throw new InvalidDataException("Unknown lip-sync conversion type.");
            }
            var residentSchedule=animation.ResidentLipUncompressed ? ResidentBodyTemplate(conversion,option,animation,token) : null;
            foreach (var key in animation.TargetKeys)
            {
                token.ThrowIfCancellationRequested();
                var target = ModScanner.Normalize(key);
                var match = FacePath().Match(target);
                var face = match.Groups["face"].Value;
                if (vanilla)
                {
                    replacements[target] = GameFile(target);
                    continue;
                }
                // Reject an unavailable target face before repeatedly opening and
                // inspecting every source candidate for it.
                var targetRace = animation.ManualVocalTiming is not null ? match.Groups["race"].Value : LalafellVersions.Race(animation.Gender);
                var targetRig = PapInspector.ReadFaceRig(GameFile($"chara/human/{targetRace}/skeleton/face/{face}/skl_{targetRace}{face}.sklb"));

                if (animation.ManualVocalTiming is { } authored)
                {
                    if (animation.LipSyncFullFace || animation.LipSyncConversionType != 2)
                        throw new UserNoticeException("Created lip sync uses Natural mouth-only movements.");
                    var timing = new VocalTiming { Duration = authored.Duration, Opening = animation.NaturalMouthOpening,
                        OffsetSeconds = authored.OffsetSeconds, Markers = [..authored.Markers] };
                    replacements[target] = PapInspector.CreateManualLip(
                        GameFile($"chara/human/{targetRace}/animation/{face}/nonresident/happysmile.pap"),
                        targetRig, targetRace, face, match.Groups["clip"].Value, timing, token);
                    continue;
                }

                var priorSource = animation.FaceSources?.SingleOrDefault(source => ModScanner.Normalize(source.Target) == target);
                var library = match.Groups["clip"].Value;
                var residentSources = !animation.MouthOnlyLipSync ? [] : option.Animations
                    .Where(a => animation.ResidentLipClip is not null ? a.ResidentLipClip == animation.ResidentLipClip
                        : a.LegacyLipSync && a.Gender == animation.Gender && a.TargetKeys.Any(k => Path.GetFileNameWithoutExtension(k) == library))
                    .SelectMany(a => a.Candidates).SelectMany(c => c.SourceKeys).Distinct().ToArray();
                var reviewedWorry = !animation.IsLipSync && match.Groups["clip"].Value=="worry";
                var candidates = priorSource is not null && !reviewedWorry ? [priorSource] : animation.Candidates.SelectMany(candidate => candidate.SourceKeys)
                    .Where(source => (animation.ResidentLipClip is null ? LalafellVersions.Target(source, animation.Gender)
                        : ResidentTarget(source, library, animation.Gender)) == target)
                    // Mouth-only transfer may use another face variant of this same
                    // performance when a particular old face rig is unsupported.
                    .Concat(residentSources).Distinct()
                    .Select(source => new FaceRetargetSource(target, ModScanner.Normalize(source), animation.Candidates.Select(candidate => candidate.SourceFiles?.GetValueOrDefault(source)).FirstOrDefault(path => path is not null) ?? files[source]?.GetValue<string>() ?? ""))
                    .ToArray();
                if(reviewedWorry && priorSource is not null) candidates=new[]{priorSource}.Concat(candidates).Distinct().ToArray();
                Exception? failure = null;
                // A generic conversion of the first unsupported old face can
                // succeed structurally while binding the wrong facial controls.
                // Prefer a positively recognised repair from this expression.
                var sourcePasses=reviewedWorry
                    ? candidates.Select(s=>(Source:s,ReviewedOnly:true)).Concat(candidates.Select(s=>(Source:s,ReviewedOnly:false)))
                    : candidates.Select(s=>(Source:s,ReviewedOnly:false));
                foreach (var (source, reviewedOnly) in sourcePasses)
                {
                    try
                    {
                        var path = SampleCollector.ResolveLocalPap(session.Directory, source.LocalPath);
                        if (new FileInfo(path).Length > (animation.IsLipSync ? PapInspector.LipSyncByteLimit : 8 * 1024 * 1024))
                            throw new InvalidDataException("Facial PAP is too large.");
                        var bytes = File.ReadAllBytes(path);
                        if(!animation.IsLipSync && match.Groups["clip"].Value=="worry"
                            && PapInspector.PrepareReviewedLegacyWorry(bytes,source.GamePath,targetRig,$"{targetRace}{face}_0:mdl:j_kao",token) is {} legacyWorry)
                        {
                            replacements[target]=legacyWorry;
                            conversion.Writer.TrackFaceSource(path,ModScanner.Hash(bytes));
                            sources.Add(source); shapeAvailable=false; legacyWorryPrepared=true; failure=null; break;
                        }
                        if(reviewedOnly) continue;
                        if (animation.MouthOnlyLipSync)
                        {
                            var preparedMouth = PrepareResidentMouth(bytes, animation, library, targetRig, $"{targetRace}{face}_0:mdl:j_kao");
                            if(residentSchedule is not null)
                            {
                                var companions=PapInspector.ResidentLipCompanions(residentSchedule,animation.ResidentLipClip!)
                                    .Select(c=>(c.Motion,Bytes:GameFile($"chara/human/{targetRace}/animation/{face}/nonresident/{c.Library}.pap"))).ToArray();
                                preparedMouth=PapInspector.BundleResidentExpressions(preparedMouth,companions,targetRig,token);
                            }
                            conversion.Writer.TrackFaceSource(path, ModScanner.Hash(bytes));
                            replacements[target]=preparedMouth;
                            sources.Add(source); shapeAvailable = false; failure = null; break;
                        }
                        var race = ModScanner.Race(source.GamePath)!.ToLowerInvariant();
                        var sourceSkeleton = GameFile($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb");
                        var sourceRig = PapInspector.ReadFaceRig(sourceSkeleton);
                        var canShape = face == "f0002" && race == "c0101" && match.Groups["clip"].Value == "worry"
                            && PapInspector.IsReviewedWorryCopy(bytes, sourceRig, source.GamePath);
                        if (method > 0 && !canShape) throw new InvalidDataException("No tested shape adjustment is available for this expression.");
                        var info = preparationCache?.Inspect(bytes, animation.IsLipSync)
                            ?? PapInspector.InspectDiagnostic(bytes, animation.IsLipSync ? PapInspector.LipSyncValueLimit : 4_000_000, allowPredictivePadding: animation.IsLipSync);
                        (object?[] Poses, int[] Bones)? sampled = info.Motions.SingleOrDefault()?.Codec == "hkaPredictiveCompressedAnimation"
                            ? sampleFace is null ? throw new InvalidDataException("Compressed facial sampling is unavailable.")
                                : preparationCache is null ? sampleFace(bytes, info, sourceSkeleton, token)
                                    : preparationCache.Sample(bytes, info, sourceSkeleton, sampleFace, token) : null;
                        replacements[target] = PapInspector.RetargetFace(bytes, sourceRig, targetRig, $"{targetRace}{face}_0:mdl:j_kao", method > 0,
                            mouthOnly: animation.IsLipSync && !animation.LipSyncFullFace, sampled: sampled?.Poses, sampledBones: sampled?.Bones,
                            lipSync: animation.IsLipSync, mouthOpening: animation.IsLipSync && animation.LipSyncConversionType == 2 ? 1 : animation.LipSyncMouthOpening / 100f,
                            outerLipFollow: animation.IsLipSync && animation.LipSyncConversionType == 2 ? 0 : animation.LipSyncOuterLipFollow / 100f);
                        if (animation.IsLipSync && animation.LipSyncConversionType == 2)
                            replacements[target] = PapInspector.NaturalMouth(replacements[target], targetRig,
                                animation.NaturalMouthOpening / 100f, PapInspector.NaturalMouthDefaultFollow, token);
                        conversion.Writer.TrackFaceSource(path, ModScanner.Hash(bytes));
                        sources.Add(source);
                        shapeAvailable &= canShape;
                        failure = null;
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException
                        or KeyNotFoundException or InvalidCastException)
                    {
                        failure ??= ex;
                    }
                }
                if (!replacements.ContainsKey(target)) throw new InvalidDataException("No supported facial retarget was found.", failure);
            }
            conversion.Writer.PrepareFace(option, animation, history, replacements,
                vanilla ? "FaceVanilla" : animation.IsLipSync ? animation.LipSyncFullFace ? "LipSyncFullFace" : "LipSyncMouthOnly"
                    : method > 0 ? "FaceShape" : "FaceBaseline");
            if(legacyWorryPrepared && animation.PapTrials is not null)
                animation.PapTrials=animation.PapTrials.Select(t=>t with {DetectedProfile="ReviewedLegacyWorrySimplified"}).ToList();
            if(animation.ResidentLipUncompressed && !vanilla && animation.PapTrials is not null)
                animation.PapTrials=animation.PapTrials.Select(t=>t with {DetectedProfile="ResidentUncompressedAdditiveLip"}).ToList();
            animation.LipSyncDeferred = false;
            animation.FaceUsesVanilla = vanilla;
            if(!animation.IsLipSync && !vanilla)
            {
                animation.AttachedExpression=null;
                animation.AttachedExpressionName=null;
                animation.AttachedCustomExpression=null;
                animation.ExpressionBasePaths=null;
            }
            animation.FaceRetargetUnavailable = false;
            animation.FaceAdjustment = method;
            if (!vanilla)
            {
                animation.FaceSources = sources;
                animation.FaceAdjustmentCount = animation.MouthOnlyLipSync ? 1 : animation.IsLipSync ? 2 : shapeAvailable ? 2 : 1;
            }
            animation.Attempt++;
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException
            or KeyNotFoundException or InvalidCastException)
        {
            if (vanilla) throw new UserNoticeException("The vanilla expression could not be prepared for this face variant.", ex);
            if (cycle && animation.MouthOnlyLipSync)
                throw new UserNoticeException("Lip-sync adjustment could not be prepared: " + ex.GetBaseException().Message + " Your previous version is unchanged.", ex);
            animation.FaceRetargetUnavailable = true;
            if (cycle)
            {
                if (animation.IsLipSync) animation.Status = "Lip-sync adjustment could not be prepared: " + ex.GetBaseException().Message;
                return true;
            }
            animation.Awaiting = false;
            animation.Status = animation.IsLipSync ? "Lip sync could not be prepared."
                : animation.FaceVanillaAvailable == true ? "Facial expression needs review. Vanilla is available on the review page."
                : "Facial expression needs review.";
            animation.BlockReason = "UnsupportedFaceRetarget";
            return true;
        }
    }

    private byte[] GameFile(string path)
    {
        token.ThrowIfCancellationRequested();
        return readGameFile(path) is { Length: > 0 and <= 8 * 1024 * 1024 } bytes
            ? bytes : throw new InvalidDataException($"The required vanilla face file is unavailable: {path}");
    }
}
