using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace LalaTrainer.Core;

// One preparation round. Small outputs stay in memory; large rounds spill to a
// private temporary file until validated redirects are ready to commit.
internal sealed partial class AutomaticConversion(ModSession session, CancellationToken cancellation = default,
    Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sampleCompressed = null,
    Func<string, byte[]?>? readNativePap = null, bool preparationRequired = false,
    long stagedMemoryLimit = PreparedAssetStore.DefaultMemoryLimit, string? stagingDirectory = null) : IDisposable
{
    private const string AssetFolder = "lalatrainer-all-mods";
    internal const string NofflebonesInspection = "Nofflebones";
    // The C0801 NFLB layout from mod 132. Hash the ordered signed 16-bit bone indices, not the motion.
    private const string NofflebonesC0801Bindings = "656654B2EBD1A6C5C58D8D6F30B97F725BB39F66ADA79B8A1F573DB3133BBE7F";
    internal static readonly string[] CompressedRetargetModels = ["C0901", "C1001", "C1501", "C1601"];
    private enum Repair { None, ModelCode, StripYas, StripAndSortYas, StripAndSortSparseYas, SortTracks, ModelCodeAndSort, RetargetBody, RetargetCompressed, RetargetUncompressed, RetargetNofflebones, RetargetNofflebonesPredictive, MalformedFingerTrack, PredictivePadding }
    private sealed record Assessment(string Path, PapTrialReport Report, Repair Repair, string RepairModel,
        bool Clean, bool KnownYas, bool ExistingOnly = false, string? BodyRetargetSource = null, bool NeedsSafetyRepair = false);
    private sealed record Asset(string Destination, PapTrialReport Report, Assessment Source, PreparedAssetStore.Payload? Payload)
    {
        internal byte[]? Bytes => Payload?.Inspect();
    }
    private sealed record Redirect(string Key, Asset Asset);
    private readonly Dictionary<string, Assessment?> inspections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Assessment?> contentInspections = new(StringComparer.Ordinal);
    // The report includes full source content identity and every route/profile flag.
    // This cache belongs to one writer with one fixed sampling/conversion policy.
    private readonly Dictionary<(PapTrialReport Source, Repair Repair, string Target), Asset> repairs = new();
    private readonly Dictionary<string, PreparedAssetStore.Payload> pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> usedSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Action> commitChecks=[];
    internal IReadOnlyList<PapTrialReport>? RequiredLinkedMethod { get; set; }
    internal string? RequiredLinkedSource { get; set; }
    internal void ValidateBeforeCommit(Action check)=>commitChecks.Add(check);
    private readonly PreparedAssetStore staging = new(cancellation, stagedMemoryLimit, stagingDirectory);
    internal long StagedMemoryBytes => staging.MemoryBytes;
    internal long StagedDiskBytes => staging.DiskBytes;
    internal string? StagingFile => staging.SpillPath;
    private readonly FacialCuePreservation? facialCuePreservation = readNativePap is null ? null : new(readNativePap, cancellation);
    private sealed record SourceSnapshot(byte[] Bytes, string Hash, long Written);
    private const long SourceCacheLimit = 32L * 1024 * 1024;
    private readonly Dictionary<string, SourceSnapshot> sourceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> sourceOrder = new();
    private long sourceCacheBytes;
    internal int SourceDiskReads { get; private set; }
    internal int ContentInspectionCount { get; private set; }
    internal int PreparedRepairCount { get; private set; }

    private SourceSnapshot ReadSource(string path, int limit = 64 * 1024 * 1024)
    {
        cancellation.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (sourceCache.TryGetValue(path, out var cached))
        {
            if (info.Length != cached.Bytes.Length || info.LastWriteTimeUtc.Ticks != cached.Written)
                throw new IOException("A source asset changed during inspection. Start the scan again.");
            if (cached.Bytes.Length > limit) throw new IOException("The mod asset exceeds the inspection size limit.");
            return cached;
        }
        var bytes = Read(path, limit);
        SourceDiskReads++;
        var result = new SourceSnapshot(bytes, ModScanner.Hash(bytes), info.LastWriteTimeUtc.Ticks);
        if (bytes.Length <= SourceCacheLimit)
        {
            while (sourceCacheBytes + bytes.Length > SourceCacheLimit && sourceOrder.TryDequeue(out var oldest))
                if (sourceCache.Remove(oldest, out var removed)) sourceCacheBytes -= removed.Bytes.Length;
            sourceCache.Add(path, result); sourceOrder.Enqueue(path); sourceCacheBytes += bytes.Length;
        }
        return result;
    }
    internal IEnumerable<string> PreparedAssetPaths => pendingFiles.Keys;
    internal long StagedBytes => pendingFiles.Values.Sum(bytes => (long)bytes.Length);
    internal void ImportStaged(AutomaticConversion source)
    {
        commitChecks.AddRange(source.commitChecks);
        foreach (var (path, hash) in source.usedSources) usedSources[path] = hash;
        foreach (var (path, payload) in source.pendingFiles)
        {
            if (pendingFiles.ContainsKey(path)) continue;
            pendingFiles.Add(path, staging.Stage(payload.Read()));
        }
    }
    internal (bool Found, List<string> Paths) InspectVfx(string relative)
    {
        cancellation.ThrowIfCancellationRequested();
        if (pendingFiles.TryGetValue(relative, out var bytes)) return PapInspector.VfxReferences(bytes.Read());
        using var stream = File.OpenRead(SampleCollector.ResolveLocalPap(session.Directory, relative));
        Span<byte> header = stackalloc byte[26];
        stream.ReadExactly(header);
        var start = BinaryPrimitives.ReadInt32LittleEndian(header[22..]);
        var havok = BinaryPrimitives.ReadInt32LittleEndian(header[18..]);
        if (!header[..4].SequenceEqual("pap "u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != 0x20001
            || header[12] != 0 || stream.Length < 66 || havok < 26 || start < havok || start > stream.Length - 12
            || stream.Length - start > 2 * 1024 * 1024)
            throw new InvalidDataException("Unsupported VFX timeline header.");
        stream.Position = start;
        var timeline = new byte[checked((int)(stream.Length - start))];
        stream.ReadExactly(timeline);
        return PapInspector.VfxTimelineReferences(timeline, BinaryPrimitives.ReadUInt16LittleEndian(header[8..]));
    }
    internal void TrackFaceSource(string path, string hash) => usedSources[path] = hash;
    internal PapInspector.SummonReference[] InspectSummons(string relative)
    {
        cancellation.ThrowIfCancellationRequested();
        if (pendingFiles.TryGetValue(relative, out var preparedPayload))
        {
            var prepared = preparedPayload.Read();
            var preparedStart = BinaryPrimitives.ReadInt32LittleEndian(prepared.AsSpan(22));
            if (preparedStart < 26 || preparedStart > prepared.Length - 12) throw new InvalidDataException("Invalid prepared summon timeline.");
            return PapInspector.SummonTimelineReferences(prepared.AsSpan(preparedStart).ToArray(), BinaryPrimitives.ReadUInt16LittleEndian(prepared.AsSpan(8)));
        }
        if (relative.EndsWith(".tmb", StringComparison.OrdinalIgnoreCase))
        {
            var path = SampleCollector.ResolveLocalTimeline(session.Directory, relative);
            return PapInspector.SummonTimelineReferences(Read(path, 2 * 1024 * 1024), 1);
        }
        using var stream = File.OpenRead(SampleCollector.ResolveLocalPap(session.Directory, relative));
        Span<byte> header = stackalloc byte[26]; stream.ReadExactly(header);
        var start = BinaryPrimitives.ReadInt32LittleEndian(header[22..]);
        if (!header[..4].SequenceEqual("pap "u8) || start < 26 || start > stream.Length - 12 || stream.Length - start > 2 * 1024 * 1024)
            throw new InvalidDataException("Unsupported summon timeline header.");
        stream.Position = start;
        var timeline = new byte[checked((int)(stream.Length - start))]; stream.ReadExactly(timeline);
        return PapInspector.SummonTimelineReferences(timeline, BinaryPrimitives.ReadUInt16LittleEndian(header[8..]));
    }

    internal byte[] ReadSummonSkeleton(string relative)
    {
        cancellation.ThrowIfCancellationRequested();
        var path = SampleCollector.ResolveLocalSummonSkeleton(session.Directory, relative);
        var bytes = Read(path, 2 * 1024 * 1024);
        usedSources[path] = ModScanner.Hash(bytes);
        return bytes;
    }

internal string PrepareSummonFile(byte[] bytes, string extension)
    {
        cancellation.ThrowIfCancellationRequested();
        if (bytes.Length is < 16 or > 64 * 1024 * 1024 || extension switch
            {
                ".pap" => bytes.Length < 66 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8) || bytes[12] != 3,
                ".sklb" => !bytes.AsSpan(0, 4).SequenceEqual("blks"u8),
                ".mdl" => BinaryPrimitives.ReadInt32LittleEndian(bytes) != 0x01000006,
                _ => true,
            }) throw new InvalidDataException("Unsupported prepared summon file.");
        if (extension == ".pap") bytes = PapInspector.PrepareSafeAnimation(bytes,"SummonBeforeInstall",cancellation,repair:false);
        var relative = $"{AssetFolder}/{ModScanner.Hash(bytes)}{extension}";
        if (File.Exists(Path.Combine(session.Directory, relative)))
        {
            if (!ReadPreparedAsset(relative).AsSpan().SequenceEqual(bytes)) throw new IOException("The prepared summon path is occupied.");
        }
        else if (!pendingFiles.ContainsKey(relative))
        {
            pendingFiles.Add(relative, staging.Stage(bytes));
        }
        return relative;
    }

    internal byte[] ReadPreparedAsset(string relative)
    {
        cancellation.ThrowIfCancellationRequested();
        if (pendingFiles.TryGetValue(relative, out var bytes)) return bytes.Read();
        var path = Path.GetExtension(relative).ToLowerInvariant() switch
        {
            ".avfx" => SampleCollector.ResolveLocalAvfx(session.Directory, relative),
            ".sklb" => SampleCollector.ResolveLocalSummonSkeleton(session.Directory, relative),
            ".mdl" => SampleCollector.ResolveLocalSummonModel(session.Directory, relative),
            ".atex" or ".tex" or ".scd" or ".mtrl" => SampleCollector.ResolveLocalAsset(session.Directory, relative, Path.GetExtension(relative)),
            _ => SampleCollector.ResolveLocalPap(session.Directory, relative),
        };
        var source = ReadSource(path, relative.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase) ? 32 * 1024 * 1024 : 64 * 1024 * 1024);
        if (usedSources.TryGetValue(path, out var prior) && prior != source.Hash)
            throw new IOException("A source asset changed during preparation. Start the scan again.");
        usedSources[path] = source.Hash;
        // Editing callers own their arrays; never expose the cache's snapshot.
        return source.Bytes.ToArray();
    }

    internal string PreparePrivatePap(byte[] bytes)
    {
        bytes = PapInspector.PrepareSafeAnimation(bytes,"PrivateEditingBaseline",cancellation,repair:false);
        var relative = $"{AssetFolder}/{ModScanner.Hash(bytes)}.pap";
        if (File.Exists(Path.Combine(session.Directory, relative)))
        {
            if (!ReadPreparedAsset(relative).AsSpan().SequenceEqual(bytes)) throw new IOException("The prepared baseline path is occupied.");
        }
        else if (!pendingFiles.ContainsKey(relative)) pendingFiles.Add(relative, staging.Stage(bytes));
        return relative;
    }

    internal string PrepareExpressionAsset(byte[] bytes)
    {
        cancellation.ThrowIfCancellationRequested();
        bytes=PapInspector.PrepareSafeAnimation(bytes,"CustomExpressionInstall",cancellation,repair:false);
        var relative=$"{AssetFolder}/{ModScanner.Hash(bytes)}.pap";
        if(File.Exists(Path.Combine(session.Directory,relative)))
        {if(!ReadPreparedAsset(relative).AsSpan().SequenceEqual(bytes))throw new IOException("The custom expression output path is occupied.");}
        else if(!pendingFiles.ContainsKey(relative))pendingFiles.Add(relative,staging.Stage(bytes));
        return relative;
    }

    internal string PrepareVfxAsset(byte[] bytes)
    {
        cancellation.ThrowIfCancellationRequested();
        if (bytes.Length is < 8 or > 32 * 1024 * 1024 || !bytes.AsSpan(0, 4).SequenceEqual("XFVA"u8))
            throw new InvalidDataException("Unsupported prepared VFX file.");
        var relative = $"{AssetFolder}/{ModScanner.Hash(bytes)}.avfx";
        if (File.Exists(Path.Combine(session.Directory, relative)))
        {
            if (!ReadPreparedAsset(relative).AsSpan().SequenceEqual(bytes))
                throw new IOException("A prepared VFX path is occupied by a different file.");
            return relative;
        }
        if (!pendingFiles.ContainsKey(relative))
        {
            pendingFiles.Add(relative, staging.Stage(bytes));
        }
        return relative;
    }

    internal string PrepareVfxLibraryAsset(byte[] bytes,string extension)
    {
        cancellation.ThrowIfCancellationRequested();
        extension=extension.ToLowerInvariant();
        if(extension==".avfx")return PrepareVfxAsset(bytes);
        if(!VfxLibraryResourceExtension(extension) || bytes.Length is <1 or >32*1024*1024)
            throw new InvalidDataException("Unsupported VFX library resource.");
        var relative=$"{AssetFolder}/{ModScanner.Hash(bytes)}{extension}";
        if(File.Exists(Path.Combine(session.Directory,relative)))
        {if(!ReadPreparedAsset(relative).AsSpan().SequenceEqual(bytes))throw new IOException("A prepared resource path is occupied.");}
        else if(!pendingFiles.ContainsKey(relative))pendingFiles.Add(relative,staging.Stage(bytes));
        return relative;
    }
    internal static bool VfxLibraryResourceExtension(string extension)
        =>extension.ToLowerInvariant() is ".avfx" or ".atex" or ".tex" or ".mdl" or ".scd" or ".mtrl" or ".sklb";

    internal void VerifyReadSources()
    {
        foreach(var (path,hash) in usedSources)
        {
            cancellation.ThrowIfCancellationRequested();
            if(ModScanner.Hash(Read(path))!=hash)throw new IOException("An effect file changed while it was being copied. Save it again.");
        }
    }

    internal void PrepareFace(TestOption option, AnimationCase animation, OptionReport history,
        IReadOnlyDictionary<string, byte[]> replacements, string method)
        => PrepareAssets(option, animation, history, replacements, method);

    internal void PrepareAssets(TestOption option, AnimationCase animation, OptionReport history,
        IReadOnlyDictionary<string, byte[]> replacements, string method, bool preserveBody = false)
    {
        using var evidence = AnimationSafetyLog.Capture(animation.CrashPrevention);
        try { PrepareAssetsUnchecked(option, animation, history, replacements, method, preserveBody); }
        catch (AnimationSafetyException ex) { MarkSafetyBlock(animation, ex); }
        catch { Dispose(); throw; }
    }

    private void PrepareAssetsUnchecked(TestOption option, AnimationCase animation, OptionReport history,
        IReadOnlyDictionary<string, byte[]> replacements, string method, bool preserveBody)
    {
        var files = ModScanner.Files(session, option);
        var targets = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet();
        if (!targets.SetEquals(replacements.Keys.Select(ModScanner.Normalize)))
            throw new InvalidDataException("Every target face variant must have a prepared expression.");
        var originalTrials = animation.PapTrials;
        var originalTailMovement = animation.TailMovement;
        var originalSourceRace = animation.PreparedSourceRace;
        var originalHashes = animation.PreparedTargetHashes;
        var existingSupport = animation.ExistingTrial;
        var proposed = replacements.Select(pair =>
        {
            cancellation.ThrowIfCancellationRequested();
            var replacement=pair.Value;
            if(animation.AudioAdjustment is {} adjusted)
                replacement=PapInspector.RedirectAudio(replacement,adjusted.Sources.ToDictionary(s=>s.Original,s=>s.Alias,StringComparer.OrdinalIgnoreCase));
            if(preserveBody && animation.AddedVfx is { } addedVfx)
                replacement=PapInspector.AttachLibraryVfx(replacement,addedVfx);
            if(animation.MutedAudio is {} muted)
            {
                var audio=PapInspector.MuteAudio(replacement);
                replacement=audio.Bytes;
                if(audio.Baseline is {} baseline)muted[pair.Key]=baseline;
            }
            var hash = ModScanner.Hash(replacement);
            var prior = originalHashes?.GetValueOrDefault(ModScanner.Normalize(pair.Key));
            var report = preserveBody ? originalTrials?.FirstOrDefault(trial => trial.PreparedHash == prior)
                ?? throw new InvalidDataException("The body animation has no verified preparation data.")
                : new PapTrialReport(hash, hash, LalafellVersions.Race(animation.Gender).ToUpperInvariant(),
                    LalafellVersions.Race(animation.Gender).ToUpperInvariant(), "", method, "FacialExpression");
            report = report with { PreparedHash = hash };
            var source = new Assessment("", report, Repair.None, report.PreparedModel, true, false);
            return new Redirect(pair.Key, new Asset($"{AssetFolder}/{hash}.pap", report, source, staging.Stage(replacement)));
        }).ToArray();
        var existing = files.Where(pair => targets.Contains(ModScanner.Normalize(pair.Key)))
            .Select(pair => (pair.Key, pair.Value?.ToString() ?? "")).ToArray();
        var record = history.Animations.Single(item => item.AnimationId == animation.Id);
        if (TryApply(option, animation, [], record, proposed, existing, "C1101") != ApplyResult.Applied)
            throw new UserNoticeException("The animation has conflicting redirects. Check its option mappings in Penumbra.");
        animation.ExistingTrial = preserveBody && existingSupport;
        if (preserveBody) animation.TailMovement = originalTailMovement;
        if (preserveBody) animation.PreparedSourceRace = originalSourceRace;
        animation.Status = preserveBody ? "Expression ready to test"
            : method == "FaceVanilla" ? "Using vanilla" : "Facial expression ready to test";
    }
    internal static bool CanRetryBodyRetarget(AnimationCase animation) => animation.PapTrials is { Count: > 0 } trials
        && trials.All(trial => trial.Method == "YasStripAndSort" && trial.PreparedModel == "C0201");
    internal static bool CanRetryC0201Predictive(AnimationCase animation) => animation.PapTrials is { Count: > 0 } trials
        && trials.All(trial => trial is { DeclaredModel: "C0201", PreparedModel: "C0201", Method: "Direct",
            Codec: null or "hkaPredictiveCompressedAnimation" });

    internal static bool CanRetryCompactNormalisation(AnimationCase animation) => animation.PapTrials is {Count:>0} trials
        && trials.All(t=>t.Method=="RetargetUncompressed" && t.DetectedProfile=="CompactUncompressed" && t.PreparedModel=="C0101");

    internal static bool CanRetryNativeIdleLoop(AnimationCase animation) => !animation.IsLipSync
        && animation.AttachedExpression is null && animation.TargetKeys is { Count: > 0 }
        && animation.TargetKeys.All(PapInspector.IsNativeIdleLoopTarget)
        && animation.PapTrials is { Count: > 0 } trials
        && trials.All(t => t.Method == "RetargetNofflebones" && t.PreparedModel == "C0101" && !t.NativeIdleLoopMetadata);

    internal static string PreparationVersion { get; } = typeof(AutomaticConversion).Assembly.GetName().Version!.ToString();

    public void Prepare(TestOption option, AnimationCase animation, OptionReport history, bool firstRound)
    {
        if (animation.SafetyBlocked) return;
        animation.LastPreparationVersion = PreparationVersion;
        using var evidence = AnimationSafetyLog.Capture(animation.CrashPrevention);
        try { PrepareUnchecked(option, animation, history, firstRound); }
        catch (AnimationSafetyException ex) { MarkSafetyBlock(animation, ex); }
        catch { Dispose(); throw; }
    }

    private static void MarkSafetyBlock(AnimationCase animation, AnimationSafetyException ex)
    {
        AnimationSafetyLog.Add(new("Preparation", "Blocked", ex.Code, ex.Message,
            animation.CrashPrevention.LastOrDefault(e => e.Outcome == "Blocked")?.InputHash ?? ""));
        animation.BlockReason = "CrashPrevention:" + ex.Code;
        animation.Status = ex.Message;
        animation.Feedback = AnimationFeedback.Failed;
        animation.Awaiting = animation.RestartConversion = false;
    }

    private void PrepareUnchecked(TestOption option, AnimationCase animation, OptionReport history, bool firstRound)
    {
        if (animation.DisabledLalafell is not null || animation.ConversionSkipped || !LalafellVersions.Enabled(session, animation)) return;
        cancellation.ThrowIfCancellationRequested();
        var files = ModScanner.Files(session, option);
        var targets = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet();
        var existing = files.Where(kv => targets.Contains(ModScanner.Normalize(kv.Key)))
            .Select(kv => (Key: kv.Key, Destination: kv.Value?.ToString() ?? "")).ToArray();
        var record = history.Animations.Single(a => a.AnimationId == animation.Id);
        var failed = history.Attempts.SelectMany(a => a.Sources).Where(s => s.AnimationId == animation.Id && s.Result == "Failed").ToArray();
        AnimationSafetyException? safetyFailure = null;
        void RejectCandidate(string race, AnimationSafetyException failure)
        {
            safetyFailure = failure;
            record.SkippedCandidates.Add(new() { Race = race, Round = session.Round, Reason = "CrashPrevention:" + failure.Code });
            AnimationSafetyLog.Add(new("Preparation", "Skipped", failure.Code,
                "This source failed safety checks; checking the remaining conversion candidates.",
                animation.CrashPrevention.LastOrDefault(e => e.Outcome == "Blocked")?.InputHash ?? ""));
        }
        if (existing.Select(r => ModScanner.Normalize(r.Key)).Distinct().Count() != existing.Length)
        {
            Block(animation, "ConflictingLalaTargets", "Manual review — duplicate Lalafell redirect keys");
            return;
        }
        try
        {
            if (firstRound)
            {
                OrderCandidates(option, animation);
                record.TrialOrder = animation.Candidates.Select(candidate => candidate.Race).ToList();
                if (existing.Length > 0 && Build(existing, applyRepairs: false) is { } installed)
                {
                    installed=installed.Select(r=>SuppressOption308Faces(option,r)).ToArray();
                    if (installed.Any(r => r.Asset.Payload is not null))
                    {
                        var outcome=TryApply(option, animation, failed, record, installed, existing, "C1101");
                        if(outcome==ApplyResult.Applied && installed.Any(r=>r.Asset.Report is
                            {Method:"Direct",DetectedProfile:"Option308FacesSuppressed"})) animation.ExistingTrial=true;
                    }
                    else
                    {
                        // Existing files still need the same validation/repair gate as new proposals.
                        var checkedFiles = installed.Select(r => PapInspector.PrepareSafeAnimation(ReadPreparedAsset(r.Asset.Destination),"ExistingAnimation",cancellation,r.Key.Contains("/animation/a", StringComparison.OrdinalIgnoreCase) ? YasMotionTransfer.ConvertedBodyRig() : null,repair:false)).ToArray();
                        if (checkedFiles.Where((bytes, i) => ModScanner.Hash(bytes) != installed[i].Asset.Report.PreparedHash).Any())
                        {
                            installed = installed.Select((r, i) => r with { Asset = r.Asset with
                            { Payload = staging.Stage(checkedFiles[i]), Destination = $"{AssetFolder}/{ModScanner.Hash(checkedFiles[i])}.pap",
                                Report = r.Asset.Report with { PreparedHash = ModScanner.Hash(checkedFiles[i]) } } }).ToArray();
                            TryApply(option, animation, failed, record, installed, existing, "C1101");
                            animation.ExistingTrial = true;
                        }
                        else SetTrial(animation, installed, existingSupport: true);
                    }
                    return;
                }
            }
            else
            {
                // Older saved conversions can have exhausted their candidates while
                // retaining an unchanged native body. Its verified retarget must not
                // depend on ExistingTrial still being set by that older attempt.
                if (existing.Length > 0 && existing.All(r => Inspect(r.Destination)?.Report.DetectedProfile is "NativeVanillaBody" or "StandardTailBody")
                    && Build(existing, applyRepairs: true) is { } nativeBody)
                {
                    var outcome = TryApply(option, animation, failed, record, nativeBody, existing, "C1101");
                    if (outcome != ApplyResult.Duplicate) return;
                }
                if (BuildNativeIdleLoop(existing, animation) is { } nativeLoop)
                {
                    var outcome = TryApply(option, animation, failed, record, nativeLoop, existing, "C1101");
                    if (outcome != ApplyResult.Duplicate) return;
                }
                if (BuildCompactNormalisation(existing,animation) is { } normalised)
                {
                    var outcome=TryApply(option,animation,failed,record,normalised,existing,"C1101");
                    if(outcome!=ApplyResult.Duplicate) return;
                }
                if (BuildBodyControlFallback(existing, animation) is { } controls)
                {
                    var outcome = TryApply(option, animation, failed, record, controls, existing, "C1101");
                    if (outcome != ApplyResult.Duplicate) return;
                }
                if (sampleCompressed is not null && CanRetryC0201Predictive(animation)
                    && Build(existing, applyRepairs: true, retargetPredictive: true) is { } predictive)
                {
                    var outcome = TryApply(option, animation, failed, record, predictive, existing, "C1101");
                    if (outcome != ApplyResult.Duplicate) return;
                }
                if (CanRetryBodyRetarget(animation) && Build(existing, applyRepairs: true, retargetBody: true) is { } retargeted)
                {
                    var outcome = TryApply(option, animation, failed, record, retargeted, existing, "C1101");
                    if (outcome != ApplyResult.Duplicate) return;
                }
                if (animation.ExistingTrial && Build(existing, applyRepairs: true) is { } repaired
                    && repaired.Any(r => r.Asset.Payload is not null))
                {
                    var outcome = TryApply(option, animation, failed, record, repaired, existing, "C1101");
                    if (outcome != ApplyResult.Duplicate) return;
                }
            }

        }
        catch (AnimationSafetyException ex) { RejectCandidate("C1101", ex); }

        var unreadable = false;
        for (var i = animation.CandidateIndex + 1; i < animation.Candidates.Count; i++)
        {
            var candidate = animation.Candidates[i];
            try
            {
                var source = candidate.SourceKeys.Select(k =>
                    (Key: LalafellVersions.Target(k, animation.Gender), Destination: candidate.SourceFiles?.GetValueOrDefault(k) ?? files[k]?.ToString() ?? ""))
                    .Where(row => targets.Contains(ModScanner.Normalize(row.Key))).DistinctBy(row => ModScanner.Normalize(row.Key)).ToArray();
                if (source.Length != targets.Count) continue;
                if (Build(source, applyRepairs: true) is not { } redirects)
                {
                    unreadable = true;
                    record.SkippedCandidates.Add(new()
                    {
                        Race = candidate.Race, Round = session.Round, Reason = "UnreadableOrExcludedPap",
                    });
                    continue;
                }
                var outcome = TryApply(option, animation, failed, record, redirects, existing, candidate.Race);
                if (outcome == ApplyResult.Duplicate) continue;
                if (outcome == ApplyResult.Applied)
                {
                    animation.CandidateIndex = i;
                    animation.ExistingTrial = false;
                    if (safetyFailure is not null)
                        AnimationSafetyLog.Add(new("Preparation", "Repaired", "AlternativeSourceSelected",
                            "An incompatible source was skipped and a replacement passed the normal installation safety checks.",
                            animation.CrashPrevention.LastOrDefault(e => e.Outcome == "Blocked")?.InputHash ?? "",
                            animation.PapTrials?.FirstOrDefault()?.PreparedHash, Repair: "SelectVerifiedAlternative"));
                }
                return;
            }
            catch (AnimationSafetyException ex) { RejectCandidate(candidate.Race, ex); }
        }

        if (safetyFailure is not null) throw safetyFailure;
        var reason = unreadable || firstRound && existing.Length > 0 ? "NoReadablePap"
            : animation.Candidates.Count == 0 && !animation.ExistingTrial ? "NoEligibleSource" : "CandidatesExhausted";
        Block(animation, reason, reason switch
        {
            "NoReadablePap" => "Manual review — no compatible candidate PAP remains",
            "NoEligibleSource" => "No eligible source",
            _ => "No distinct PAP trials remain",
        });
    }

    private static void Block(AnimationCase animation, string reason, string status)
    {
        animation.Awaiting = false;
        animation.BlockReason = reason;
        animation.Status = status;
    }

    private enum ApplyResult { Applied, Duplicate, Conflict }

    private Redirect[]? BuildNativeIdleLoop((string Key, string Destination)[] rows, AnimationCase animation)
    {
        if (readNativePap is null || rows.Length == 0 || !CanRetryNativeIdleLoop(animation)) return null;
        var result = new List<Redirect>();
        foreach (var (key, path) in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            var prior = animation.PapTrials!.FirstOrDefault(t => t.PreparedHash == animation.PreparedTargetHashes?.GetValueOrDefault(ModScanner.Normalize(key)));
            if (prior is null) return null;
            var bytes = ReadPreparedAsset(path);
            if (ModScanner.Hash(bytes) != prior.PreparedHash) throw new IOException("A prepared PAP changed before retry.");
            var native = readNativePap(ModScanner.Normalize(key));
            if (native is null) return null;
            byte[] output;
            try { output = PapInspector.UseNativeIdleLoopMetadata(bytes, native, key, cancellation); }
            catch (InvalidDataException) { return null; } // Leave other retry routes available.
            var hash = ModScanner.Hash(output);
            var report = prior with { PreparedHash = hash, NativeIdleLoopMetadata = true, DefaultLalafellFace = true };
            var assessment = new Assessment("", report, Repair.None, "C0101", true, false);
            result.Add(new(key, new($"{AssetFolder}/{hash}.pap", report, assessment, staging.Stage(output))));
        }
        return result.ToArray();
    }

    private Redirect[]? BuildCompactNormalisation((string Key,string Destination)[] rows,AnimationCase animation)
    {
        if(rows.Length==0 || !CanRetryCompactNormalisation(animation)) return null;
        var result=new List<Redirect>();
        foreach(var(key,path) in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            var prior=animation.PapTrials!.FirstOrDefault(t=>t.PreparedHash==animation.PreparedTargetHashes?.GetValueOrDefault(ModScanner.Normalize(key)));
            if(prior is null) return null;
            var bytes=ReadPreparedAsset(path);
            if(ModScanner.Hash(bytes)!=prior.PreparedHash) throw new IOException("A prepared PAP changed before retry.");
            var output=PapInspector.NormaliseCompactRetargetOutput(bytes,cancellation);
            var hash=ModScanner.Hash(output);
            var report=prior with{PreparedHash=hash,DetectedProfile="CompactUncompressedNormalised",DefaultLalafellFace=true};
            var assessment=new Assessment("",report,Repair.None,"C0101",true,false);
            result.Add(new(key,new($"{AssetFolder}/{hash}.pap",report,assessment,staging.Stage(output))));
        }
        return result.ToArray();
    }

    private Redirect[]? BuildBodyControlFallback((string Key, string Destination)[] rows, AnimationCase animation)
    {
        if (rows.Length == 0 || animation.PapTrials is not { Count: > 0 } trials
            || trials.Any(t => t.BodyControlsExcluded || t.Method is not ("RetargetCompressed" or "RetargetUncompressed"))) return null;
        var rig = YasMotionTransfer.ConvertedBodyRig();
        var selected = new HashSet<string>(["iv_koumon", "iv_koumon_l", "iv_koumon_r", "iv_shiri_l", "iv_shiri_r"], StringComparer.Ordinal);
        if (!selected.IsSubsetOf(rig.Names)) return null;
        var result = new List<Redirect>();
        foreach (var (key, path) in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            var prior = trials.FirstOrDefault(t => t.PreparedHash == animation.PreparedTargetHashes?.GetValueOrDefault(ModScanner.Normalize(key)));
            if (prior is null) return null;
            var bytes = ReadPreparedAsset(path);
            // Do not mistake a changed external asset for our verified retarget output.
            if (ModScanner.Hash(bytes) != prior.PreparedHash) throw new IOException("A prepared PAP changed before retry.");
            var info = PapInspector.InspectDiagnostic(bytes, PapInspector.AnimationEditValueLimit);
            if (info.DeclaredModel != "C0101" || info.Motions.SingleOrDefault() is not { Codec: "hkaInterleavedUncompressedAnimation" } motion
                || !motion.TrackToBone.Any(b => b >= 0 && b < rig.Names.Length && selected.Contains(rig.Names[b]))) return null;
            var filtered = PapInspector.FilterAnimationBones(bytes, rig, selected, BoneFilterMode.RemoveAnimation);
            var hash = ModScanner.Hash(filtered);
            var report = prior with { PreparedHash = hash, BodyControlsExcluded = true };
            var assessment = new Assessment("", report, Repair.None, "C0101", true, false);
            result.Add(new(key, new($"{AssetFolder}/{hash}.pap", report, assessment, staging.Stage(filtered))));
        }
        return result.ToArray();
    }
private Redirect RepairLegacyFaceCue(TestOption option, AnimationCase animation, Redirect redirect)
{ return redirect; }    private ApplyResult TryApply(TestOption option, AnimationCase animation, SourceReport[] failed,
        AnimationReport record, Redirect[] proposed, (string Key, string Destination)[] existing, string race)
    {
        if (RequiredLinkedSource is { } requiredSource && !string.Equals(requiredSource, race, StringComparison.OrdinalIgnoreCase))
            return ApplyResult.Duplicate;
        var validatedCues = animation.ValidatedFacialCues.ToList();
        proposed = proposed.Select(redirect => Option308FaceTest(option,redirect)
            ? SuppressOption308Faces(option,redirect) : PreserveFacialCues(option, animation, redirect, validatedCues)).ToArray();
        if(proposed.Any(r=>Option308FaceTest(option,r))) validatedCues.Clear();
        proposed = proposed.Select(redirect => RepairLegacyFaceCue(option, animation, redirect)).ToArray();
        // Validate the entire proposal before changing any redirect. Repairs stay on private copies.
        proposed = proposed.Select(redirect =>
        {
            var asset = redirect.Asset;
            var input = asset.Bytes ?? ReadPreparedAsset(asset.Destination);
            var output = PapInspector.PrepareSafeAnimation(input,"BeforeInstall",cancellation,redirect.Key.Contains("/animation/a", StringComparison.OrdinalIgnoreCase) ? YasMotionTransfer.ConvertedBodyRig() : null,repair:false);
            if (ReferenceEquals(input, output)) return redirect;
            var hash = ModScanner.Hash(output);
            return redirect with { Asset = asset with { Payload = staging.Stage(output), Destination = $"{AssetFolder}/{hash}.pap",
                Report = asset.Report with { PreparedHash = hash } } };
        }).ToArray();
        if (animation.Gender != LalafellGender.Shared)
        {
            // Separate output paths even when both initial conversions produce identical bytes.
            // Never let an edit to one version mutate the other version's PAP on disk.
            proposed = proposed.Select(redirect =>
            {
                var asset = redirect.Asset;
                var bytes = asset.Bytes ?? ReadPreparedAsset(asset.Destination);
                var path = $"{AssetFolder}/{LalafellVersions.Race(animation.Gender)}-{asset.Report.PreparedHash}.pap";
                return redirect with { Asset = asset with { Destination = path, Payload = staging.Stage(bytes) } };
            }).ToArray();
        }
        if (RequiredLinkedMethod is { } required && !LinkedGenderPolicy.SameMethod(required, proposed.Select(r => r.Asset.Report)))
            return ApplyResult.Duplicate;
        var fingerprint = Fingerprint(proposed);
        var prior = failed.FirstOrDefault(s => s.PapContentFingerprint == fingerprint);
        if (prior is not null)
        {
            record.SkippedCandidates.Add(new()
            {
                Race = race, Round = session.Round, EquivalentToAttempt = prior.Attempt,
                Reason = "AlreadyFailedPapContent", MappingFingerprint = fingerprint,
            });
            return ApplyResult.Duplicate;
        }
        var keys = proposed.Select(r => ModScanner.Normalize(r.Key)).ToHashSet();
        if (keys.Count != proposed.Length || option.Animations.Any(other =>
                other != animation && other.TargetKeys.Any(k => keys.Contains(ModScanner.Normalize(k))))
            || ModScanner.OptionNode(session, option)["FileSwaps"] is System.Text.Json.Nodes.JsonObject swaps
                && swaps.Any(kv => keys.Contains(ModScanner.Normalize(kv.Key))))
        {
            Block(animation, "ConflictingLalaTargets", "Manual review — conflicting Lalafell redirects");
            return ApplyResult.Conflict;
        }
        var files = ModScanner.Files(session, option);
        // Replace only the aliases covered by this trial. Any other existing alias stays available.
        foreach (var (key, _) in existing.Where(row => keys.Contains(ModScanner.Normalize(row.Key))))
            files.Remove(key);
        animation.GeneratedKeys.Clear();
        foreach (var redirect in proposed)
        {
            files[redirect.Key] = redirect.Asset.Destination;
            animation.GeneratedKeys.Add(redirect.Key);
            if (redirect.Asset.Payload is { } payload)
                pendingFiles.TryAdd(redirect.Asset.Destination, payload);
        }
        animation.TailMovement = null;
        SetTrial(animation, proposed, existingSupport: animation.ExistingTrial && race == "C1101");
        animation.ValidatedFacialCues = validatedCues;
        animation.PreparedSourceRace = race;
        if (proposed.Any(r => r.Asset.Source.Repair is Repair.RetargetNofflebones or Repair.RetargetNofflebonesPredictive))
        {
            animation.AttachedExpression = null;
            animation.AttachedExpressionName = null;
            animation.AttachedCustomExpression = null;
            animation.ExpressionReplacesLipSync = false;
            animation.ExpressionBasePaths = null;
        }
        return ApplyResult.Applied;
    }
private Redirect PreserveFacialCues(TestOption option, AnimationCase animation, Redirect redirect, List<ValidatedFacialCue> evidence)
{ return redirect; }    private void SetTrial(AnimationCase animation, Redirect[] redirects, bool existingSupport)
    {
        animation.AlternativesExhausted = animation.RestartConversion = false;
        animation.ExistingTrial = existingSupport;
        animation.Awaiting = true;
        animation.Feedback = AnimationFeedback.NotTested;
        animation.EffectsIssue = false;
        animation.BlockReason = null;
        animation.PapContentFingerprint = Fingerprint(redirects);
        animation.PapTrials = redirects.Select(r => r.Asset.Report).Distinct().ToList();
        animation.PreparedTargetHashes = redirects.ToDictionary(redirect => ModScanner.Normalize(redirect.Key),
            redirect => redirect.Asset.Report.PreparedHash, StringComparer.Ordinal);
        foreach (var redirect in redirects.Where(redirect => redirect.Asset.Source.Path.Length > 0))
            usedSources[redirect.Asset.Source.Path] = redirect.Asset.Report.SourceHash;
        animation.Status = existingSupport && redirects.All(r => r.Asset.Payload is null)
            ? "Test existing Lalafell mapping"
            : string.Join(" · ", animation.PapTrials.Select(r => r.Method switch
            {
                "YasStripAndSort" => "YAS tracks removed and sorted",
                "YasStrip" => "YAS tracks removed (already sorted)",
                "ModelCode" => $"Model code corrected to {r.PreparedModel}",
                "SortTracks" => "Tracks sorted by bone index",
                "RemoveMalformedFingerTrack" => "Malformed pinky track removed — check playback",
                "ModelCodeAndSort" => $"Model code corrected to {r.PreparedModel} and tracks sorted",
                "RetargetBody" => "Motion retargeted to Midlander — check playback",
                "RetargetCompressed" => "Compressed motion retargeted to Midlander — check playback",
                "BodyNormalisation" => "Body offsets and scales normalised — check playback",
                "RetargetUncompressed" => "Motion retargeted to Midlander — check playback",
                "RetargetNofflebones" => "Nofflebones body retargeted · Default Lalafell face — check playback",
                _ when r.Inspection == NofflebonesInspection => "Original PAP ready",
                _ => r.Inspection == "KnownLayout" ? "Original PAP ready" : "Original PAP ready — check playback",
            }).Distinct());
        if (animation.PapTrials.Any(t => t.DetectedProfile is "C0501CommonBody" or "C0601CommonBody"))
            animation.Status += " · Common body only; unverified extension tracks omitted";
        if (animation.PapTrials.Any(t => t.LegacyFaceCueRemoved)) animation.Status += " · Legacy face cue removed";
        if (animation.PapTrials.Any(t => t.BodyControlsExcluded)) animation.Status += " · Pelvis control tracks excluded";
        if (animation.PapTrials.Any(t => t.NativeIdleLoopMetadata)) animation.Status += " · Native idle-loop playback — check playback";
        if (animation.PapTrials.Any(t => t.OriginalFacialCuePreserved)) animation.Status += " · Validated original face retained";
    }

    private static string Fingerprint(IEnumerable<Redirect> redirects) => ModScanner.Hash(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(redirects.Select(r => new[] { ModScanner.Normalize(r.Key), r.Asset.Report.PreparedHash })
            .OrderBy(entry => entry[0], StringComparer.Ordinal).ThenBy(entry => entry[1], StringComparer.Ordinal))));

    private void OrderCandidates(TestOption option, AnimationCase animation)
    {
        var files = ModScanner.Files(session, option);
        var miqote = animation.Candidates.FirstOrDefault(c => c.Race == "C0801");
        var highlander = animation.Candidates.FirstOrDefault(c => c.Race == "C0301");
        var highlanderFirst = miqote is not null && highlander is not null
            && miqote.SourceKeys.Any(k => Inspect(files[k]!.ToString())?.KnownYas == true)
            && highlander.SourceKeys.All(k => Inspect(files[k]!.ToString())?.Clean == true);
        animation.Candidates = animation.Candidates.OrderBy(c => c.Race switch
        {
            "C0101" => 0,
            "C0801" => highlanderFirst ? 2 : 1,
            "C0301" => highlanderFirst ? 1 : 2,
            _ when CompressedRetargetModels.Contains(c.Race) => 4,
            _ => 3,
        }).ToList();
    }
private Redirect[]? Build((string Key, string Destination)[] rows, bool applyRepairs, bool retargetBody = false,
        bool retargetPredictive = false)
{
    if(rows.Length==0||retargetBody||retargetPredictive)return null;
    var result=new List<Redirect>();
    foreach(var (key,destination) in rows)
    {
        if(Inspect(destination) is not {} assessment)return null;
        var source=ReadSource(assessment.Path);
        PapInspector.PrepareSafeAnimation(source.Bytes,"SourcePreflight",cancellation,
            key.Contains("/animation/a",StringComparison.OrdinalIgnoreCase)?YasMotionTransfer.ConvertedBodyRig():null,repair:false);
        result.Add(new(key,new(destination,assessment.Report,assessment,null)));
    }
    return [..result];
}private Assessment? Inspect(string destination)
    {
        cancellation.ThrowIfCancellationRequested();
        var key = ModScanner.Normalize(destination);
        if (inspections.TryGetValue(key, out var known)) return known;
        try
        {
            var path = SampleCollector.ResolveLocalPap(session.Directory, destination);
            var source = ReadSource(path);
            if (!contentInspections.TryGetValue(source.Hash, out var assessment))
            {
                ContentInspectionCount++;
                assessment = InspectBytes(source.Bytes, path, key);
                contentInspections[source.Hash] = assessment;
            }
            return inspections[key] = assessment is null ? null : assessment with { Path = path };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return inspections[key] = null;
        }
    }
private Assessment? InspectBytes(byte[] bytes, string path, string key)
{
    var diagnostic=PapInspector.InspectDiagnostic(bytes);
    if(diagnostic.Motions.Count==0)return inspections[key]=null;
    var motion=diagnostic.Motions.FirstOrDefault();
    var report=new PapTrialReport(diagnostic.FileHash,diagnostic.FileHash,diagnostic.DeclaredModel,diagnostic.DeclaredModel,"","Direct","ManualPlaybackCheck",motion?.Codec);
    return inspections[key]=new(path,report,Repair.None,diagnostic.DeclaredModel,true,false);
}private static bool MatchesNofflebones(DiagnosticPap pap, DiagnosticMotion? motion)
    {
        if (pap.DeclaredModel != "C0801" || pap.PapAnimationCount != 1 || pap.ModelType != 0 || pap.Variant != 0
            || motion is not { Tracks: 429, TrackToBone.Length: 429, Blend: 0, Codec: "hkaPredictiveCompressedAnimation" }
            || !motion.Binding.Equals("c0801", StringComparison.OrdinalIgnoreCase))
            return false;
        var indices = new byte[motion.TrackToBone.Length * sizeof(short)];
        for (var i = 0; i < motion.TrackToBone.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(indices.AsSpan(i * sizeof(short)), motion.TrackToBone[i]);
        return ModScanner.Hash(indices) == NofflebonesC0801Bindings;
    }
private static byte[] Read(string path, int limit = 64 * 1024 * 1024)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new IOException("The mod asset exceeds the inspection size limit.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public bool Write(Action? beforeRedirectCommit = null)
    {
        try { return WritePrepared(beforeRedirectCommit); }
        finally { Dispose(); }
    }

    // Preview-only PAPs use the same verification/owned asset writer without
    // changing installed option documents or their restore history.
    internal void WritePreviewAssets()
    {
        try { WritePrepared(null, assetsOnly: true); }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        staging.Dispose();
        pendingFiles.Clear(); repairs.Clear(); inspections.Clear(); contentInspections.Clear(); usedSources.Clear();
        sourceCache.Clear(); sourceOrder.Clear(); sourceCacheBytes = 0;
        commitChecks.Clear();
    }

    private bool WritePrepared(Action? beforeRedirectCommit, bool assetsOnly = false)
    {
        if (preparationRequired) throw new InvalidOperationException("Prepare the animation overview before installing it.");
        // Includes staged PAPs from facial, LivePose, bone-filter and summon adjustments.
        foreach (var (path, payload) in pendingFiles.Where(p => p.Key.EndsWith(".pap", StringComparison.OrdinalIgnoreCase)))
            PapInspector.PrepareSafeAnimation(payload.Read(),"BeforeCommit",cancellation,repair:false);
        if ((File.GetAttributes(session.Directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked mod folders cannot be converted.");
        foreach (var (path, hash) in usedSources)
        {
            cancellation.ThrowIfCancellationRequested();
            if (ModScanner.Hash(Read(path)) != hash) throw new IOException("A source PAP changed during preparation.");
        }
        var created = new List<string>();
        var writingRedirects = false;
        try
        {
            if (pendingFiles.Count > 0)
            {
                var folder = Path.Combine(session.Directory, AssetFolder);
                Directory.CreateDirectory(folder);
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The conversion output directory is linked.");
                foreach (var (relative, payload) in pendingFiles)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var bytes = payload.Read();
                    var file = Path.Combine(folder, Path.GetFileName(relative));
                    if (File.Exists(file))
                    {
                        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || !Read(file).AsSpan().SequenceEqual(bytes))
                            throw new IOException("A prepared PAP path is occupied by a different file.");
                        continue;
                    }
                    var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            stream.Write(bytes);
                            stream.Flush(true);
                        }
                        File.Move(staging, file, false);
                    }
                    finally { File.Delete(staging); }
                    created.Add(file);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            beforeRedirectCommit?.Invoke();
            foreach(var check in commitChecks)check();
            if (assetsOnly) return created.Count > 0;
            writingRedirects = true;
            var changed = Storage.WriteMod(session) || created.Count > 0;
            pendingFiles.Clear();
            repairs.Clear();
            inspections.Clear();
            usedSources.Clear();
            return changed;
        }
        catch
        {
            // The journal retains these assets if any redirect may already point to them.
            if (!writingRedirects)
                foreach (var file in created)
                    try { File.Delete(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
