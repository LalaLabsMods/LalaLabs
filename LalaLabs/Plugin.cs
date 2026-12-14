using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LalaTrainer.Core;
using LalaTrainer.Runtime;

namespace LalaLabs;

public sealed partial class Plugin : IDalamudPlugin
{
    private enum Screen { Welcome, Browse, Analyse, Rescan, Plan, Convert, VerifyExisting, Review, ExpressSetup, ExpressReview, ExpressStop, Introduction, QuickGuide, LivePose, ManualLip, SummonDiagnostics, SummonReport, ExpressionStudio, CreateMod, CreatingMod, QuickEmotes, QuickEmoteSettings }
    private sealed record Stage(string Label, float Progress, long Started, Task Work, Action Finish, Screen OnError)
    {
        public long Shown { get; set; }
        public bool WaitForDisplay { get; init; }
        public Action? Abandon {get;init;}
        public long Created { get; } = Stopwatch.GetTimestamp();
    }
    private static readonly Vector4 Muted = new(.67f, .75f, .77f, 1);
    private static readonly Vector4 Amber = new(1f, .78f, .48f, 1);
    private static readonly Vector4 Ink = new(.07f, .11f, .12f, 1);
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly ITextureProvider textures;
    private readonly Penumbra penumbra;
    private readonly Backups backups;
    private readonly ConversionHistory conversionHistory;
    private readonly CommunityConversions communityConversions;
    private readonly CompatibilityPolicy compatibilityPolicy;
    private readonly Emotes emotes;
    private readonly FacialConversion facialConversion;
    private readonly ExpressionConversion expressionConversion;
    private readonly BoneFilterConversion boneFilters;
    private readonly Playback playback;
    private readonly Action<string> onModAdded;
    private readonly ConcurrentDictionary<string, DateTime> added = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<AnimationCase, EmoteDisplay> labels = [];
    private readonly object drawGate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly BackgroundWork backgroundWork = new();
    private volatile bool stopping;
    private Task? diskWork;
    private bool diskWorkIsWriting;
    private bool commandRegistered;
    private readonly PluginOwnership ownership;
    private UiFonts? fonts;
    private bool fontSetupAttempted;
    private long nextFontAttempt;
    private ModEntry? selected;
    private Review? review;
    private Conversion? plan;
    private Screen screen;
    private Stage? stage;
    private Stage? finishingStage;
    private Task<string>? testing;
    private CancellationTokenSource? testToken;
    private Task<ModEntry?>? selectedModCheck;
    private long nextSelectedModCheck;
    private bool visible;
    private bool focusSearch;
    private bool reloadPending;
    private bool restorePending;
    private long nextPreviewCleanup;
    private string search = "";
    private string notice = "";

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework, IPluginLog log, IDataManager data,
        ITextureProvider textures, IObjectTable objects, IPlayerState playerState, ICondition conditions, IUnlockState unlocks, IChatGui chat
        )
    {
        this.pi = pi;
        this.commands = commands;
        this.framework = framework;
        this.log = log;
        this.textures = textures;
        pluginUpdates = new(pi.Manifest.AssemblyVersion,
            async () => (await pi.CheckForUpdateAsync().ConfigureAwait(false))?.Version, enabled: !pi.IsDev);
        penumbra = new(pi, backgroundWork);
        var config = pi.GetPluginConfigDirectory();
        InitializeQuickEmotes(config);
        changelogReadPath=Path.Combine(config,"changelog-read.json");
        changelogRead=ChangelogReadState.Load(changelogReadPath);
        ownership=new(config);
        expressStore = new(config,sessionOnly:true);
        manualLipGame = path => data.GetFile(path)?.Data;
        vfxLibraryStore=new(config);
        expressFaces = token => new(path => data.GetFile(path)?.Data, token, SampleCompressedFace);
        dockLayoutPath = Path.Combine(config, "dock-layout.json");
        windowSizePath = Path.Combine(config, "window-size.json");
        LoadWindowSize();
        botAppearancePath = Path.Combine(config, "bot-appearance.json");
        LoadBotAppearance();
        themePath = Path.Combine(config, "theme.json");
        LoadTheme();
        playbackSettingsPath = Path.Combine(config, "playback-settings.json");
        LoadPlaybackSettings();
        backups = new(config)
        {
            PmpBackupsEnabled = () => playbackSettings.BackupModsAsPmp
                && (modBatch is null || PmpBackups.AllowedForRun(batchPmpModCount)),
            PmpProgress = (done, total) =>
            {
                Volatile.Write(ref samplingProgress, $"Backing up original mod (.pmp) · {(float)done / Math.Max(1, total):P0}");
                Volatile.Write(ref samplingFraction, (float)done / Math.Max(1, total));
            },
        };
        supportDiagnostics = new(config);
        diagnosticGameFile = path => data.GetFile(path)?.Data;
        livePosePreviews = new(config);
        conversionHistory = new(config, backups);
        communityConversions = new(config);
        supporterMembership = new(config);
        compatibilityPolicy = new(config, () => ownership.IsCurrent);
        emotes = new(data);
        expressionLibrary=new(config);
        studioFavourites=expressionLibrary.LoadFavourites();
        facialConversion = new(path => data.GetFile(path)?.Data, lifetime.Token, SampleCompressedFace);
        expressionConversion = new(path => data.GetFile(path)?.Data, ExpressionChoices, lifetime.Token, SampleVanillaExpression, SampleCompressedFace);
        var motionLoops = new Lazy<Dictionary<string, bool>>(() => data.GetExcelSheet<Lumina.Excel.Sheets.MotionTimeline>()
            .GroupBy(row => row.Filename.ToString(), StringComparer.Ordinal)
            .Where(group => group.Key.Length > 0 && group.Select(row => row.IsLoop).Distinct().Count() == 1)
            .ToDictionary(group => group.Key, group => group.First().IsLoop, StringComparer.Ordinal));
        boneFilters = new(path => data.GetFile(path)?.Data, SampleBoneFilter,
            name => motionLoops.Value.TryGetValue(name, out var looping) ? looping : null);
        playback = new(penumbra, framework, objects, playerState, conditions, unlocks, chat, path => data.GetFile(path)?.Data);
        playback.DiagnosticsEnabled = () => playbackSettings.EnableDiagnosticsCapture;
        onModAdded = OnModAdded;
        try
        {
            pi.GetIpcSubscriber<string, object>("Penumbra.ModAdded").Subscribe(onModAdded);
            pi.GetIpcSubscriber<string, object>("Penumbra.ModDeleted").Subscribe(QuickModRemoved);
            pi.GetIpcSubscriber<string,string,object>("Penumbra.ModMoved").Subscribe(QuickModMoved);
            pi.GetIpcSubscriber<object>("Penumbra.Initialized").Subscribe(InvalidateQuickMods);
            pi.GetIpcSubscriber<object>("Penumbra.Disposed").Subscribe(InvalidateQuickMods);
            pi.GetIpcSubscriber<object>("Penumbra.Initialized").Subscribe(InvalidatePenumbraStatus);
            pi.GetIpcSubscriber<object>("Penumbra.Disposed").Subscribe(InvalidatePenumbraStatus);
            pi.GetIpcSubscriber<string, bool, object>("Penumbra.ModDirectoryChanged").Subscribe(OnPenumbraDirectoryChanged);
            commandRegistered = commands.AddHandler("/lalalabs", new CommandInfo((_, _) => Open()) { HelpMessage = "Open LalaLabs, the Lalafell emote converter." });
            if(!commandRegistered)
                throw new InvalidOperationException("Another LalaLabs instance already owns /lalalabs. Disable either the development copy or the installed copy, then reload the remaining one. If a previous copy failed to unload, restart the game.");
            ownership.Claim();
            if (backups.StorageLocations.Error is not null) { settingsOpen = true; RetryBackupRecovery(); }
            pi.UiBuilder.Draw += Draw;
            pi.UiBuilder.OpenMainUi += Open;
            pi.UiBuilder.OpenConfigUi += OpenSettings;
            pi.UiBuilder.HideUi += CancelPreview;
            framework.Update += MaintainPreview;
            _ = backgroundWork.Start(() => Task.Run(() => supporterMembership.Run(lifetime.Token)));
            var token = lifetime.Token;
            _ = backgroundWork.Start(() => Task.Run(async () =>
            {
                try
                {
                    // Restore history must not be read from an unresolved folder
                    // or terminate the community counter during startup recovery.
                    while (backups.StorageLocations.Error is not null || Volatile.Read(ref backupFolderMove) is not null)
                        await Task.Delay(500, token).ConfigureAwait(false);
                    await communityConversions.Run(conversionHistory,
                        ex => log.Debug(ex, "LalaLabs could not sync the community count"), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) { log.Warning(ex, "LalaLabs could not start the community count"); }
            }, token));
            if (IntroductionSetup.NeedsStudioWelcome(playbackSettings) || !playbackSettings.IntroductionCompleted) StartIntroduction(replay: false);
            else if (playbackSettings.StartMinimised)
            {
                MinimiseToDock();
                visible = true;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Open()
    {
        lock (drawGate)
        {
            if (stopping) return;
            if ((IntroductionSetup.NeedsStudioWelcome(playbackSettings) || !playbackSettings.IntroductionCompleted) && introductionWrite is null && stage is null)
                StartIntroduction(replay: false);
            InvalidatePenumbraStatus();
            dockOperationComplete = false;
            docked = false;
            visible = true;
        }
    }

    private void OpenSettings()
    {
        lock (drawGate)
        {
            if (stopping || introductionWrite is not null) return;
            Open();
            helpOpen = false;
            changelogOpen = false;
            settingsOpen = true;
            RefreshBackupInventory();
        }
    }

    private void Browse()
    {
        browseConvertedOnly = false;
        Browse(forceRecheck: false);
    }

    private void BrowseConverted()
    {
        browseConvertedOnly = true;
        search = "";
        Browse(forceRecheck: false);
    }

    private void ReturnToMods() => Browse(forceRecheck: false, minimumScanSeconds: ReturnScanMinimumSeconds);

    private void Browse(bool forceRecheck, double minimumScanSeconds = BrowserScanMinimumSeconds)
    {
        if(expressQueue is not null){screen=Screen.ExpressStop;return;}
        EndTest();
        ClearModBatch();
        ClearModTestSettings();
        browserRestoreMod = null;
        backupManager = null;
        selected = null;
        plan?.Writer.Dispose();
        plan = null;
        review = null;
        planSummary = null;
        reviewSummary = null;
        ClearReviewRendering();
        labels.Clear();
        screen = Screen.Browse;
        notice = "";
        notification = null;
        focusSearch = true;
        if (PenumbraStatus == Readiness.Ready) StartBrowserLoad(forceRecheck, minimumScanSeconds);
    }

    private void Choose(ModEntry mod)
    {
        if(expressQueue is not null){screen=Screen.ExpressStop;return;}
        RequirePenumbraReady(mod);
        if (mod.IsMissing())
        {
            ReturnAfterModRemoval(mod);
            return;
        }
        if ((File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose a mod stored directly in the Penumbra folder.");
        selected = mod;
        ClearModTestSettings();
        vfxPanelExpanded = summonPanelExpanded = false;
        showPlanDetails = showAllPlanEmotes = false;
        openReviewDetails.Clear();
        labels.Clear();
        reloadPending = false;
        restorePending = false;
        notice = "";
        notification = null;
        // Discovery can include archived recovery records on a slow drive.
        // Always perform it inside the background stage, including new mods.
        {
            screen = Screen.Analyse;
            var token = OperationToken;
            StartStage("Checking the saved conversion…", .25f, RunDisk(() =>
            {
                var saved = InspectSavedInstallWithReload(mod, token);
                if (saved.Review is { } savedReview)
                {
                    if (saved.State == SavedInstallState.Current) backups.EnsurePmp(mod, token);
                    UpgradeReviewGender(mod, savedReview);
                    facialConversion.ForPreparation(token).CheckVanillaTargets(savedReview);
                    using var inspection=new AutomaticConversion(savedReview.Session,token);
                    VfxConversion.Detect(new(savedReview,inspection), token);
                }
                if (saved.State is SavedInstallState.Original or SavedInstallState.ManagedRestored)
                {
                    conversionHistory.Load(token);
                    backups.DetachInstall(mod, saved.State, token);
                }
                return saved;
            }, writes: true), saved =>
            {
                if (saved.State is SavedInstallState.Original or SavedInstallState.New or SavedInstallState.ManagedRestored)
                {
                    if (saved.State == SavedInstallState.Original) browser.SavedStatuses.Remove(mod.Key);
                    AnalyseMod(mod);
                    return;
                }

                if (saved.State == SavedInstallState.Changed)
                {
                    browser.SavedStatuses.Remove(mod.Key);
                    screen = Screen.Rescan;
                    return;
                }

                restorePending = saved.State == SavedInstallState.RestorePending;
                review = saved.Review;
                if (!restorePending && review is { } blockedReview && PreparationRecheck.Needed(blockedReview))
                {
                    RecheckPreparationBlocks(blockedReview);
                    return;
                }
                if (!restorePending && review is { ExpressPartial: true } partial)
                {
                    PrepareRemainingAnimations(partial);
                    return;
                }
                screen = Screen.Review;
                if (review is null) notice = restorePending ? "Restore is pending. Use Restore Original Mod to finish."
                    : "A backup is available for this mod. Restore it before starting another conversion.";
            }, Screen.Browse);
        }
    }

    private void AnalyseMod(ModEntry mod, bool changed = false)
    {
        RequirePenumbraReady(mod);
        screen = Screen.Analyse;
        var token = OperationToken;
        StartStage("Analysing mod…", .15f, RunDisk(() =>
        {
            var scanned = Conversion.Scan(mod, token, playbackSettings.LalafellConversion,playbackSettings.EnableSafetyList);
            if (changed)
            {
                conversionHistory.Load(token);
                backups.DetachInstall(mod, SavedInstallState.Changed, token);
            }
            return scanned;
        }, writes: changed), scanned =>
        {
            plan = Conversion.Overview(scanned, token);
            review = scanned;
            planSummary = null;
            screen = Screen.Plan;
        }, changed ? Screen.Rescan : Screen.Browse);
    }

    private void DrawRescan()
    {
        PadPlan(20);
        DrawMascot(MascotExpression.NeedsReview, .67f);
        Heading("Mod files have changed");
        if (selected is not { } mod) return;
        CenterModName(mod.Name, mod);
        PadPlan(12);
        DrawWarningBar("Scan the installed files again. Any earlier backup will be kept in LalaLabs.");
        PadPlan(16);
        ImGui.BeginDisabled(PenumbraStatus != Readiness.Ready);
        try
        {
            if (DrawPlanPrimary("Scan current files")) Run(() => AnalyseMod(mod, changed: true));
        }
        finally { ImGui.EndDisabled(); }
        PadPlan(8);
        if (DrawCenteredLink("Back to mods", FontAwesomeIcon.ChevronLeft)) Run(ReturnToMods);
    }

    private void StartStage<T>(string label, float progress, Task<T> task, Action<T> finish, Screen onError)
    {
        dockOperationComplete = false;
        Volatile.Write(ref samplingProgress, "");
        Volatile.Write(ref samplingFraction, -1);
        stage = new(label, progress, finishingStage?.Started ?? Stopwatch.GetTimestamp(), task,
            () => finish(task.GetAwaiter().GetResult()), onError) { Shown = finishingStage?.Shown ?? 0,
                Abandon=()=>{if(task.IsCompletedSuccessfully&&task.Result is Conversion unused)unused.Writer.Dispose();} };
    }

    private void ReportScanProgress(int completed, int total)
    {
        Volatile.Write(ref samplingProgress, $"Checking animations · {completed} of {total}");
        Volatile.Write(ref samplingFraction, (float)completed / Math.Max(1, total));
    }

    private Task<T> RunDisk<T>(Func<T> work, bool writes = false)
    {
        if(writes&&backupOperation is {IsCompleted:false})throw new UserNoticeException("Wait for the backup operation to finish before making more changes.");
        var token = OperationToken;
        var task = backgroundWork.Start(() => Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            token.ThrowIfCancellationRequested();
            return work();
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        diskWork = task;
        diskWorkIsWriting = writes;
        return task;
    }
    private Task<T> RunPrepared<T>(Conversion conversion,Func<T> work,bool writes=false)
    {
        try
        {
            var task=RunDisk(work,writes);
            _=task.ContinueWith(done=>{if(!done.IsCompletedSuccessfully)conversion.Writer.Dispose();},
                CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return task;
        }
        catch {conversion.Writer.Dispose();throw;}
    }

    private Task<bool> ReloadOnFramework(ModEntry mod,bool restored=false)
    {
        var token = lifetime.Token;
        return framework.RunOnTick(() =>
        {
            token.ThrowIfCancellationRequested();
            RequirePenumbraReady(mod);
            if(restored)
            {
                lock(drawGate)
                {
                    if(selected?.Key==mod.Key)
                    {review=null;plan?.Writer.Dispose();plan=null;reviewSummary=null;if(stage is null)screen=Screen.Browse;}
                }
            }
            penumbra.Reload(mod);
            return true;
        }, cancellationToken: token).WaitAsync(token);
    }

    private void Apply(Conversion conversion, bool retry, bool existingOnly = false, Action<Review>? afterApply = null,
        bool reapplyAdjustments = true, bool recordConversion = true,Action? beforeCommit=null)
    {
        var mod = selected!;
        RequirePenumbraReady(mod);
        EndTest();
        notice = "";
        var failScreen = retry ? Screen.Review : Screen.Plan;
        screen = existingOnly ? Screen.VerifyExisting : Screen.Convert;
        if (conversion.Review.PreparationPending)
        {
            var token = OperationToken;
            StartStage("Checking and preparing animations…", .3f, RunDisk(() => conversion.PrepareForReview(token,
                RetargetPredictivePap, facialConversion.ForPreparation(token), ReportScanProgress)), prepared =>
            {
                plan = prepared;
                review = prepared.Review;
                planSummary = null;
                Apply(prepared, retry, existingOnly, afterApply, reapplyAdjustments, recordConversion,beforeCommit);
            }, failScreen);
            return;
        }
        StartStage(existingOnly ? "Preparing your test…" : "Backing up original files…", .22f, RunPrepared(conversion,() =>
        {
            RequirePenumbraReady(mod);
            if (reapplyAdjustments)
            {
                ConversionAdjustments.Reapply(conversion, OperationToken, ReapplyEffectiveBoneFilters);
            }
            backups.Prepare(mod, conversion, OperationToken);
            return conversion;
        }, writes: true), prepared => StartStage(existingOnly ? "Checking existing animations…" : "Creating Lalafell animation files…", .62f, RunPrepared(prepared,() =>
        {
            RequirePenumbraReady(mod);
            var changed = prepared.Writer.Write(() => {RequirePenumbraReady(mod);beforeCommit?.Invoke();});
            try { backups.SaveReview(mod, prepared.Review); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogOperationFailure(ex, "LalaLabs converted the mod but could not save its review");
            }
            if (changed && recordConversion)
            {
                try { conversionHistory.Record(mod); }
                catch (Exception ex) { LogOperationFailure(ex, "LalaLabs could not save the conversion count"); }
            }
            return prepared.Review;
        }, writes: true), applied =>
        {
            CarryLipSyncDrafts(review, applied);
            review = applied;
            plan = null;
            planSummary = null;
            Reload(mod, existingOnly, ready =>
            {
                if (afterApply is not null) afterApply(ready);
                else if (ready.Rows.Where(r => r.Animation.LinkedGender == true).Select(r => r.Animation.LinkedGenderNotice).FirstOrDefault(n => n is not null) is { } linkedNotice)
                    Notify(linkedNotice + ". Unlink this animation to adjust that version separately.", FontAwesomeIcon.ExclamationTriangle);
            });
        }, failScreen), failScreen);
    }

    private void Reload(ModEntry mod, bool existingOnly = false, Action<Review>? afterReload = null)
    {
        screen = existingOnly ? Screen.VerifyExisting : Screen.Convert;
        reloadPending = true;
        StartStage(existingOnly ? "Getting ready to test…" : "Reloading mod in Penumbra…", .92f, ReloadOnFramework(mod), _ =>
        {
            reloadPending = false;
            screen = Screen.Review;
            if (review is { } ready) afterReload?.Invoke(ready);
        }, Screen.Review);
    }

    private void Restore() => Restore(selected!, fromBrowser: false);

    private void Restore(ModEntry mod, bool fromBrowser)
    {
        RequirePenumbraReady(mod);
        var errorScreen = fromBrowser ? Screen.Browse : Screen.Review;
        selected = mod;
        EndTest();
        screen = Screen.Convert;
        notice = "";
        restorePending = true;
        StartStage("Restoring original mod…", .48f, RunDisk(() =>
        {
            RequirePenumbraReady(mod);
            backups.RestoreAvailable(mod,OperationToken);
            return true;
        }, writes: true), _ =>
        {
            review = null;
            plan = null;
            reloadPending = false;
            StartStage("Reloading original mod…", .92f, ReloadManagedAsync(mod), _ =>
                {
                    restorePending = false;
                    if (modBatch is not null)
                    {
                        modBatch.Remove(mod);
                        batchSummary = reviewSummary = null;
                        selected = modBatch.Items.FirstOrDefault()?.Mod;
                        review = modBatch.Items.FirstOrDefault()?.Review;
                        screen = Screen.Review;
                        if (modBatch.Items.Count == 0) ReturnToMods();
                    }
                    else ReturnToMods();
                    Notify("Available LalaLabs changes restored. Other edits and backups were kept.", FontAwesomeIcon.CheckCircle);
                }, errorScreen);
        }, errorScreen);
    }

    private void Retry(TestOption option, int[] animationIds, bool vanillaFace = false, bool? lipSyncFullFace = null, int? lipSyncConversionType = null, bool? lipSyncResumeAfterChat = null, LipSyncAdjustment? lipSyncAdjustment = null)
    {
        if (!vanillaFace && lipSyncFullFace is null && lipSyncConversionType is null && lipSyncResumeAfterChat is null && lipSyncAdjustment is null && activeReviewTest is { } failedTest
            && testing is null && reviewPlaybackNote is not null && review is { } failedReview && selected is { } failedMod)
            RecordDiagnosticResult(failedMod, failedReview, failedTest, false);
        ActivateBatchOption(option);
        RequirePenumbraReady(selected);
        if (lipSyncAdjustment is not null && !supporterMembership.Latest.Active)
            throw new LalaTrainer.Core.UserNoticeException("Ko-Fi membership is required for advanced adjustments.");
        EndTest();
        var current = review!;
        var token = OperationToken;
        var linkingTest = new ReviewTest(option, option.Animations.Where(a => animationIds.Contains(a.Id)).ToArray());
        var linkedFollowUp = LinkedRetry(linkingTest, vanillaFace, lipSyncFullFace, lipSyncAdjustment);
        screen = Screen.Convert;
        StartStage(vanillaFace ? "Preparing vanilla expression…" : "Preparing the next adjustment…", .14f,
            RunDisk(() =>
            {
                if (lipSyncAdjustment is not null && !supporterMembership.Latest.Active)
                    throw new LalaTrainer.Core.UserNoticeException("Ko-Fi membership is required for advanced adjustments.");
                return Conversion.Retry(current, option.Id, animationIds, token, RetargetPredictivePap, facialConversion.ForPreparation(token), vanillaFace, expressionConversion.ForPreparation(token), lipSyncFullFace,
                    lipSyncAdjustment: lipSyncAdjustment, lipSyncConversionType: lipSyncConversionType, lipSyncResumeAfterChat: lipSyncResumeAfterChat);
            }), replacement =>
            {
                if (lipSyncAdjustment is not null && !supporterMembership.Latest.Active)
                    throw new LalaTrainer.Core.UserNoticeException("Ko-Fi membership is required for advanced adjustments.");
                if (lipSyncFullFace is not null || lipSyncConversionType is not null || lipSyncResumeAfterChat is not null || lipSyncAdjustment is not null)
                {
                    // A mode change can replace obsolete face IDs with supported
                    // siblings. Retry has already validated that complete result;
                    // do not reject it using the old row's alternative-fix IDs.
                    Apply(replacement, retry: true, afterApply: linkedFollowUp);
                    return;
                }
                var updated = replacement.Review.Session.Options.Single(row => row.Id == option.Id);
                var faceOnly = updated.Animations.Where(animation => animationIds.Contains(animation.Id)).All(FacialConversion.IsFace);
                if (faceOnly && !replacement.Writer.PreparedAssetPaths.Any())
                {
                    replacement.Writer.Dispose();
                    review = RetryResolution.RejectUnpreparedFaceRetry(current,replacement.Review,option.Id,animationIds);
                    reviewSummary = null;
                    screen = Screen.Review;
                    notice = "";
                    Notify(updated.Animations.Any(animation => animationIds.Contains(animation.Id) && animation.IsLipSync)
                        ? "This lip-sync adjustment could not be prepared. Your previous version is unchanged."
                        : "No further adjustment is available for these face variants. You can use the vanilla expression.",
                        FontAwesomeIcon.ExclamationTriangle);
                    return;
                }
                if (!updated.Animations.Any(animation => animationIds.Contains(animation.Id) && animation.Awaiting))
                {
                    replacement.Writer.Dispose();
                    // A failed preparation is not committed. Keep the last applied mapping
                    // until the user explicitly chooses a row-level revert action.
                    var previous = current.Session.Options.Single(row => row.Id == option.Id);
                    var exhausted = previous.Animations.Where(animation => animationIds.Contains(animation.Id)).ToArray();
                    foreach (var animation in exhausted) lock (animation) animation.AlternativesExhausted = true;
                    review = current;
                    screen = Screen.Review;
                    notice = "";
                    Feedback(new(previous, exhausted), AnimationFeedback.Failed);
                    Notify("No alternatives available for this test", FontAwesomeIcon.ExclamationTriangle);
                }
                else Apply(replacement, retry: true, afterApply: linkedFollowUp);
            }, Screen.Review);
    }

    // This is called from the conversion worker. Only Havok object access runs on the framework thread.
    private (int[] Bones, object?[] Poses) SampleVanillaExpression(byte[] bytes, string name, byte[] skeleton, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = PapInspector.InspectDiagnostic(bytes);
        if (bytes.Length > 8 * 1024 * 1024 || info.DeclaredModel is not ("C1101" or "C1201") || info.ModelType != 0 || info.Variant != 0
            || info.PapAnimationCount is < 1 or > 128 || info.PapAnimationCount != info.Motions.Count
            || info.InfoOffset < 26 || (long)info.InfoOffset + info.PapAnimationCount * 40 > info.HavokOffset
            || info.HavokOffset >= info.TimelineOffset || info.TimelineOffset > bytes.Length - 12)
            throw new InvalidDataException("Unsupported vanilla expression file.");
        var matches = Enumerable.Range(0, info.PapAnimationCount).Where(index =>
            System.Text.Encoding.ASCII.GetString(bytes, info.InfoOffset + index * 40, 32).TrimEnd('\0') == name).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("The selected vanilla expression could not be identified.");
        var rig = PapInspector.ReadFaceRig(skeleton);
        var offset = skeleton.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        var sampled = framework.RunOnTick(() => PapSampling.SampleExpression(bytes, info, matches[0], skeleton, offset, token),
            cancellationToken: token).GetAwaiter().GetResult();
        if (!sampled.Reference.Names.SequenceEqual(rig.Names) || !sampled.Reference.Parents.SequenceEqual(rig.Parents))
            throw new InvalidDataException("The expression's loaded face skeleton did not match.");
        return (sampled.Bones, sampled.Poses);
    }

    private (object?[] Poses, int[] Bones) SampleCompressedFace(byte[] bytes, DiagnosticPap info, byte[] skeleton, CancellationToken token)
    {
        var rig = PapInspector.ReadFaceRig(skeleton);
        var resident = info.ModelType == 3;
        if (!resident)
        {
            bytes = PapInspector.PreparePredictiveFaceSampling(bytes, token);
            info = PapInspector.InspectDiagnostic(bytes, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
        }
        var frames = resident ? PapInspector.PredictiveSummonFrameCount(bytes, info, rig.Names.Length)
            : PapInspector.PredictiveFaceFrameCount(bytes, info);
        if (rig.Names.Length != (resident ? 22 : 80) || frames > PapInspector.LipSyncFrameLimit
            || (long)frames * rig.Names.Length > PapInspector.LipSyncTransformLimit)
            throw new InvalidDataException("This compressed face exceeds the supported sampling dimensions.");
        var sampled = SamplePersistentRig(bytes, info, skeleton, frames, rig, token, lipSync: true);
        return (sampled.Poses, sampled.Bones);
    }
private byte[]? RetargetPredictivePap(byte[] bytes, DiagnosticPap info, CancellationToken token)
{ return null; }private void Tick()
    {
        pluginUpdates.Poll(Stopwatch.GetTimestamp(), lifetime.Token);
        TickLivePose();
        TickManualLip();
        TickExpress();
        SyncModBatch();
        FinishBotAppearanceWrite();
        UpdatePenumbraStatus();
        if (activeReviewTest is not null && PenumbraStatus != Readiness.Ready) EndTest();
        FinishBrowserLoad();
        RefreshNewMods();
        if (diskWork?.IsCompleted == true) diskWork = null;
        FinishSettingsWork();
        FinishIntroduction();
        if (stage is { } current && current.Work.IsCompleted && (!current.WaitForDisplay || OperationStageTiming.CanFinish(true, visible,
            screen is Screen.Analyse or Screen.Convert or Screen.VerifyExisting or Screen.CreatingMod, current.Shown, current.Started, Stopwatch.GetTimestamp())))
        {
            var processingScreen = screen;
            stage = null;
            try
            {
                if (!current.WaitForDisplay && !diskWorkIsWriting) operationCancellation?.Token.ThrowIfCancellationRequested();
                finishingStage = current;
                if (!current.WaitForDisplay)
                    log.Debug("LalaLabs stage {Stage} completed in {Elapsed:F1} ms", current.Label,
                        Stopwatch.GetElapsedTime(current.Created).TotalMilliseconds);
                current.Finish();
                // Intermediate stages advance immediately. Only the final transition
                // waits for the shared loading page's minimum visible duration.
                if (stage is null && !current.WaitForDisplay && !OperationStageTiming.CanFinish(true, visible,
                    processingScreen is Screen.Analyse or Screen.Convert or Screen.VerifyExisting or Screen.CreatingMod,
                    current.Shown, current.Started, Stopwatch.GetTimestamp()))
                {
                    var destination = screen;
                    screen = processingScreen;
                    stage = new(current.Label, 1, current.Started, Task.CompletedTask, () => screen = destination, current.OnError)
                        { Shown = current.Shown, WaitForDisplay = true };
                }
                MarkDockOperationComplete();
            }
            catch (OperationCanceledException)
            {
                current.Abandon?.Invoke();
                FinishRemainingPreparationFailure();
                batchProgress = null;
                reloadPending = false;
                screen = current.OnError;
                Notify("Operation cancelled.");
            }
            catch (IOException) when (selected?.IsMissing() == true)
            {
                current.Abandon?.Invoke();
                ReturnAfterModRemoval(selected);
            }
            catch (InvalidDataException ex) when (ex.Message == ModScanner.NoEmoteAnimationsMessage)
            {
                current.Abandon?.Invoke();
                screen = current.OnError;
                notice = "";
                Notify(ModScanner.NoEmoteAnimationsMessage, FontAwesomeIcon.ExclamationTriangle);
            }
            catch (Exception ex)
            {
                current.Abandon?.Invoke();
                FinishRemainingPreparationFailure();
                batchProgress = null;
                if (!HandleBatchRestoreFailure()) screen = current.OnError;
                Fail(ex);
            }
            finally { finishingStage = null; if (stage is null) FinishOperation(); }
        }
        if (testing is { IsCompleted: true } completed)
        {
            testing = null;
            try
            {
                var result = completed.GetAwaiter().GetResult();
                if (activeReviewTest is not null)
                {
                    reviewPlaybackNote = result;
                    if (result == Playback.UnconfirmedEmoteNotice || result == FurniturePose.DisabledNotice || result == DozeLoopSelection.Unavailable || result.StartsWith("Couldn’t confirm the", StringComparison.Ordinal))
                        Notify(result, FontAwesomeIcon.ExclamationTriangle);
                }
            }
            catch (OperationCanceledException) { EndTest(); }
            catch (ModInstallMissingException)
            {
                if (activeReviewTest is not null && selected is { } mod) ReturnAfterModRemoval(mod);
                else EndTest();
            }
            catch (BypassPoseException ex)
            {
                EndTest();
                Notify(ex.Message, FontAwesomeIcon.ExclamationTriangle);
            }
            catch (Exception ex)
            {
                if (activeReviewTest is not null)
                {
                    if (ex is AnimationSafetyException && review is { } blockedReview && selected is { } blockedMod)
                    {
                        RecordDiagnosticResult(blockedMod, blockedReview, activeReviewTest, false);
                    }
                    EndTest();
                    Notify(ex.Message, FontAwesomeIcon.ExclamationTriangle);
                    LogOperationFailure(ex, "LalaLabs playback test failed");
                }
            }
            if (!visible) EndTest();
        }
        TickDiagnosticTestPlayback();
        if (activeReviewTest is not null && testing is null && reviewPlaybackNote is not null) playback.TickPosition();
        if (activeReviewTest is not null && (testToken?.IsCancellationRequested == true
            || testing is null && !penumbra.HasTemporaryTest)) EndTest();
        CheckSelectedMod();
    }

    private void CheckSelectedMod()
    {
        if (selectedModCheck is { } check)
        {
            if (!check.IsCompleted) return;
            selectedModCheck = null;
            if (check.IsCompletedSuccessfully && check.Result is { } missing
                && ReferenceEquals(missing, selected) && screen is (Screen.Review or Screen.ExpressReview or Screen.ManualLip) && stage is null && !settingsOpen)
                ReturnAfterModRemoval(missing);
        }

        if (!visible || settingsOpen || screen is not (Screen.Review or Screen.ExpressReview or Screen.ManualLip) || stage is not null || selected is not { } mod) return;
        var now = Stopwatch.GetTimestamp();
        if (now < nextSelectedModCheck) return;
        nextSelectedModCheck = now + Stopwatch.Frequency;
        selectedModCheck = backgroundWork.Start(() => Task.Run(() => mod.IsMissing() ? mod : null, lifetime.Token));
    }

    private void ReturnAfterModRemoval(ModEntry mod)
    {
        audioAdjustmentEdit=null;
        vfxLibrary=null;
        tailMovementEdit = null;
        manualLipEdit = null;
        manualLipReplacement = null;
        manualLipDiscardPrompt = manualLipClearPrompt = false;
        if (livePosePreviews.Exists)
        {
            EndTest();
            livePoseEdit = null;
            screen = Screen.LivePose;
            Notify("The mod was removed during a preview. Restore the mod or use preview recovery to continue.", FontAwesomeIcon.ExclamationTriangle);
            return;
        }
        if (IsExpressScreen && expressCommand is null)
        {
            ExpressAction(state =>
            {
                if (state is null) return null;
                state.Mods.RemoveAll(item => item.Mod.Key == mod.Key);
                state.Advance();
                expressStore.Save(state);
                return state;
            }, () =>
            {
                expressReady.Clear();
                selected = null;
                review = null;
                AdvanceExpressHighlight();
                Notify("The removed mod has been excluded from your Express queue.", FontAwesomeIcon.ExclamationTriangle);
            });
            return;
        }
        restorePromptOpen = false;
        browserRestoreMod = null;
        reloadPending = restorePending = false;
        browser.SavedStatuses.Remove(mod.Key);
        browser = new(CreateList(browser.All.Mods.Where(entry => entry.Key != mod.Key).ToArray()),
            CreateList(browser.Emotes.Mods.Where(entry => entry.Key != mod.Key).ToArray()), browser.SavedStatuses, browser.Root, browser.Listings);
        if (modBatch is not null)
        {
            EndTest();
            modBatch.Remove(mod);
            batchSummary = reviewSummary = null;
            selected = modBatch.Items.FirstOrDefault()?.Mod;
            review = modBatch.Items.FirstOrDefault()?.Review;
            screen = Screen.Review;
            if (modBatch.Items.Count == 0) Run(ReturnToMods);
        }
        else Run(ReturnToMods);
        Notify(ModInstallMissingException.Notice, FontAwesomeIcon.ExclamationTriangle);
    }

    private void EndTest()
    {
        StopQuickPlayback();
        playback.ClearPosition();
        playback.EndDiagnosticTrace();
        testPlaybackCaptures.Clear();
        testPlaybackCaptureWork=null;
        testPlaybackBaseline=null;
        testPlaybackReadyAt = 0;
        testPlaybackLastPoll = 0;
        testPlaybackSchedule = new();
        activeReviewTest = null;
        reviewConnectedLipSyncTest = false;
        reviewPlaybackNote = null;
        var previousToken = testToken;
        var previousWork = testing;
        testing = null;
        testToken = null;
        if (previousToken is null) return;
        previousToken.Cancel();
        var owner = previousToken.Token;
        void ClearPreviousPreview()
        {
            if (!stopping && penumbra.IsPreview(owner)) ClearPlayback();
        }
        if (framework.IsInFrameworkUpdateThread) ClearPreviousPreview();
        else
            _ = framework.RunOnTick(ClearPreviousPreview, cancellationToken: lifetime.Token)
                .ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default);

        if (previousWork is { IsCompleted: false })
            _ = previousWork.ContinueWith(task =>
            {
                _ = task.Exception;
                previousToken.Dispose();
            }, TaskScheduler.Default);
        else
        {
            _ = previousWork?.Exception;
            previousToken.Dispose();
        }
    }

    private void CancelPreview()
    {
        lock (drawGate)
        {
            StopQuickDockPreview();
            CloseQuickEntry();quickCategoryAction=null;quickDragEntry=null;quickDragActive=false;
            // Hiding the UI must not end an Expression Studio preview.
            if (!stopping && !(studioPreview && screen == Screen.ExpressionStudio)) testToken?.Cancel();
        }
    }

    private void MaintainPreview(IFramework _)
    {
        if (stopping) return;
        lock(drawGate){if(stopping)return;MaintainQuickEmotes();}
        MaintainExpressionStudioPreview();
        if (previewRecovery is { IsCompleted: true } finishedRecovery)
        {
            previewRecovery = null;
            try { finishedRecovery.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.Warning(ex, "LalaLabs will retry removing its previous playback preview"); }
        }
        var now = Stopwatch.GetTimestamp();
        if (now < nextPreviewCleanup) return;
        if (!penumbra.HasTemporaryTest)
        {
            nextPreviewCleanup = now + 30 * Stopwatch.Frequency;
            if (previewRecovery is null) previewRecovery = backgroundWork.Start(() => penumbra.RecoverPersistedPreviewsAsync(framework, lifetime.Token));
            return;
        }
        if (!penumbra.PreviewNeedsCleanup(playback.IsPreviewActor)) return;
        nextPreviewCleanup = now + Stopwatch.Frequency;
        ClearPlayback();
    }

    private Task? previewRecovery;

    private void ClearPlayback()
    {
        Cleanup(penumbra.StopRedrawWait);
        Cleanup(penumbra.ClearTest);
    }

    private void Fail(Exception ex)
    {
        if(screen==Screen.ExpressionStudio&&studioPreview)StopStudioPreview();
        if(vfxLibrary is {} vfx)vfx.Error=ex.Message;
        if (tailMovementEdit is { } tail) tail.Error = ex.Message;
        if (screen == Screen.LivePose && livePoseEdit is { Preview: true } edit && livePosePreviews.Exists)
            edit.RecoveryFailed = true;
        notice = "";
        Notify(ex.Message, FontAwesomeIcon.ExclamationTriangle);
        LogOperationFailure(ex, "LalaLabs operation failed");
    }

    private void LogOperationFailure(Exception ex, string message)
    {
        switch (OperationFailure.Severity(ex))
        {
            case OperationFailureSeverity.Notice: log.Debug(ex, message); break;
            case OperationFailureSeverity.Warning: log.Warning(ex, message); break;
            default: log.Error(ex, message); break;
        }
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Fail(ex); }
    }

    private void Draw()
    {
        lock (drawGate)
        {
            if (!stopping) DrawFrame();
        }
    }

    private void DrawFrame()
    {
        RefreshQuickEmotesUi();
        if(!visible||docked||screen!=Screen.Welcome||settingsOpen||helpOpen||changelogOpen||botEditorOpen)homeToolsMenuOpen=false;
        RefreshQuickDockPreview();
        glassNudgeProps=null;
        if(!visible || docked)detachedCorners.Clear();
        windowTooltip = null;
        conversionTooltipMulti = null;
        if (!visible || docked || screen != Screen.Welcome || settingsOpen || helpOpen || changelogOpen || botEditorOpen || PromptOpen)
            ResetRamTreat();
        Tick();
        if (!visible)
        {
            if(vfxLibrary is {CloseRecoveryRequested:false} vfx&&stage is null)
            {vfx.CloseRecoveryRequested=true;Run(CancelLibraryVfx);}
            if (tailMovementEdit is { CloseRecoveryRequested: false } tail && stage is null)
            { tail.CloseRecoveryRequested = true; Run(CancelTailMovement); }
            CloseBackupFolderPicker();
            chromeDragStart = null;
            chromeDragging = false;
            koFiPromptOpen = reviewFiltersOpen = false;
            ResetWelcomeIdle();
            restorePromptOpen = false;
            browserRestoreMod = null;
            backupManager = null;
            clearBackupsPromptOpen = settingsOpen = helpOpen = changelogOpen = false;
            createModPicker = false; createModCopyPicker = null;
            expressionPicker = null;
            expressionLipPrompt = null;
            animationMenu = null;
            audioAdjustmentEdit = null;
            boneFilterPicker = null;
            duplicateAnimationPrompt = null;
            modTestSettingsOpen = false;
            duplicateScrollTarget = null;
            botEquipmentPicker = null;
            botColourPicker = null;
            lalafellDisablePrompt = null;
            livePoseConfirm = null;
            livePoseAbandonPrompt = false;
            return;
        }
        var scale = Scale;
        try
        {
            if (!fontSetupAttempted && Stopwatch.GetTimestamp() >= nextFontAttempt)
            {
                fontSetupAttempted = true;
                fonts = new UiFonts(pi);
            }
            fonts?.BuildIfNeeded(scale);
        }
        catch (Exception ex)
        {
            var failedFonts = fonts;
            fonts = null;
            if (failedFonts is not null) Cleanup(failedFonts.Dispose);
            fontSetupAttempted = false;
            nextFontAttempt = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
            log.Warning(ex, "LalaLabs font setup failed. Using default fonts; retrying in 30 seconds.");
        }
        using var body = fonts?.Body.Push();
        if (docked)
        {
            chromeDragStart = null;
            chromeDragging = false;
            try { DrawDock(); }
            catch (Exception ex) { Fail(ex); }
            return;
        }
        if (!initialWindowSizeApplied)
        {
            var initialSize = savedWindowSize.Size;
            ImGui.SetNextWindowSize(initialSize * scale, ImGuiCond.Always);
            initialWindowSizeApplied = true;
        }
        ApplyChromeDrag();
        ImGui.SetNextWindowSizeConstraints(new Vector2(355, 510) * scale, new Vector2(620, 1050) * scale);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.063f, .098f, .118f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, ThemeColor(.19f, .25f, .28f));
        ImGui.PushStyleColor(ImGuiCol.Text, ThemeColor(.92f, .98f, .97f));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ThemeColor(.085f, .145f, .16f));
        ImGui.PushStyleColor(ImGuiCol.Button, ThemeColor(.12f, .22f, .21f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ThemeColor(.17f, .30f, .28f));
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, Accent);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, ThemeColor(.23f, .36f, .35f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, ThemeColor(.34f, .55f, .49f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, ThemeColor(.39f, .66f, .58f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 15f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(18 * scale, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, PageScrollbarWidth);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 7 * scale);
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar;
        if (PromptOpen) flags |= ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove;
        var opened = ImGui.Begin("LalaLabs###LalaLabs", ref visible, flags);
        try
        {
            if (!opened) return;
            UpdateDetachedCorners(scale);
            TrackWindowSize(scale);
            if (screen == Screen.ManualLip) ImGui.SetScrollX(0);
            using var interfaceStyle = new InterfaceStyleScope(this);
            var promptWasOpen = PromptOpen;
            ImGui.BeginDisabled(promptWasOpen || backupOperation is {IsCompleted:false} || !settingsOpen && settingsWrite is not null);
            try { DrawScreenContent(scale); }
            finally { ImGui.EndDisabled(); }
            if (visible && !docked)
            {
                DrawGlassNudgeOverlay();
                DrawWindowOverlay(!promptWasOpen);
            }
        }
        catch (Exception ex) { Fail(ex); }
        finally
        {
            ImGui.End();
            ImGui.PopStyleVar(6);
            ImGui.PopStyleColor(11);
            RefreshQuickEmotesUi();
            RefreshQuickDockPreview();
            if (!visible || screen != Screen.Welcome) ResetWelcomeIdle();
            if (!visible)
            {
                koFiPromptOpen = reviewFiltersOpen = false;
                restorePromptOpen = false;
                browserRestoreMod = null;
                backupManager = null;
                clearBackupsPromptOpen = settingsOpen = helpOpen = changelogOpen = false;
                createModPicker = false; createModCopyPicker = null;
                expressionPicker = null;
                expressionLipPrompt = null;
                manualLipReplacement = null;
                manualLipDiscardPrompt = false;
                manualLipClearPrompt = false;
                animationMenu = null;
                audioAdjustmentEdit = null;
                boneFilterPicker = null;
                CloseBackupFolderPicker();
                duplicateAnimationPrompt = null;
                modTestSettingsOpen = false;
                duplicateScrollTarget = null;
                botEquipmentPicker = null;
                botColourPicker = null;
                lalafellDisablePrompt = null;
                if (!(studioPreview && screen == Screen.ExpressionStudio)) EndTest();
            }
        }
        try { DrawQuickDockPreview(); }
        catch(Exception ex) { StopQuickDockPreview(); Fail(ex); }
    }

    private void Feedback(ReviewTest test, AnimationFeedback result)
    {
        ActivateBatchOption(test.Option);
        if (selected is { } mod && mod.IsMissing())
        {
            ReturnAfterModRemoval(mod);
            return;
        }
        if (selected is { } diagnosticMod && review is { } diagnosticReview
            && (result == AnimationFeedback.Worked || activeReviewTest is not null && testing is null && reviewPlaybackNote is not null))
            RecordDiagnosticResult(diagnosticMod, diagnosticReview, test, result == AnimationFeedback.Worked);
        test.SetFeedback(result);
        reviewSummary = batchSummary = null;
        EndTest();
        if (selected is { } selectedMod)
        {
            var results = test.Animations.Select(animation => (animation.Id, animation.PapContentFingerprint, animation.Feedback)).ToArray();
            var exhaustedIds = test.Animations.Where(animation => animation.AlternativesExhausted).Select(animation => animation.Id).ToArray();
            var prior = feedbackWrite;
            feedbackWrite = backgroundWork.Start(() => Task.Run(async () =>
            {
                if (prior is not null) await prior.ConfigureAwait(false);
                try { backups.SaveFeedback(selectedMod, test.Option.Id, results, exhaustedIds); }
                catch (Exception ex) { LogOperationFailure(ex, "LalaLabs could not save the animation result"); }
            }));
        }
    }

    private Task? feedbackWrite;

    private static void DrawSkeletonNotes(IEnumerable<AnimationCase> animations)
    {
        var trials = animations.SelectMany(a => a.PapTrials ?? []).ToArray();
        if (trials.Any(p => p.Inspection == AutomaticConversion.NofflebonesInspection))
            ImGui.TextColored(Amber, "Requires Nofflebones Skeleton");
        if (trials.Any(p => p.Method is "YasStrip" or "YasStripAndSort"))
            ImGui.TextColored(Amber, "Requires IVCS-compatible skeleton");
    }

    private EmoteDisplay Label(AnimationCase animation)
    {
        if (!labels.TryGetValue(animation, out var display)) labels[animation] = display = emotes.Find(animation);
        return display;
    }

    private void DrawIcon(EmoteDisplay emote, float size)
    {
        if(ExpressionSymbolIcon.IsSymbol(emote.Icon))
        {
            var symbol=ExpressionSymbolIcon.Find(emote.Icon);var pos=ImGui.GetCursorScreenPos();var draw=ImGui.GetWindowDrawList();
            var rounding=Math.Min(7*Scale,size*.2f);
            draw.AddRectFilled(pos,pos+new Vector2(size),Tint(.11f,.19f,.25f),rounding);
            draw.AddRect(pos,pos+new Vector2(size),ImGui.GetColorU32(Accent with{W=.4f}),rounding);
            var pixels=size>=38*Scale?28:size>=28*Scale?22:16;
            using var face=(fonts?.IconAt(pixels) is {Available:true} local?local:pi.UiBuilder.IconFontHandle).Push();
            var glyph=(symbol?.Glyph??FontAwesomeIcon.Smile).ToIconString();
            draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(pos+new Vector2(size/2)-ImGui.CalcTextSize(glyph)/2),ImGui.GetColorU32(Accent),glyph);
            ImGui.Dummy(new Vector2(size));return;
        }
        if (emote.Icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(emote.Icon), out var shared)
            && shared.TryGetWrap(out var image, out _)) ImGui.Image(image.Handle, new Vector2(size));
        else
        {
            var pos = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos, pos + new Vector2(size), Tint(.13f, .23f, .23f), 7);
            DrawGlyph(emote.FallbackIcon, pos + new Vector2(size / 2), Accent);
            ImGui.Dummy(new Vector2(size));
        }
    }

    private static void Center(string text, Vector4 color)
    {
        if (ImGui.CalcTextSize(text).X > ImGui.GetContentRegionAvail().X)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextWrapped(text);
            ImGui.PopStyleColor();
            return;
        }
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X) / 2));
        ImGui.TextColored(color, text);
    }

    private void Heading(string title)
    {
        using var heading = fonts?.Heading.Push();
        Center(title, new Vector4(.94f, 1f, .98f, 1));
    }

    private uint Tint(float r, float g, float b, float a = 1) => ImGui.GetColorU32(ThemeColor(r, g, b, a));

    public void Dispose()
    {
        lock (drawGate)
        {
            if (stopping) return;
            stopping = true;
        }
        Cleanup(detachedCorners.Dispose);
        CloseBackupFolderPicker();
        if(commandRegistered)
        {
            Cleanup(()=>commands.RemoveHandler("/lalalabs"));
            commandRegistered=false;
        }
        Cleanup(() => pi.UiBuilder.Draw -= Draw);
        Cleanup(() => pi.UiBuilder.OpenMainUi -= Open);
        Cleanup(() => pi.UiBuilder.OpenConfigUi -= OpenSettings);
        Cleanup(() => pi.UiBuilder.HideUi -= CancelPreview);
        Cleanup(() => framework.Update -= MaintainPreview);
        Cleanup(() => pi.GetIpcSubscriber<string, object>("Penumbra.ModAdded").Unsubscribe(onModAdded));
        Cleanup(() => pi.GetIpcSubscriber<string, object>("Penumbra.ModDeleted").Unsubscribe(QuickModRemoved));
        Cleanup(() => pi.GetIpcSubscriber<string,string,object>("Penumbra.ModMoved").Unsubscribe(QuickModMoved));
        Cleanup(() => pi.GetIpcSubscriber<object>("Penumbra.Initialized").Unsubscribe(InvalidateQuickMods));
        Cleanup(() => pi.GetIpcSubscriber<object>("Penumbra.Disposed").Unsubscribe(InvalidateQuickMods));
        Cleanup(() => pi.GetIpcSubscriber<object>("Penumbra.Initialized").Unsubscribe(InvalidatePenumbraStatus));
        Cleanup(() => pi.GetIpcSubscriber<object>("Penumbra.Disposed").Unsubscribe(InvalidatePenumbraStatus));
        Cleanup(() => pi.GetIpcSubscriber<string, bool, object>("Penumbra.ModDirectoryChanged").Unsubscribe(OnPenumbraDirectoryChanged));
        Cleanup(lifetime.Cancel);
        Cleanup(CancelOperation);
        Cleanup(StopQuickPlayback);
        Cleanup(StopQuickDockPreview);
        Cleanup(()=>CloseQuickEntry());
        Cleanup(FlushQuickEmotes);
        Cleanup(DisposeSamplingSessions);
        Cleanup(() => expressPreparationToken?.Cancel());
        if (windowSizeWrite is { } sizingWrite) Cleanup(() => sizingWrite.GetAwaiter().GetResult());
        if (botAppearanceWrite is { } equipmentWrite) Cleanup(() => equipmentWrite.GetAwaiter().GetResult());
        if (observedWindowSize != savedWindowSize)
            Cleanup(() => Task.Run(() => observedWindowSize.Save(windowSizePath)).GetAwaiter().GetResult());
        if (testToken is { } preview) Cleanup(preview.Cancel);
        if (penumbra.HasTemporaryTest || testing is not null)
        {
            if (framework.IsInFrameworkUpdateThread) ClearPlayback();
            else
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var cleanupToken = deadline.Token;
                var pending = framework.RunOnTick(() => { cleanupToken.ThrowIfCancellationRequested(); ClearPlayback(); }, cancellationToken: cleanupToken);
                Cleanup(() => pending.WaitAsync(cleanupToken).GetAwaiter().GetResult());
            }
        }
        if (fonts is { } uiFonts) Cleanup(uiFonts.Dispose);
        fonts = null;
        // Stop accepting nested work before observing the complete task set.
        // Cancellation releases workers waiting for framework callbacks. If a
        // callback cannot finish immediately, retain services until it does.
        var drain = backgroundWork.Close();
        try { drain.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
        catch (TimeoutException)
        {
            _ = drain.ContinueWith(completed => { _ = completed.Exception; FinishDisposal(); }, CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            return;
        }
        catch (Exception ex) when (ex is OperationCanceledException || drain.IsFaulted) { _ = drain.Exception; }
        FinishDisposal();
    }

    private void FinishDisposal()
    {
        Cleanup(supporterMembership.Dispose);
        // Once a journalled file operation starts it must finish, independently of game-thread work.
        if (diskWorkIsWriting && diskWork is { } write)
            Cleanup(() => write.GetAwaiter().GetResult());
        if (feedbackWrite is { } resultWrite) Cleanup(() => resultWrite.GetAwaiter().GetResult());
        Cleanup(() => expressResultWrites.GetAwaiter().GetResult());
        Cleanup(() => expressReviewWrites.GetAwaiter().GetResult());
        // A pending command already owns the durable transaction. Never overwrite
        // it with the UI's earlier snapshot during unload.
        if (ownership.IsCurrent && expressCommand is null && expressQueue is { } savedExpress)
            Cleanup(() =>
            {
                if (expressLastPlayback is { } playbackWork) try { playbackWork.GetAwaiter().GetResult(); } catch (Exception) { }
                SaveExpressReviews(savedExpress);
                expressStore.EndSession();
            });
        Cleanup(ClearExpressReady);
        Cleanup(()=>stage?.Abandon?.Invoke());
        Cleanup(ClearModBatch);
        if (expressPreparation is { IsCompletedSuccessfully: true } prepared)
            Cleanup(prepared.Result.Conversion.Writer.Dispose);
        if (plan is { } conversionPlan) Cleanup(conversionPlan.Writer.Dispose);
        Cleanup(() => diagnosticRecordWrite.GetAwaiter().GetResult());
        Cleanup(() =>
        {
            if(!ownership.IsCurrent)return;
            var pending = livePosePreviews.RestoreOwned(backups);
            livePosePreviews.CleanupRecordingAssets();
            if (pending is not null)
            {
                if (framework.IsInFrameworkUpdateThread) penumbra.Reload(pending.Mod);
                else
                {
                    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    framework.RunOnTick(()=>penumbra.Reload(pending.Mod),cancellationToken:deadline.Token)
                        .WaitAsync(deadline.Token).GetAwaiter().GetResult();
                }
            }
        });
        stage = null;
        testToken?.Dispose();
        lifetime.Dispose();
    }

    private void Cleanup(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { LogOperationFailure(ex, "LalaLabs cleanup failed"); }
    }
}

