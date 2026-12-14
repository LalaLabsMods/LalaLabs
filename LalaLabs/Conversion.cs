using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record ModEntry(string Name, string Directory, string Key, DateTime AddedUtc)
{
    public bool IsMissing() => IsMissing(Directory);

    public static bool IsMissing(string directory)
    {
        try { File.GetAttributes(Path.Combine(directory, "meta.json")); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return false;
    }
}

internal sealed class ModInstallMissingException() : IOException(Notice)
{
    public const string Notice = "The mod was removed. Choose another mod to continue.";
}

internal sealed record ReviewTest(TestOption Option, AnimationCase[] Animations)
{
    private readonly Dictionary<LalafellGender, ReviewTest> genderTests = [];
    public AnimationCase[] Versions { get; init; } = Animations;
    public ReviewTest ForGender(LalafellGender gender)
    {
        if (!genderTests.TryGetValue(gender, out var test))
            genderTests[gender] = test = new(Option, Versions.Where(a => a.Gender == LalafellGender.Shared || a.Gender == gender).ToArray()) { Versions = Versions };
        return test;
    }
    public bool CompletionTested => Versions.Where(a => a.Gender != LalafellGender.Shared).Select(a => a.Gender).Distinct()
        .DefaultIfEmpty(LalafellGender.Shared).Any(gender => ForGender(gender).IsTested);
    public bool CompletionWorked => Versions.Where(a => a.Gender != LalafellGender.Shared).Select(a => a.Gender).Distinct()
        .DefaultIfEmpty(LalafellGender.Shared).Any(gender => ForGender(gender).PlaybackAnimations is { Length: > 0 } clips
            && clips.All(a => a.Feedback == AnimationFeedback.Worked));
    public bool CompletionFailed => !CompletionWorked && Versions.Any(a => a.Feedback == AnimationFeedback.Failed);
    public bool CanTest => Animations.Any(animation => !animation.SafetyBlocked && animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) != true && animation.DisabledLalafell is null && !animation.ConversionSkipped
        && (animation.Awaiting || animation.RestartConversion));
    internal bool AutomaticallyUnavailable => Versions.All(animation => !HasPlaybackMapping(animation)
        && !animation.Awaiting && !animation.RestartConversion && !animation.ConversionSkipped
        && animation.DisabledLalafell is null && !animation.IsLipSync
        && !(FacialConversion.IsFace(animation) && animation.FaceVanillaAvailable != false));
    public AnimationCase[] PlaybackAnimations => Animations.Where(HasPlaybackMapping).ToArray();
    // A face alias without a matching Lalafell rig must not force a restart of
    // its successfully prepared siblings in the same visible review row.
    public bool RequiresConversionRestart => !Animations.Any(HasPlaybackMapping)
        && Animations.Any(animation => animation.ConversionSkipped || animation.RestartConversion);
    // A skipped face alias is not an alternate adjustment for an already prepared face.
    public AnimationCase[] LipSyncAdjustments
    {
        get
        {
            var lipSync = Animations.Where(animation => animation.IsLipSync).ToArray();
            var prepared = lipSync.Where(HasPlaybackMapping).ToArray();
            return prepared.Length > 0 ? prepared : lipSync;
        }
    }
    public bool LipSyncPrepared => LipSyncAdjustments is { Length: > 0 } faces
        && faces.All(animation => animation.PapTrials?.Any(trial => trial.Method is "LipSyncFullFace" or "LipSyncMouthOnly") == true);
    public bool LipSyncExpressionAvailable => PlaybackAnimations is { Length: > 0 } faces && faces.All(animation => animation.IsLipSync);
    public bool IsTested => Animations.Any(HasPlaybackMapping)
        && !Animations.Any(animation => HasPlaybackMapping(animation) && animation.Feedback == AnimationFeedback.NotTested);
    public bool Failed => Animations.Any(animation => animation.Feedback == AnimationFeedback.Failed);
    public bool OfferRetry => IsTested && Failed && RetryIds.Length>0;
    public int DisplayAttempt
    {
        get
        {
            var playable=PlaybackAnimations;
            var pending=playable.Where(a=>a.Feedback==AnimationFeedback.NotTested).ToArray();
            var failed=playable.Where(a=>a.Feedback==AnimationFeedback.Failed).ToArray();
            var current=pending.Length>0 ? pending : failed.Length>0 ? failed : playable;
            return current.Select(a=>FacialConversion.IsFace(a) && !a.IsLipSync && a.FaceAdjustmentCount>0
                ? a.ReviewTestAttempt==0 || a.ExistingTrial ? 0 : a.FaceAdjustment+(a.HadExistingLala?1:0)
                : Math.Max(0,a.ReviewTestAttempt ?? a.Attempt)).DefaultIfEmpty(0).Max();
        }
    }

    public int[] RetryIds => Animations.Where(animation => animation.DisabledLalafell is null && !animation.ConversionSkipped
        && !animation.AlternativesExhausted && FacialConversion.CanCycle(animation)).Select(animation => animation.Id)
        .Concat(IsTested ? Animations.Where(animation => animation.Awaiting && !animation.ConversionSkipped
        && (!animation.AlternativesExhausted || AutomaticConversion.CanRetryVerifiedBody(animation))
        && !animation.FaceUsesVanilla && animation.Feedback == AnimationFeedback.Failed
        && (!FacialConversion.IsFace(animation) || animation.FaceAdjustmentCount==0 && animation.FaceVanillaAvailable != false && !animation.FaceRetargetUnavailable)
        && (animation.ExistingTrial || animation.CandidateIndex + 1 < animation.Candidates.Count
            || AutomaticConversion.CanRetryBodyRetarget(animation) || AutomaticConversion.CanRetryC0201Predictive(animation)
            || AutomaticConversion.CanRetryCompactNormalisation(animation) || AutomaticConversion.CanRetryNativeIdleLoop(animation)
            || AutomaticConversion.CanRetryVerifiedBody(animation)))
        .Select(animation => animation.Id) : []).Distinct().ToArray();

    public void SetFeedback(AnimationFeedback feedback)
    {
        var selected = Animations.Where(a => a.Gender != LalafellGender.Shared).Select(a => a.Gender).ToHashSet();
        var otherWorked = Versions.Any(a => a.Gender != LalafellGender.Shared && !selected.Contains(a.Gender)
            && a.Feedback == AnimationFeedback.Worked);
        foreach (var animation in Animations.Where(HasPlaybackMapping))
        {
            lock (animation)
            {
            // A shared phase already confirmed with the other version stays confirmed.
            if (animation.Gender == LalafellGender.Shared && otherWorked && animation.Feedback == AnimationFeedback.Worked
                && feedback == AnimationFeedback.Failed) continue;
            animation.Feedback = feedback;
            if(feedback==AnimationFeedback.Failed && FacialConversion.IsFace(animation) && !animation.IsLipSync
                && !animation.ExistingTrial && !animation.FaceUsesVanilla && animation.FaceAdjustmentCount>0
                && !animation.FailedFaceMethods.Contains(animation.FaceAdjustment))
                animation.FailedFaceMethods.Add(animation.FaceAdjustment);
            }
        }
    }

    // Exhausting replacement sources can leave a previous mapping in place for this phase.
    internal static bool HasPlaybackMapping(AnimationCase animation) => !animation.SafetyBlocked && animation.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) != true && animation.DisabledLalafell is null && !animation.ConversionSkipped && !animation.RestartConversion && (animation.Awaiting
        || animation.Feedback != AnimationFeedback.NotTested && animation.PapTrials is { Count: > 0 });
}

internal sealed class Review
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PreparationPending { get; set; }
    public int SafetyBlockedCount { get; set; }
    private ModOptionConditions? conditions;

    public ModSession Session { get; set; } = new();
    public List<OptionReport> History { get; set; } = [];
    public VfxAdjustmentState? Vfx { get; set; }
    public SummonAdjustmentState? Summons { get; set; }
    public bool ExpressPartial { get; set; }
    public Dictionary<int, Dictionary<string, string>> DuplicateOriginalRedirects { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal HashSet<(int Option,int Animation)> RecheckedPreparations {get;}=[];
    [System.Text.Json.Serialization.JsonIgnore]
    public ModOptionConditions Conditions => conditions ??= new(Session);

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<(TestOption Option, AnimationCase Animation)> Rows =>
        Session.Options.SelectMany(option => option.Animations.Select(animation => (option, animation)));

    public IEnumerable<(TKey Emote, ReviewTest[] Tests)> GroupTests<TKey>(Func<AnimationCase, TKey> identifyEmote) =>
        Rows.Where(row => LalafellVersions.Enabled(Session, row.Animation)).GroupBy(row => identifyEmote(row.Animation)).Select(emote => (emote.Key,
            emote.GroupBy(row => row.Option).Select(option => new ReviewTest(option.Key, option.Select(row => row.Animation).ToArray())).ToArray()));
}

internal sealed record Conversion(Review Review, AutomaticConversion Writer, FacialConversion? Faces = null)
{
    internal static bool IsOverviewCandidate(AnimationCase animation) => !animation.SafetyBlocked
        && animation.DisabledLalafell is null && !animation.ConversionSkipped && animation.BlockReason is null
        && (animation.HadExistingLala || animation.Candidates.Count > 0 || FacialConversion.IsFace(animation));

    internal static Conversion Overview(Review scanned, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        scanned.PreparationPending = true;
        return new(scanned, new AutomaticConversion(scanned.Session, token, preparationRequired: true));
    }

    internal Conversion PrepareForReview(CancellationToken token,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sampleCompressed = null,
        FacialConversion? faces = null, Action<int, int>? progress = null)
    {
        if (!Review.PreparationPending) return this;
        try
        {
            token.ThrowIfCancellationRequested();
            foreach (var document in Review.Session.Documents)
            {
                token.ThrowIfCancellationRequested();
                if (ModScanner.Hash(ModScanner.ReadDocument(document.Path)) != document.DiskHash)
                    throw new IOException("The mod changed after scanning. Return to the mod browser and scan it again.");
            }
            // Preparation mutates redirect proposals. Keep the overview intact for
            // cancellation/failure and retries; nothing is installed at this point.
            var preparedReview = ExpressStore.Copy(Review);
            return PlanExisting(preparedReview, token, sampleCompressed, faces, progress).PlanRemaining(token, progress);
        }
        finally
        {
            // Only the copied review's new writer can own prepared output.
            // Retain the original review for retries, but release its overview
            // writer even when validation, preparation or cancellation fails.
            Writer.Dispose();
        }
    }

    public static Review Scan(ModEntry mod, CancellationToken token = default, LalafellConversionSettings? genders = null,
        bool safetyList = true)
    {
        var session = ModScanner.Scan(mod.Directory, mod.Name, 1, token, scanCompanionFiles: false, validateRedirectFormat: true);
        session.Started = true;
        session.AutomaticConversion = true;
        session.Round = 1;
        var review = new Review { Session = session };
        foreach (var option in session.Options)
        {
            var sources = CompressedSources(session, option);
            foreach (var animation in option.Animations) AddCompressedSources(animation, sources);
            review.History.Add(new() { OptionId = option.Id, Animations = option.Animations.Select(a => new AnimationReport
                { AnimationId = a.Id, Available = a.Candidates.Select(c => c.Race).ToList() }).ToList() });
        }
        if (genders is not null)
        {
            UpgradeGenders(review, genders);
            review.ExpressPartial = false;
        }
        AnimationSafetyList.Default.Apply(review,safetyList,token);
        return review;
    }

    internal static bool UpgradeGenders(Review review, LalafellConversionSettings settings,
        Func<TestOption, IReadOnlyDictionary<string, string>?>? originals = null)
    {
        var before=review.Rows.Select(row=>(row.Option.Id,row.Animation.Id,row.Animation.Gender)).ToArray();
        var added = LalafellVersions.Expand(review.Session, settings, originals);
        foreach (var option in review.Session.Options)
        {
            var history = review.History.Single(h => h.OptionId == option.Id);
            history.Animations.RemoveAll(entry=>option.Animations.All(a=>a.Id!=entry.AnimationId));
            foreach (var animation in option.Animations.Where(a => history.Animations.All(h => h.AnimationId != a.Id)))
                history.Animations.Add(new() { AnimationId = animation.Id, Available = animation.Candidates.Select(c => c.Race).ToList() });
        }
        if (added > 0) review.ExpressPartial = true;
        return added > 0 || !before.SequenceEqual(review.Rows.Select(row=>(row.Option.Id,row.Animation.Id,row.Animation.Gender)));
    }

    private static Dictionary<string, List<(string Race, string Key, int Order)>> CompressedSources(ModSession session, TestOption option)
    {
        var sources = new Dictionary<string, List<(string Race, string Key, int Order)>>(StringComparer.Ordinal);
        var order = 0;
        foreach (var key in ModScanner.Files(session, option).Select(row => row.Key))
        {
            var race = ModScanner.Race(key);
            if (race is null || !AutomaticConversion.CompressedRetargetModels.Contains(race)) continue;
            var target = ModScanner.Normalize(ModScanner.LalaKey(key));
            if (!sources.TryGetValue(target, out var entries)) sources[target] = entries = [];
            entries.Add((race, key, order++));
        }
        return sources;
    }

    private static void AddCompressedSources(AnimationCase animation, Dictionary<string, List<(string Race, string Key, int Order)>> sources)
    {
        var targets = animation.TargetKeys.Select(ModScanner.Normalize).Distinct(StringComparer.Ordinal);
        foreach (var group in targets.Where(sources.ContainsKey).SelectMany(target => sources[target]).OrderBy(source => source.Order).GroupBy(source => source.Race))
            if (animation.Candidates.All(candidate => candidate.Race != group.Key))
                animation.Candidates.Add(new Candidate { Race = group.Key, SourceKeys = group.Select(source => source.Key).ToList() });
    }

    public static Conversion PlanExisting(Review review, CancellationToken token = default,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sampleCompressed = null, FacialConversion? faces = null,
        Action<int, int>? progress = null)
    {
        var conversion = new Conversion(review, new AutomaticConversion(review.Session, token, sampleCompressed, faces?.NativeGameFile), faces);
        try
        {
        faces?.CheckVanillaTargets(review);
        conversion.PrepareRows(existing: true, progress);
        return conversion;
        }
        catch {conversion.Writer.Dispose();throw;}
    }

    public Conversion PlanRemaining(CancellationToken token = default, Action<int, int>? progress = null)
    {
        try
        {
        PrepareRows(existing: false, progress);
        NoteInitialGenderDifferences();
        VfxConversion.Detect(this, token);
        return this;
        }
        catch {Writer.Dispose();throw;}
    }

    private void PrepareRows(bool existing, Action<int, int>? progress = null)
    {
        var history = Review.History.ToDictionary(report => report.OptionId);
        var rows = Review.Rows.Where(row => row.Animation.HadExistingLala == existing
            && !row.Animation.SafetyBlocked && row.Animation.DisabledLalafell is null && LalafellVersions.Enabled(Review.Session, row.Animation))
            .OrderBy(row => row.Animation.Gender == Review.Session.GenderSettings?.Default ? 0 : 1).ToArray();
        foreach (var option in Review.Session.Options) LinkedGenderPolicy.Initialize(option, Review.Session.GenderSettings);
        for (var index = 0; index < rows.Length; index++)
        {
            var (option, animation) = rows[index];
            progress?.Invoke(index, rows.Length);
            PrepareInitialRow(option, animation, history[option.Id]);
            progress?.Invoke(index + 1, rows.Length);
        }
        FacialConversion.RouteLipTracks(this);
    }

    internal void PrepareInitialRow(TestOption option, AnimationCase animation, OptionReport history, bool cycleLip = false)
    {
        LinkedGenderPolicy.Initialize(option, Review.Session.GenderSettings, new HashSet<int> { animation.VersionFamily });
        var source = animation.LinkedGender == true && !FacialConversion.IsFace(animation)
            && Review.Session.GenderSettings is { LinkVersions: true, Male: true, Female: true } settings && animation.Gender != settings.Default
            ? option.Animations.FirstOrDefault(a => a.VersionFamily == animation.VersionFamily && a.Gender == settings.Default && a.Awaiting)
            : null;
        var original = source is null ? null : JsonSerializer.Deserialize<AnimationCase>(JsonSerializer.Serialize(animation))!;
        Writer.RequiredLinkedMethod = source?.PapTrials;
        Writer.RequiredLinkedSource = source?.PreparedSourceRace;
        try
        {
            if (Faces?.Prepare(this, option, animation, cycle: cycleLip && animation.IsLipSync) != true)
            {
                Writer.Prepare(option, animation, history, firstRound: true);
                if (animation.Awaiting) animation.Attempt = 1;
            }
        }
        finally { Writer.RequiredLinkedMethod = null; Writer.RequiredLinkedSource = null; }
        if (source is not null && (!animation.Awaiting || !LinkedGenderPolicy.SameMethod(source.PapTrials, animation.PapTrials)))
        {
            // Rejected body proposals never changed redirects. Preserve any
            // existing opposite-gender version and its review state.
            var message = animation.Gender + " version needs separate adjustment";
            original!.LinkedGenderNotice = message;
            option.Animations[option.Animations.IndexOf(animation)] = original;
            source.LinkedGenderNotice = message;
        }
    }

    private void NoteInitialGenderDifferences()
    {
        if (Review.Session.GenderSettings is not { LinkVersions: true, Male: true, Female: true } settings) return;
        foreach (var option in Review.Session.Options)
        foreach (var family in option.Animations.Where(a => a.LinkedGender == true && !FacialConversion.IsFace(a)).GroupBy(a => a.VersionFamily))
        {
            var primary = family.FirstOrDefault(a => a.Gender == settings.Default);
            if (primary is null) continue;
            var unsupported = !primary.Awaiting ? primary : family.FirstOrDefault(a => a.Gender != settings.Default
                && (!a.Awaiting || !LinkedGenderPolicy.SameMethod(primary.PapTrials, a.PapTrials)));
            if (unsupported is not null)
                foreach (var a in family) a.LinkedGenderNotice = unsupported.Gender + " version needs separate adjustment";
        }
    }

    internal static Conversion PrepareOne(Review source, int optionId, int animationId, CancellationToken token,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sampleCompressed = null, FacialConversion? faces = null)
    {
        var review = ExpressStore.Copy(source);
        BoneFilterConversion.RestoreUnfiltered(review);
        var option = review.Session.Options.Single(item => item.Id == optionId);
        var animation = option.Animations.Single(item => item.Id == animationId);
        LinkedGenderPolicy.Initialize(option, review.Session.GenderSettings, new HashSet<int> { animation.VersionFamily });
        var result = new Conversion(review, new AutomaticConversion(review.Session, token, sampleCompressed, faces?.NativeGameFile), faces);
        try
        {
        var siblings = option.Animations.Where(item => item.Id == animation.Id
            || animation.VersionFamily != 0 && item.VersionFamily == animation.VersionFamily);
        foreach (var item in siblings.Where(item => !item.SafetyBlocked && LalafellVersions.Enabled(review.Session, item)
            && item.DisabledLalafell is null && !ReviewTest.HasPlaybackMapping(item)
            && (!item.IsLipSync || item.Id == animation.Id)).OrderBy(item => item.Gender == review.Session.GenderSettings?.Default ? 0 : 1).ToArray())
        {
            result.PrepareInitialRow(option, item, review.History.Single(report => report.OptionId == optionId), cycleLip: true);
        }
        FacialConversion.RouteLipTracks(result);
        result.NoteInitialGenderDifferences();
        return result;
        }
        catch {result.Writer.Dispose();throw;}
    }

    internal static Conversion PlanExpressRemainder(Review source, CancellationToken token,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sampleCompressed, FacialConversion faces,
        Action<int, int, AnimationCase>? progress = null)
    {
        var review = ExpressStore.Copy(source);
        // Lip routing can replace previously prepared body PAPs. Route from the
        // verified unfiltered baseline; every caller reapplies saved filters
        // before committing, so resetting a filter can still undo it later.
        BoneFilterConversion.RestoreUnfiltered(review);
        faces = faces.ForPreparation(token);
        var result = new Conversion(review, new AutomaticConversion(review.Session, token, sampleCompressed, faces.NativeGameFile), faces);
        try
        {
        var pending = review.Rows.Where(row => !ReviewTest.HasPlaybackMapping(row.Animation)
            && !row.Animation.SafetyBlocked && row.Animation.DisabledLalafell is null && row.Animation.BlockReason is null && LalafellVersions.Enabled(review.Session, row.Animation))
            .OrderBy(row => row.Animation.Gender == review.Session.GenderSettings?.Default ? 0 : 1).ToArray();
        for (var index = 0; index < pending.Length; index++)
        {
            var (option, animation) = pending[index];
            token.ThrowIfCancellationRequested();
            progress?.Invoke(index, pending.Length, animation);
            result.PrepareInitialRow(option, animation, review.History.Single(h => h.OptionId == option.Id));
            progress?.Invoke(index + 1, pending.Length, animation);
        }
        FacialConversion.RouteLipTracks(result);
        result.NoteInitialGenderDifferences();
        VfxConversion.Detect(result, token);
        review.ExpressPartial = false;
        faces.ClearPreparationCache();
        return result;
        }
        catch {result.Writer.Dispose();throw;}
        finally {faces.ClearPreparationCache();}
    }

    public static Conversion Retry(Review current, int optionId, IReadOnlyCollection<int> animationIds, CancellationToken token = default,
        Func<byte[], DiagnosticPap, CancellationToken, byte[]?>? sampleCompressed = null, FacialConversion? faces = null,
        bool vanillaFace = false, ExpressionConversion? expressions = null, bool? lipSyncFullFace = null,
        LipSyncAdjustment? lipSyncAdjustment = null, IReadOnlyDictionary<int, AnimationCase>? linkedMethods = null,
        AutomaticConversion? stagedSource = null, int? lipSyncConversionType = null, bool? lipSyncResumeAfterChat = null)
    {
        if (lipSyncConversionType is not null and not (1 or 2)) throw new UserNoticeException("Choose lip-sync conversion Type 1 or Type 2.");
        lipSyncAdjustment?.Validate();
        var review = ExpressStore.Copy(current);
        BoneFilterConversion.RestoreUnfiltered(review);
        var option = review.Session.Options.Single(row => row.Id == optionId);
        var modeChange = lipSyncFullFace is not null || lipSyncAdjustment is not null || lipSyncConversionType is not null || lipSyncResumeAfterChat is not null;
        var requested = option.Animations.Where(animation => animationIds.Contains(animation.Id)).ToArray();
        if (modeChange)
        {
            // Older reviews can label the usable vanilla-named faces as ordinary
            // expressions and expose only invalid aliases in the lip-sync row.
            // Refresh detection, then follow the requested performance/gender to
            // its supported siblings rather than retrying those obsolete IDs.
            var families = requested.Where(FacialConversion.IsFace).SelectMany(animation => animation.TargetKeys
                .Select(key => (animation.Gender, Library: Path.GetFileNameWithoutExtension(ModScanner.Normalize(key)))))
                .ToHashSet();
            faces?.CheckVanillaTargets(review);
            requested = option.Animations.Where(animation => animation.IsLipSync && animation.TargetKeys.Any(key =>
                families.Contains((animation.Gender, Path.GetFileNameWithoutExtension(ModScanner.Normalize(key)))))).ToArray();
        }
        var animations = option.Animations.Where(animation => animation.DisabledLalafell is null && !animation.ConversionSkipped
            && requested.Contains(animation)).ToArray();
        // Discovery already removed unsupported/skipped aliases. Prepare every
        // supported face variant, including ones with no existing Lalafell file.
        // Preferring only prepared variants here left newly discovered faces out.
        if (modeChange && animations.Length == 0)
            throw new UserNoticeException("This lip sync has no supported Lalafell face variants to prepare. Your previous version is unchanged.");
        if (lipSyncAdjustment is not null && (animations.Length == 0 || animations.Any(animation => !animation.IsLipSync)))
            throw new UserNoticeException("Choose a lip-sync animation to adjust.");
        var history = review.History.Single(h => h.OptionId == optionId);
        history.Attempts.Add(new()
        {
            Round = review.Session.Round++,
            Sources = animations.Select(animation => new SourceReport { AnimationId = animation.Id, Attempt = animation.Attempt,
                Result = animation.Feedback.ToString(), PapContentFingerprint = animation.PapContentFingerprint }).ToList(),
        });
        var writer = new AutomaticConversion(review.Session, token, sampleCompressed, faces?.NativeGameFile);
        var conversion = new Conversion(review, writer, faces);
        try
        {
            if (stagedSource is not null) writer.ImportStaged(stagedSource);
            var sources = CompressedSources(review.Session, option);
            foreach (var animation in animations)
            {
                var linkedSource = linkedMethods?.GetValueOrDefault(animation.VersionFamily);
                if (linkedSource is not null)
                {
                    writer.RequiredLinkedMethod = linkedSource.PapTrials;
                    writer.RequiredLinkedSource = FacialConversion.IsFace(animation) ? null : linkedSource.PreparedSourceRace;
                    animation.CandidateIndex = -1;
                    if (FacialConversion.IsFace(animation) && !animation.IsLipSync && !vanillaFace)
                    {
                        animation.FaceAdjustment = -1;
                        animation.ExistingTrial = false;
                        animation.FaceUsesVanilla = true;
                        animation.FailedFaceMethods = Enumerable.Range(0, Math.Max(animation.FaceAdjustmentCount, linkedSource.FaceAdjustment + 1))
                            .Where(m => m != linkedSource.FaceAdjustment).ToList();
                    }
                }
                animation.ReviewTestAttempt=(animation.ReviewTestAttempt ?? animation.Attempt)+1;
                if (animation.IsLipSync && lipSyncConversionType is { } conversionType) animation.LipSyncConversionType = conversionType;
                if (animation.IsLipSync && lipSyncResumeAfterChat is { } resume) animation.LipSyncResumeAfterChat = resume;
                if (animation.IsLipSync && linkedSource is not null) animation.LipSyncConversionType = linkedSource.LipSyncConversionType;
                if (animation.IsLipSync && linkedSource is not null) animation.LipSyncResumeAfterChat = linkedSource.LipSyncResumeAfterChat;
                var previousLipSyncMode = animation.LipSyncFullFace;
                if (animation.IsLipSync) lipSyncAdjustment?.Apply(animation);
                if (animation.IsLipSync && lipSyncFullFace is { } fullFace) animation.LipSyncFullFace = !animation.MouthOnlyLipSync && fullFace;
                if (faces?.Prepare(conversion, option, animation, cycle: true, vanilla: vanillaFace) == true)
                {
                    if (animation.FaceRetargetUnavailable) animation.LipSyncFullFace = previousLipSyncMode;
                    continue;
                }
                AddCompressedSources(animation, sources);
                writer.Prepare(option, animation, history, firstRound: false);
                animation.Attempt++;
                if (!animation.Awaiting) animation.Feedback = AnimationFeedback.Failed;
            }
            writer.RequiredLinkedMethod = null;
            writer.RequiredLinkedSource = null;
            if (linkedMethods is not null)
                foreach (var animation in animations)
                {
                    var source = linkedMethods.GetValueOrDefault(animation.VersionFamily);
                    if (animation.IsLipSync && animation.FaceRetargetUnavailable)
                        throw new UserNoticeException(animation.Status + " Your previous version is unchanged.");
                    if (source is null || !animation.Awaiting || animation.FaceRetargetUnavailable
                        || !LinkedGenderPolicy.SameMethod(source.PapTrials, animation.PapTrials)
                        || animation.IsLipSync && (animation.LipSyncFullFace != source.LipSyncFullFace
                            || animation.LipSyncConversionType != source.LipSyncConversionType
                            || animation.LipSyncResumeAfterChat != source.LipSyncResumeAfterChat
                            || LipSyncAdjustment.From(animation) != LipSyncAdjustment.From(source)))
                        throw new UserNoticeException("The same conversion method is unavailable for this gender.");
                }
            if ((lipSyncFullFace is not null || lipSyncAdjustment is not null || lipSyncConversionType is not null || lipSyncResumeAfterChat is not null)
                && animations.Any(animation => animation.IsLipSync && !animation.ConversionSkipped && animation.FaceRetargetUnavailable))
                throw new UserNoticeException(animations.First(animation => animation.IsLipSync && !animation.ConversionSkipped && animation.FaceRetargetUnavailable).Status
                    + " Your previous version is unchanged.");
            expressions?.Reapply(conversion, option, animations);
            FacialConversion.RouteLipTracks(conversion);
            LinkedGenderPolicy.ClearResolvedNotices(option, animations);
            return conversion;
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }
}
