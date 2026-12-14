using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly ExpressStore expressStore;
    private readonly Func<CancellationToken, FacialConversion> expressFaces;
    private ExpressQueue? expressQueue;
    private readonly Dictionary<string, ExpressPrepared> expressReady = [];
    private Task<ExpressPrepared>? expressPreparation;
    private CancellationTokenSource? expressPreparationToken;
    private string? expressPreparingId;
    private sealed record ExpressOutcome(ExpressQueue? Queue, Exception? Error);
    private Task<ExpressOutcome>? expressCommand;
    private Task expressResultWrites = Task.CompletedTask;
    private Task expressReviewWrites = Task.CompletedTask;
    private readonly Dictionary<string, Task> expressReviewWritesByMod = new(StringComparer.OrdinalIgnoreCase);
    private Task? expressLastPlayback;
    private bool expressSaveFailed;
    private bool expressSaveFailureShown;
    private bool expressNeedsCheckpoint;
    private Action? expressAfterCommand;
    private string? expressProgress;
    private string? expressActive;
    private int expressPage;
    private bool expressAllFolders = true;
    private bool expressIncludeExisting;
    private string expressFolderSearch = "";
    private string[] expressFolders = [];
    private CancellationTokenSource? expressScanToken;
    private readonly HashSet<string> expressSelectedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> expressModFolders = new(StringComparer.OrdinalIgnoreCase);
    private string? expressFolderError;
    private readonly HashSet<string> expressExpanded = new(StringComparer.OrdinalIgnoreCase);
    private bool expressScrollToFocus;
    private bool expressScrollToMod = true;
    private int expressScrollAfterFrame;
    private const float ExpressCompletedHeight = 53;
    private readonly Dictionary<string, Vector2> expressRowLayouts = [];
    private float? expressNextScrollY;
    private sealed record ExpressCompletionLayout(float Top, float Height, float ViewportTop, float ViewportHeight, float ScrollMax);
    private bool IsExpressScreen => screen is Screen.ExpressSetup or Screen.ExpressReview or Screen.ExpressStop;

    private void OpenExpress()
    {
        if (expressSaveFailed) { CheckpointExpressQueue(false, OpenExpress); return; }
        if (expressCommand is not null) { expressPendingAction ??= OpenExpress; return; }
        if (!supporterMembership.Latest.Active) return;
        if(expressQueue is not null){screen=Screen.ExpressStop;return;}
        EndTest();
        ClearModBatch();
        selected = null;
        review = null;
        ClearExpressReady();
        expressRowLayouts.Clear();
        expressNextScrollY = null;
        expressExpanded.Clear();
        expressPage = 0;
        expressActive = null;
        expressFolderError = null;
        var mods = browser.Emotes.Mods;
        var root = browser.Root ?? penumbra.Directory();
        screen = Screen.Analyse;
        StartStage("Loading Express Convert…", .3f, RunDisk(() =>
        {
            expressResultWrites.GetAwaiter().GetResult();
            expressReviewWrites.GetAwaiter().GetResult();
            var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? folderError = null;
            for (var first = 0; first < mods.Length; first += 32)
            {
                OperationToken.ThrowIfCancellationRequested();
                var batch = mods.Skip(first).Take(32).ToArray();
                try
                {
                    var paths = framework.RunOnTick(() => batch.Select(mod => (mod.Key, Path: penumbra.SortingPath(mod.Key))).ToArray(),
                        delay: TimeSpan.FromMilliseconds(16), cancellationToken: OperationToken).GetAwaiter().GetResult();
                    foreach (var entry in paths)
                    {
                        folders[entry.Key] = ExpressStore.SortingFolder(entry.Path);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { folderError = ex.Message; break; }
            }
            expressStore.RecoverInstalledEdits(backups,mod=>RequirePenumbraReady(mod),root);
            return (Folders: folders, Error: folderError, Root: root);
        }), loaded =>
        {
            expressQueue = null;
            expressModFolders.Clear();
            foreach (var pair in loaded.Folders) expressModFolders[pair.Key] = pair.Value;
            expressFolders = ExpressStore.FolderNames(loaded.Folders.Values);
            expressFolderSearch = "";
            expressFolderError = loaded.Error;
            expressAllFolders = true;
            expressSelectedFolders.Clear();
            screen = Screen.ExpressSetup;
        }, Screen.Browse);
    }

    private bool expressBackgroundUpdate;
    private bool ExpressBusyCommand => expressSaveFailed || expressCommand is not null && !expressBackgroundUpdate;
    private Action? expressPendingAction;

    private void ExpressAction(Func<ExpressQueue?, ExpressQueue?> operation, Action? after = null, bool background = false, string? itemId = null, bool checkpoint = false)
    {
        if (stopping || expressSaveFailed && !checkpoint) return;
        if (expressCommand is not null)
        {
            if (expressBackgroundUpdate && !background)
                expressPendingAction ??= () => ExpressAction(operation, after, itemId: itemId, checkpoint: checkpoint);
            return;
        }
        expressBackgroundUpdate = background;
        var commandToken = OperationToken;
        Volatile.Write(ref samplingProgress, "");
        Volatile.Write(ref samplingFraction, -1);
        if (!background)
        {
            dockOperationComplete = false;
            EndTest();
            expressActive = null;
        }
        if (expressPreparation is not null) expressPreparationToken?.Cancel();
        var preparation = expressPreparation;
        expressPreparation = null;
        expressPreparingId = null;
        expressAfterCommand = after;
        var liveQueue = expressQueue;
        var pendingResults = expressResultWrites;
        var pendingReviews = itemId is null ? expressReviewWrites
            : liveQueue is null ? Task.CompletedTask
            : expressReviewWritesByMod.GetValueOrDefault(ExpressStore.Find(liveQueue, itemId).Mod.Mod.Key) ?? Task.CompletedTask;
        var playbackWork = expressLastPlayback;
        expressCommand = backgroundWork.Start(() => Task.Run(async () =>
        {
            if (preparation is not null) try { (await preparation).Conversion.Writer.Dispose(); } catch (Exception) { /* Observe cancellation before mutations begin. */ }
            if (playbackWork is not null) try { await playbackWork; } catch (Exception) { /* Playback evidence is settled before copying it. */ }
            commandToken.ThrowIfCancellationRequested();
            return await RunDisk(() =>
            {
                try
                {
                    try { pendingResults.GetAwaiter().GetResult(); }
                    catch when (checkpoint) { /* A full checkpoint retries saving the live results. */ }
                    try { pendingReviews.GetAwaiter().GetResult(); }
                    catch when (checkpoint) { /* Retry the review checkpoint as well. */ }
                    var savedQueue = liveQueue is null ? expressStore.Load() : ExpressStore.Fork(liveQueue, itemId);
                    if(savedQueue is not null && !checkpoint)
                    {
                        var affected = itemId is null ? savedQueue.Mods : [ExpressStore.Find(savedQueue, itemId).Mod];
                        foreach(var item in affected.Where(m=>!m.Mod.IsMissing())) CheckReviewSafety(item.Mod,item.Review,OperationToken);
                        savedQueue.Invalidate();
                    }
                    return new ExpressOutcome(operation(savedQueue), null);
                }
                catch (Exception ex)
                {
                    if (checkpoint || pendingResults.IsFaulted || pendingReviews.IsFaulted)
                        return new ExpressOutcome(liveQueue, new ExpressCheckpointException(ex));
                    try { return new ExpressOutcome(expressStore.Load(browser.Root, mod => RequirePenumbraReady(mod)), ex); }
                    catch(Exception recovery) { return new ExpressOutcome(liveQueue,new ExpressCheckpointException(new AggregateException(ex,recovery))); }
                }
            }, writes: true);
        }));
    }

    private Review ScanExpressMod(ModEntry mod, CancellationToken token)
    {
        RequirePenumbraReady(mod);
        if (mod.IsMissing()) throw new ModInstallMissingException();
        if ((File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked mod folders cannot be converted.");
        if (backups.HasSavedInstall(mod))
        {
            var saved = InspectSavedInstallWithReload(mod, token);
            if (saved.State == SavedInstallState.Current && saved.Review is { } prior)
            {
                UpgradeReviewGender(mod, prior);
                return RecheckSavedPreparation(mod,prior,token);
            }
            if (saved.State == SavedInstallState.RestorePending) throw new IOException("Finish restoring this mod before using Express Convert.");
            if (saved.State is SavedInstallState.Original or SavedInstallState.ManagedRestored) backups.DetachInstall(mod, saved.State, token);
            if (saved.State is SavedInstallState.Changed or SavedInstallState.BackupOnly)
                throw new UserNoticeException("Open this mod individually to review its changed files or manage its backups before using Express Convert.");
        }
        var scanned = Conversion.Scan(mod, token, playbackSettings.LalafellConversion,playbackSettings.EnableSafetyList);
        expressFaces(token).CheckVanillaTargets(scanned);
        return scanned;
    }

    private void StartExpressQueue()
    {
        if (!supporterMembership.Latest.Active) return;
        var root = browser.Root ?? penumbra.Directory();
        var folders = expressAllFolders ? [] : expressSelectedFolders.ToArray();
        var mods = ExpressScopeMods().ToArray();
        var include = expressIncludeExisting;
        expressScanToken?.Dispose();
        expressScanToken = CancellationTokenSource.CreateLinkedTokenSource(OperationToken);
        var scanToken = expressScanToken.Token;
        ExpressAction(_ =>
        {
            var queue = new ExpressQueue { Root = root, IncludeExisting = include, Folders = folders.ToList() };
            for (var index = 0; index < mods.Length; index++)
            {
                scanToken.ThrowIfCancellationRequested();
                RequireExpressMembership();
                Volatile.Write(ref expressProgress, $"Scanning {index + 1} of {mods.Length}: {mods[index].Name}");
                try
                {
                    var scanned = ScanExpressMod(mods[index], scanToken);
                    if (ExpressStore.AlreadyConverted(scanned) && scanned.SafetyBlockedCount==0
                        && !scanned.ExpressPartial && scanned.RecheckedPreparations.Count==0) continue;
                    var items = ExpressStore.Items(scanned, include);
                    if (items.Count > 0 || scanned.SafetyBlockedCount>0) queue.Mods.Add(new() { Mod = mods[index], Review = scanned, Items = items });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { queue.Mods.Add(new() { Mod = mods[index], Error = ex.Message, Review = new() { Session = new() { Directory = mods[index].Directory } } }); }
            }
            queue.PmpModCount = queue.Mods.Count;
            queue.Advance();
            scanToken.ThrowIfCancellationRequested();
            expressStore.Save(queue);
            return queue;
        }, () => { screen = Screen.ExpressReview; expressScrollToFocus = true; });
    }

    private void ClearExpressQueue()
    {
        ExpressAction(state =>
        {
            if (state is null) return null;
            foreach (var row in state.OwnedRows.Where(row => row.Item.Result != ExpressResult.Worked && row.Item.Changes.Count > 0)
                .OrderByDescending(row => row.Item.AppliedOrder).ToArray())
            {
                if (row.Mod.Mod.IsMissing()) continue;
                expressStore.Skip(state, row.Item.Id, backups, OperationToken, () => RequirePenumbraReady(row.Mod.Mod));
                
                ReloadOnFramework(row.Mod.Mod).GetAwaiter().GetResult();
            }
            state.Advance();
            expressStore.Save(state);
            return state;
        }, FinishExpressSession);
    }

    private void TestExpressItem(string id)
    {
        if (!supporterMembership.Latest.Active || expressQueue is null) return;
        var row = ExpressStore.Find(expressQueue, id);
        if (ExpressStore.Animation(row.Mod, row.Item).Animation.IsLipSync) return;
        if (row.Item.Result == ExpressResult.Applied)
        {
            expressQueue.Focus = id;
            PlayExpressItem(id);
            return;
        }
        if (!expressReady.TryGetValue(id, out var prepared)) { expressQueue.Focus = id; expressScrollToFocus = true; return; }
        ExpressAction(state =>
        {
            var queue = state!;
            var mod = ExpressStore.Find(queue, id).Mod.Mod;
            queue.Focus = id;
            RequireExpressMembership();
            try
            {
                expressStore.Commit(queue, id, prepared, backups, OperationToken, () => { RequireExpressMembership(); RequirePenumbraReady(mod); }, conversionHistory.Record);
            }
            catch (ExpressEditConflictException)
            {
                // Another buffered item may have prepared a shared version or
                // supporting clip first. Rebase once before any file writes.
                var current = ExpressStore.Find(queue, id);
                var before = ExpressStore.Copy(current.Mod.Review);
                var refreshed = Conversion.PrepareOne(before, current.Item.Option, current.Item.Animation, OperationToken,
                    RetargetPredictivePap, expressFaces(OperationToken));
                using var refreshedWriter = refreshed.Writer;
                ConversionAdjustments.Reapply(refreshed, OperationToken, ReapplyEffectiveBoneFilters);
                expressStore.Commit(queue, id, new(id, before, refreshed), backups, OperationToken,
                    () => { RequireExpressMembership(); RequirePenumbraReady(mod); }, conversionHistory.Record);
            }
            ReloadOnFramework(mod).GetAwaiter().GetResult();
            return queue;
        }, () => { RemoveExpressReady(id); PlayExpressItem(id); }, itemId: id);
    }

    private void PlayExpressItem(string id)
    {
        if (!visible || docked || screen != Screen.ExpressReview || expressQueue is null || !supporterMembership.Latest.Active) return;
        var (mod, item) = ExpressStore.Find(expressQueue, id);
        var row = ExpressStore.Animation(mod, item);
        selected = mod.Mod;
        review = mod.Review;
        expressActive = id;
        StartReviewTest(review, new(row.Option, [row.Animation]), Label(row.Animation), exactFiles: true);
        expressLastPlayback = testing;
    }

    private void WorkedExpress(string id, ExpressCompletionLayout? layout = null)
    {
        if (expressCommand is not null) { expressPendingAction ??= () => WorkedExpress(id, layout); return; }
        if (expressSaveFailed) return;
        if (expressActive != id || activeReviewTest is null || reviewPlaybackNote is null) return;
        if (expressQueue is { } diagnosticQueue)
        {
            var diagnosticRow = ExpressStore.Find(diagnosticQueue, id);
            RecordDiagnosticResult(diagnosticRow.Mod.Mod, diagnosticRow.Mod.Review, activeReviewTest, true);
        }
        var queue = expressQueue!;
        var receipt = ExpressStore.MarkWorked(queue, id);
        var workedRow=ExpressStore.Find(queue,id);
        var workedAnimation=ExpressStore.Animation(workedRow.Mod,workedRow.Item).Animation;
        var workedOption=workedRow.Item.Option;
        var workedFeedback=new[]{(Id:workedAnimation.Id,Fingerprint:workedAnimation.PapContentFingerprint,Feedback:AnimationFeedback.Worked)};
        expressNeedsCheckpoint = true;
        EndTest();
        expressActive = null;
        AdvanceExpressHighlight(layout);
        // No full queue serialization, preparation cancellation or loading screen.
        // File-changing commands await this short, ordered durability tail.
        var previous = expressResultWrites;
        expressResultWrites = backgroundWork.Start(() => Task.Run(async () =>
        {
            await previous;
            expressStore.AppendWorked(queue, receipt);
            backups.SaveFeedback(workedRow.Mod.Mod,workedOption,workedFeedback);
        }));
        var completedMod = ExpressStore.Find(queue, id).Mod;
        if (completedMod.VisibleItems.All(item => item.Result is ExpressResult.Worked or ExpressResult.Skipped or ExpressResult.Unavailable))
        {
            var priorReviews = expressReviewWrites;
            var results = expressResultWrites;
            var playbackWork = expressLastPlayback;
            expressReviewWrites = backgroundWork.Start(() => Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                priorReviews.GetAwaiter().GetResult();
                results.GetAwaiter().GetResult();
                if (playbackWork is not null) try { playbackWork.GetAwaiter().GetResult(); } catch (Exception) { }
                backups.SaveReview(completedMod.Mod, completedMod.Review);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
            expressReviewWritesByMod[completedMod.Mod.Key] = expressReviewWrites;
        }
    }
    private void SkipExpress(string id, bool wholeMod = false)
    {
        ExpressAction(state =>
        {
            var queue = state!;
            var row = ExpressStore.Find(queue, id);
            var items = wholeMod ? row.Mod.Items.Where(item => item.Result != ExpressResult.Worked).OrderByDescending(item => item.AppliedOrder).ToArray() : [row.Item];
            foreach (var item in items)
            {
                var changed = item.Changes.Count > 0;
                expressStore.Skip(queue, item.Id, backups, OperationToken, () => RequirePenumbraReady(row.Mod.Mod));
                if (changed) ReloadOnFramework(row.Mod.Mod).GetAwaiter().GetResult();
            }
            return queue;
        }, () => { ClearExpressReady(); AdvanceExpressHighlight(); }, itemId: id);
    }
    private void AdvanceExpressHighlight(ExpressCompletionLayout? completed = null)
    {
        if (expressQueue is not { } queue) return;
        var index = queue.Mods.FindIndex(mod => mod.Items.Any(item => item.Id == queue.Focus));
        if (index >= 0) expressPage = index / 50;
        expressScrollToMod = index >= 0 && queue.Mods[index].Mod.Key != selected?.Key;
        expressNextScrollY = null;
        if (!expressScrollToMod && completed is not null && queue.Focus is { } nextId
            && expressRowLayouts.TryGetValue(nextId, out var next))
        {
            // Set this on the scrolling child before its next BeginChild,
            // together with the height change instead of after compaction.
            var removed = Math.Max(0, completed.Height - ExpressCompletedHeight * Scale);
            var nextTop = next.X - (next.X > completed.Top ? removed : 0);
            var padding = 8 * Scale;
            var anchor = Math.Clamp(completed.ViewportTop, padding, Math.Max(padding, completed.ViewportHeight - next.Y - padding));
            var maximum = Math.Max(0, completed.ScrollMax - removed);
            expressNextScrollY = Math.Clamp(nextTop - anchor, 0, maximum);
        }
        foreach (var mod in queue.Mods.Where(mod => mod.VisibleItems.All(item => item.Result is ExpressResult.Worked or ExpressResult.Skipped or ExpressResult.Unavailable)))
            expressExpanded.Remove(mod.Mod.Key);
        expressScrollToFocus = true;
        // Header/fallback scrolling needs the compacted layout. Worked's
        // measured anchor instead queues its scroll on the current child.
        expressScrollAfterFrame = ImGui.GetFrameCount() + 1;
    }

    private void RecoverExpressAnimation(string id, bool restart)
    {
        ExpressAction(state =>
        {
            var queue = state!;
            var (mod, _) = ExpressStore.Find(queue, id);
            expressStore.Skip(queue, id, backups, OperationToken, () => RequirePenumbraReady(mod.Mod), restart);
            ReloadOnFramework(mod.Mod).GetAwaiter().GetResult();
            return queue;
        }, () => { ClearExpressReady(); AdvanceExpressHighlight(); }, itemId: id);
    }

    private void RetryExpress(string id)
    {
        if (expressActive == id && activeReviewTest is { } failedTest && testing is null
            && reviewPlaybackNote is not null && expressQueue is { } failedQueue)
        {
            var failedRow = ExpressStore.Find(failedQueue, id);
            RecordDiagnosticResult(failedRow.Mod.Mod, failedRow.Mod.Review, failedTest, false);
        }
        var preparedAlternative = false;
        string? linkedWarning = null;
        ExpressAction(state =>
        {
            RequireExpressMembership();
            var queue = state!;
            var (mod, item) = ExpressStore.Find(queue, id);
            var before = ExpressStore.Copy(mod.Review);
            var failed = ExpressStore.Copy(before);
            var option = failed.Session.Options.Single(option => option.Id == item.Option);
            var animation = option.Animations.Single(animation => animation.Id == item.Animation);
            animation.Feedback = AnimationFeedback.Failed;
            if (!animation.ExistingTrial && animation.FaceAdjustmentCount > 0) item.FaceMethodsTried.Add(animation.FaceAdjustment);
            if (item.Exhausted && !AutomaticConversion.CanRetryVerifiedBody(animation) || new ReviewTest(option, [animation]).RetryIds.Length == 0
                || FacialConversion.CanCycle(animation) && animation.FaceAdjustmentCount > 0 && item.FaceMethodsTried.Count >= animation.FaceAdjustmentCount)
            {
                item.Exhausted = true;
                MarkExpressExhausted(mod, item);
                expressStore.SaveItem(queue, id);
                return queue;
            }
            var conversion = Conversion.Retry(failed, item.Option, [item.Animation], OperationToken, RetargetPredictivePap,
                expressFaces(OperationToken), expressions: expressionConversion.ForPreparation(OperationToken));
            using var retryWriter = conversion.Writer;
            var replacement = conversion.Review.Session.Options.Single(option => option.Id == item.Option).Animations.Single(animation => animation.Id == item.Animation);
            if (!replacement.Awaiting || replacement.PapContentFingerprint == animation.PapContentFingerprint
                && replacement.FaceAdjustment == animation.FaceAdjustment)
            {
                item.Exhausted = true;
                MarkExpressExhausted(mod, item);
                expressStore.SaveItem(queue, id);
                return queue;
            }
            Conversion? linked = null;
            try
            {
                var pairedOption = conversion.Review.Session.Options.Single(o => o.Id == item.Option);
                var peer = pairedOption.Animations.Where(a => a.Id != replacement.Id && replacement.VersionFamily != 0
                    && a.VersionFamily == replacement.VersionFamily && a.Gender != replacement.Gender).ToArray();
                if (playbackSettings.LalafellConversion is { LinkVersions: true, Male: true, Female: true } && replacement.LinkedGender == true
                    && peer.Length > 0 && peer.All(a => a.LinkedGender == true))
                {
                    try
                    {
                        if (peer.Any(a => a.SafetyBlocked || a.DisabledLalafell is not null || a.ConversionSkipped))
                            throw new UserNoticeException("The linked version is unavailable.");
                        linked = Conversion.Retry(conversion.Review, item.Option, peer.Select(a => a.Id).ToArray(), OperationToken,
                            RetargetPredictivePap, expressFaces(OperationToken), expressions: expressionConversion.ForPreparation(OperationToken),
                            linkedMethods: new Dictionary<int, AnimationCase> { [replacement.VersionFamily] = replacement }, stagedSource: conversion.Writer);
                        foreach (var a in linked.Review.Session.Options.Single(o => o.Id == item.Option).Animations.Where(a => a.VersionFamily == replacement.VersionFamily))
                            a.LinkedGenderNotice = null;
                        conversion = linked;
                    }
                    catch (Exception ex) when (ex is UserNoticeException or InvalidDataException or NotSupportedException or AnimationSafetyException)
                    {
                        linked?.Writer.Dispose(); linked = null;
                        linkedWarning = $"This adjustment couldn’t be applied to {peer[0].Gender.ToString().ToLowerInvariant()} Lalafell. Open this mod normally and unlink the animation to adjust that version separately.";
                        foreach (var a in pairedOption.Animations.Where(a => a.VersionFamily == replacement.VersionFamily))
                            a.LinkedGenderNotice = peer[0].Gender + " version needs separate adjustment";
                    }
                }
                ConversionAdjustments.Reapply(conversion, OperationToken, ReapplyEffectiveBoneFilters);
                expressStore.Commit(queue, id, new(id, before, conversion), backups, OperationToken,
                    () => { RequireExpressMembership(); RequirePenumbraReady(mod.Mod); }, conversionHistory.Record);
            }
            finally { linked?.Writer.Dispose(); }
            if (!replacement.ExistingTrial && replacement.FaceAdjustmentCount > 0)
            {
                item.FaceMethodsTried.Add(replacement.FaceAdjustment);
                item.Exhausted = item.FaceMethodsTried.Count >= replacement.FaceAdjustmentCount;
                expressStore.SaveItem(queue, id);
            }
            preparedAlternative = true;
            ReloadOnFramework(mod.Mod).GetAwaiter().GetResult();
            return queue;
        }, () =>
        {
            if (expressQueue is null) return;
            if (linkedWarning is not null) Notify(linkedWarning, FontAwesomeIcon.ExclamationTriangle);
            if (!preparedAlternative && ExpressStore.Find(expressQueue, id).Item.Exhausted) Notify("No alternatives available for this test", FontAwesomeIcon.ExclamationTriangle);
            if (preparedAlternative) PlayExpressItem(id);
        }, itemId: id);
    }

    private void MarkExpressExhausted(ExpressMod mod, ExpressItem item)
    {
        var animation = ExpressStore.Animation(mod, item).Animation;
        animation.Feedback = AnimationFeedback.Failed;
        // Keep the saved patch metadata intact: Express uses it to safely reverse
        // the applied conversion, including any linked playback routing.
    }

    private bool expressRecoveryChecked;
    private void TickExpress()
    {
        if (backupFolderMove is not null) return;
        if(!expressRecoveryChecked&&stage is null&&expressCommand is null&&PenumbraStatus==Readiness.Ready)
        {
            expressRecoveryChecked=true;
            if(expressStore.HasRecovery)
            {
                var destination=screen;
                var root=penumbra.Directory();
                screen=Screen.Analyse;
                StartStage("Recovering interrupted animation edits…",.3f,RunDisk(()=>
                {
                    expressStore.RecoverInstalledEdits(backups,mod=>RequirePenumbraReady(mod),root);
                    return true;
                },writes:true),_=>screen=destination,destination);
                return;
            }
        }
        if ((expressResultWrites.IsFaulted || expressReviewWrites.IsFaulted) && !expressSaveFailureShown)
        {
            expressSaveFailed = expressSaveFailureShown = true;
            Fail(new IOException("The latest Express result could not be saved. Finish Express and retry saving before continuing.", (expressResultWrites.Exception ?? expressReviewWrites.Exception)?.GetBaseException()));
        }
        while (expressStore.PendingReloads.TryDequeue(out var restored))
            Run(() => { if (!restored.IsMissing()) penumbra.Reload(restored); });
        if (expressCommand is { IsCompleted: true } command)
        {
            var background = expressBackgroundUpdate;
            expressCommand = null;
            expressBackgroundUpdate = false;
            expressProgress = null;
            expressScanToken?.Dispose();
            expressScanToken = null;
            var after = expressAfterCommand;
            expressAfterCommand = null;
            try
            {
                var outcome = command.GetAwaiter().GetResult();
                expressQueue = outcome.Queue;
                labels.Clear();
                if (outcome.Error is ExpressCheckpointException)
                {
                    expressSaveFailed = expressSaveFailureShown = true;
                    Fail(outcome.Error);
                }
                else if (outcome.Error is OperationCanceledException) Notify("Express operation cancelled.");
                else if (outcome.Error is not null) { ClearExpressReady(); Fail(outcome.Error); }
                else
                {
                    expressNeedsCheckpoint = true;
                    after?.Invoke();
                    if (!background) MarkDockOperationComplete();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Fail(ex); }
            finally { if (stage is null) FinishOperation(); }
            if (expressPendingAction is { } pending)
            {
                expressPendingAction = null;
                pending();
            }
        }
        if (expressPreparation is { IsCompleted: true } preparation)
        {
            var id = expressPreparingId!;
            expressPreparation = null;
            expressPreparingId = null;
            try
            {
                var prepared = preparation.GetAwaiter().GetResult();
                if (expressPreparationToken?.IsCancellationRequested != true && expressQueue?.Rows.Any(row => row.Item.Id == id && row.Item.Result == ExpressResult.Pending) == true) expressReady[id] = prepared;
                else prepared.Conversion.Writer.Dispose();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (expressCommand is null && expressQueue?.Rows.Any(row => row.Item.Id == id) == true)
                    ExpressAction(state =>
                    {
                        var item = ExpressStore.Find(state!, id).Item;
                        item.Result = ExpressResult.Unavailable;
                        item.Error = ex.Message;
                        state!.Advance();
                        expressStore.SaveItem(state, id);
                        return state;
                    }, background: true, itemId: id);
            }
        }
        if (!visible || docked || screen != Screen.ExpressReview || settingsOpen || helpOpen || !supporterMembership.Latest.Active)
        {
            if (expressPreparation is not null) expressPreparationToken?.Cancel();
            if (!visible) expressScanToken?.Cancel();
            if (!supporterMembership.Latest.Active && expressActive is not null) { EndTest(); expressActive = null; }
            if (expressNeedsCheckpoint && expressCommand is null && expressQueue is not null && !expressSaveFailed
                && (!visible || screen is not (Screen.ExpressReview or Screen.ExpressStop)))
                CheckpointExpressQueue(background: true);
            return;
        }
        if (expressSaveFailed || expressCommand is not null || expressPreparation is not null || testing is not null || stage is not null || expressQueue is not { } queue) return;
        var all = queue.RowArray;
        var focus = queue.IndexOf(queue.Focus);
        var ahead = all.Skip(Math.Max(0, focus)).Where(row => row.Mod.Error is null && row.Item.Result == ExpressResult.Pending).Take(5).ToArray();
        var allowed = ahead.Select(row => row.Item.Id).ToHashSet();
        foreach (var id in expressReady.Keys.Where(id => !allowed.Contains(id)).ToArray()) RemoveExpressReady(id);
        if (expressReady.Values.Sum(ready => ready.Conversion.Writer.StagedBytes) >= 128L * 1024 * 1024) return;
        var next = ahead.FirstOrDefault(row => !expressReady.ContainsKey(row.Item.Id)
            && !ExpressStore.Animation(row.Mod, row.Item).Animation.IsLipSync);
        if (next.Item is null) return;
        expressPreparationToken?.Dispose();
        expressPreparationToken = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = expressPreparationToken.Token;
        expressPreparingId = next.Item.Id;
        expressPreparation = backgroundWork.Start(() => Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            token.ThrowIfCancellationRequested();
            var before = ExpressStore.Copy(next.Mod.Review);
            var conversion = Conversion.PrepareOne(before, next.Item.Option, next.Item.Animation, token,
                (bytes, info, cancellation) => { cancellation.ThrowIfCancellationRequested(); return RetargetPredictivePap(bytes, info, cancellation); }, expressFaces(token));
            try
            {
                ConversionAdjustments.Reapply(conversion, token, ReapplyEffectiveBoneFilters);
                var animation = conversion.Review.Session.Options.Single(option => option.Id == next.Item.Option).Animations.Single(animation => animation.Id == next.Item.Animation);
                if (!ReviewTest.HasPlaybackMapping(animation)) throw new LalaTrainer.Core.UserNoticeException(animation.Status);
                token.ThrowIfCancellationRequested();
                return new ExpressPrepared(next.Item.Id, before, conversion);
            }
            catch { conversion.Writer.Dispose(); throw; }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default));
    }

    private void RemoveExpressReady(string id)
    {
        if (expressReady.Remove(id, out var ready)) ready.Conversion.Writer.Dispose();
    }

    private void ClearExpressReady()
    {
        foreach (var ready in expressReady.Values) ready.Conversion.Writer.Dispose();
        expressReady.Clear();
    }

    private void FinishExpressQueue()
    {
        CheckpointExpressQueue(background: false, FinishExpressSession);
    }
    private void FinishExpressSession()
    {
        expressStore.EndSession();
        expressQueue=null;
        expressActive=null;
        expressNeedsCheckpoint=false;
        expressExpanded.Clear();
        ClearExpressReady();
        ReturnToMods();
    }

    private void CheckpointExpressQueue(bool background, Action? after = null)
    {
        var previousReviews = expressReviewWrites;
        ExpressAction(state =>
        {
            try { previousReviews.GetAwaiter().GetResult(); } catch (Exception) { /* Retry through the full checkpoint. */ }
            if(expressSaveFailed)state=expressStore.Load()??state;
            if (state is null) return null;
            SaveExpressReviews(state);
            expressStore.Save(state);
            return state;
        }, () =>
        {
            expressNeedsCheckpoint = false;
            expressSaveFailed = expressSaveFailureShown = false;
            expressResultWrites = Task.CompletedTask;
            expressReviewWrites = Task.CompletedTask;
            expressReviewWritesByMod.Clear();
            after?.Invoke();
        }, background: background, checkpoint: true);
    }

    private void SaveExpressReviews(ExpressQueue queue)
    {
        foreach (var mod in queue.Mods.Where(m => m.Error is null && !m.Mod.IsMissing()
            && (m.Items.Any(i => i.Result is ExpressResult.Applied or ExpressResult.Worked) || backups.HasSavedInstall(m.Mod))))
            if(ExpressStore.DocumentsEqual(mod.Review))backups.SaveReview(mod.Mod, mod.Review);
    }

    private void RequireExpressMembership()
    {
        if (!supporterMembership.Latest.Active) throw new LalaTrainer.Core.UserNoticeException("Express Convert requires Ko-Fi membership.");
    }

    private IEnumerable<ModEntry> ExpressScopeMods() => browser.Emotes.Mods.Where(mod =>
        (browser.SavedStatuses.GetValueOrDefault(mod.Key) != SavedModStatus.Converted
            || browser.Listings?.GetValueOrDefault(mod.Key)?.PendingPreparation==true)
        && (expressAllFolders || expressModFolders.TryGetValue(mod.Key, out var folder)
            && ExpressStore.InFolders(folder, expressSelectedFolders)));

}
