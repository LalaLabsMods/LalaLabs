using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private enum LivePoseManualStep { None, PreviewReset, EditReset, Resume, FreshReset }
    private sealed class LivePoseEdit(ModEntry mod, Review original, ReviewTest test, EmoteDisplay emote, BoneFilterConversion.Bone[] bones,string? scope=null)
    {
        internal readonly ModEntry Mod = mod;
        internal Review Original = original;
        internal readonly int Option = test.Option.Id;
        internal readonly int[] Ids = test.PlaybackAnimations.Select(a => a.Id).ToArray();
        internal readonly EmoteDisplay Emote = emote;
        internal readonly string? EditingScope = scope;
        internal readonly Dictionary<string, BoneFilterConversion.Bone> Bones = bones.Where(b => b.Identified && !LivePoseCapture.IsFace(b.Name)).ToDictionary(b => b.Name);
        internal LivePoseSkeletonMapping? SkeletonMapping;
        internal string? SkeletonIdentity;
        internal Task<(string Identity,bool Matches)>? SkeletonCheck;
        internal string? RejectedSkeletonIdentity;
        internal BoneFilterConversion? BoneEditor;
        internal LivePoseSkeletonReferences? SkeletonReferences;
        internal System.Text.Json.Nodes.JsonObject? LoadedSkeleton;
        internal LivePoseConnections.Choice[] Connections = [];
        internal bool ApplyConnected;
        internal bool ApplyAllAnimations;
        internal BoneFilterConversion.ModBakeReport? ModBakeResult;
        internal int ConnectionIndex;
        internal bool ConnectionMatched;
        internal LivePosePreviewStore.EditedAnimation[]? PreviewScope;
        internal bool Capturing, Preview, OffsetsCleared, ResumeOffsetsPending, RecoveryFailed;
        internal bool WaitingForUnfreeze;
        internal LivePoseManualStep ManualStep;
        internal double? ResetObservedAt;
        internal ushort Timeline, Secondary;
        internal LivePoseTimelineSession? CaptureTimelines;
        internal Dictionary<string,string>? CaptureExpected;
        internal LivePoseTransitionTransfer TransitionTransfer = new();
        internal ((ushort Main,ushort Secondary) Timeline,double Deadline)? PendingTransfer;
        internal double NextPoll;
        internal int ScrollSection = -1;
        internal string? Error;
        internal LivePoseCapture.Snapshot Snapshot = new([], 0, null);
        internal ReviewTest Test(Review review)
        {
            var option = review.Session.Options.Single(o => o.Id == Option);
            return new(option, option.Animations.Where(a => Ids.Contains(a.Id)).ToArray());
        }
    }
    private LivePoseEdit? livePoseEdit;
    private (ReviewTest Test, EmoteDisplay Emote)? livePoseConfirm;
    private readonly LivePosePreviewStore livePosePreviews;
    private bool livePoseRecoveryChecked;
    private bool livePoseAbandonPrompt;
    private bool LivePoseBusy => livePoseEdit is not null || manualLipEdit is not null || tailMovementEdit is not null || vfxLibrary?.Test is not null || livePosePreviews.Exists;
    private void RequireLivePoseMembership()
    {
        if (!supporterMembership.Latest.Active)
            throw new UserNoticeException("LivePose modification requires Ko-Fi membership.");
    }

    private bool LivePoseAvailable => pi.GetIpcSubscriber<(int, int)>("LivePose.ApiVersion").HasFunction
        && pi.GetIpcSubscriber<ushort, string>("LivePose.GetPose").HasFunction;

    private string ReadLivePose()
    {
        if (!LivePoseAvailable) throw new UserNoticeException("Enable Simple Heels LivePose before using this mode.");
        if (pi.GetIpcSubscriber<(int, int)>("LivePose.ApiVersion").InvokeFunc().Item1 != 1)
            throw new UserNoticeException("This LivePose interface version is not supported yet.");
        var json = pi.GetIpcSubscriber<ushort, string>("LivePose.GetPose").InvokeFunc(0);
        if (string.IsNullOrWhiteSpace(json)) throw new UserNoticeException("Open LivePose for your character, then try again.");
        return json;
    }

    private (ushort Main, ushort Secondary) LivePoseTimeline() => playback.LivePoseTimeline();

    private void RequireLivePoseTimeline(LivePoseEdit edit, string message)
    {
        var timeline = LivePoseTimeline();
        if (edit.CaptureTimelines is { } session ? !session.Observe(timeline)
            : timeline != (edit.Timeline, edit.Secondary)) throw new UserNoticeException(message);
        edit.Timeline = timeline.Main; edit.Secondary = timeline.Secondary;
    }

    private LivePoseCapture.Snapshot ReadLivePoseSession(LivePoseEdit edit, bool allowFrozen = false)
        => LivePoseCapture.ReadSession(ReadLivePose(), edit.CaptureTimelines?.Timelines ?? [(edit.Timeline, edit.Secondary)],
            edit.Bones.Keys.ToHashSet(StringComparer.Ordinal), allowFrozen, edit.SkeletonMapping?.RenderedNames);

    private Dictionary<string, string> LivePoseExpected(LivePoseEdit edit)
    {
        var primary = edit.Test(edit.Original);
        var expected = PlaybackRedirects.Expected(edit.Original.Session, primary.Option, primary.PlaybackAnimations);
        if (ConnectedLivePoseTest(edit, edit.Original) is { } companion)
            foreach (var pair in PlaybackRedirects.Expected(edit.Original.Session, companion.Option, companion.PlaybackAnimations))
                expected[pair.Key] = pair.Value;
        return expected;
    }

    private void OpenLivePoseEditor(ReviewTest test, EmoteDisplay emote)
    {
        RequireLivePoseMembership();
        InitializeGenderLinks(test);
        if (GenderLinked(test)) throw new UserNoticeException("Unlink male and female versions before using LivePose.");
        foreach (var animation in LinkedMembers(test)) animation.LinkedGender = false;
        ActivateBatchOption(test.Option);
        var current = review!;
        var mod = selected!;
        RequirePenumbraReady(mod);
        if (!LivePoseAvailable) throw new UserNoticeException("Enable Simple Heels LivePose before using this mode.");
        if (test.PlaybackAnimations.Length == 0 || test.PlaybackAnimations.Any(a => !ExpressionConversion.IsBody(a)))
            throw new UserNoticeException("Select a prepared body animation. Facial animations are excluded.");
        EndTest();
        var skeletonIdentity = playback.LivePoseSkeletonIdentity();
        var loadedSkeleton = playback.CaptureLivePoseSkeleton();
        var connectedChoices = LivePoseConnections.Find(current,test);
        var connectedResolved = connectedChoices.SelectMany(c => LivePoseConnections.Resolve(current,test,c).PlaybackAnimations)
            .SelectMany(a=>a.TargetKeys).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(key=>key,key=>penumbra.Resolve(key,0),StringComparer.OrdinalIgnoreCase);
        var connectedIndex = LivePoseConnections.Match(current,test,connectedChoices,connectedResolved);
        var skeletons=CaptureAnimationSkeletonEditor(test.PlaybackAnimations,OperationToken);
        var references=skeletons.References;
        var editor=skeletons.Editor;
        screen = Screen.Analyse;
        StartStage("Checking animation bones…", .3f, RunDisk(() => BoneFilterConversion.ForEditor(true, () =>
        {
            var compatibility = editor.CheckCompatibility(current, test, OperationToken);
            if (compatibility.LivePoseReason is { } reason) throw new InvalidDataException(reason);
            var loaded = loadedSkeleton.Complete();
            var mapping = LivePoseSkeletonMapping.Build(loaded,editor.LivePoseRigs(current,test,OperationToken));
            var catalog = editor.List(current, test, OperationToken, unfiltered: false).ToDictionary(b=>b.Name);
            var bones = mapping.Allowed.Select(name=>catalog.TryGetValue(name,out var known) ? known with { Identified=true }
                : new BoneFilterConversion.Bone(name,name,"Mapped custom body bones",true,false,"")).ToArray();
            return (Bones:bones,Scope:compatibility.Scope,Mapping:mapping,Loaded:loaded,Connections:connectedChoices);
        })), result =>
        {
            RequireLivePoseMembership();
            var opened = new LivePoseEdit(mod, current, test, emote, result.Bones,result.Scope)
                { SkeletonMapping=result.Mapping, SkeletonIdentity=skeletonIdentity, BoneEditor=editor, SkeletonReferences=references,
                    LoadedSkeleton=result.Loaded,Connections=result.Connections,ConnectionIndex=connectedIndex,ConnectionMatched=connectedIndex>=0 };
            livePoseEdit = opened;
            screen = Screen.LivePose;
        }, Screen.Review);
    }

    private void TickLivePose()
    {
        if (!livePoseRecoveryChecked)
        {
            livePoseRecoveryChecked = true;
            if (livePosePreviews.Exists) Run(RecoverLivePoseStartup);
            else if (livePosePreviews.HasRecordingAssets || livePosePreviews.HasDeferredCleanup) Run(() => StartStage("Cleaning up previous previews…", .8f,
                RunDisk(() => { livePosePreviews.CleanupRecordingAssets(); return true; }, writes: true), _ => { }, screen));
            return;
        }
        if (livePoseEdit is not { } edit || screen != Screen.LivePose || stage is not null || !visible
            || ImGui.GetTime() < edit.NextPoll) return;
        edit.NextPoll = ImGui.GetTime() + .2;
        if (!supporterMembership.Latest.Active)
        {
            edit.Capturing = false;
            edit.Error = "LivePose modification requires Ko-Fi membership. You can still discard this session.";
            return;
        }
        try
        {
            // Playback redraw temporarily replaces native skeleton instances.
            // Wait for playback readiness before deciding whether the rig changed.
            if (testing is not null) return;
            RequireLivePoseSkeleton(edit);
            if (edit.ResumeOffsetsPending)
            {
                // Restore and reload the unbaked animation before asking for Undo.
                if (testing is not null) return;
                if (activeReviewTest is null || reviewPlaybackNote is null)
                    throw new UserNoticeException("Press Start Animation to reload the original animation before continuing.");
                RequireLivePoseOriginal(edit);
                edit.ResumeOffsetsPending = false;
                edit.ManualStep = LivePoseManualStep.Resume;
            }
            if (edit.ManualStep != LivePoseManualStep.None)
            {
                RequireLivePoseTimeline(edit,"Press Start Animation below to resume the selected animation.");
                if (!edit.Preview) RequireLivePoseOriginal(edit);
                var live = ReadLivePoseSession(edit);
                edit.WaitingForUnfreeze = live.Frozen;
                edit.Error = live.Frozen ? null : live.Error;
                if (edit.ManualStep == LivePoseManualStep.Resume)
                {
                    if (LivePoseCapture.Matches(live, edit.Snapshot)) ResumeLivePoseCapture(edit, live);
                    return;
                }
                // Require a stable neutral read on the captured timeline, not a
                // transient empty result caused by changing animations/redrawing.
                if (!LivePoseCapture.IsReset(live)) { edit.ResetObservedAt = null; return; }
                edit.ResetObservedAt ??= ImGui.GetTime();
                if (ImGui.GetTime() - edit.ResetObservedAt.Value < .4) return;
                var action = edit.ManualStep;
                edit.ManualStep = LivePoseManualStep.None;
                edit.ResetObservedAt = null;
                edit.OffsetsCleared = true;
                if (action == LivePoseManualStep.PreviewReset) ApplyLivePosePreview();
                else if (action == LivePoseManualStep.EditReset) RestoreLivePosePreview(false);
                else if (action == LivePoseManualStep.FreshReset) ResumeLivePoseCapture(edit, live);
                return;
            }
            if (!edit.Capturing || edit.Preview) return;
            var previousTimeline = (edit.Timeline,edit.Secondary);
            RequireLivePoseTimeline(edit,"The animation changed. Restart the selected animation before continuing capture.");
            if (edit.ApplyConnected) RequireLivePoseOriginal(edit);
            var json = ReadLivePose();
            var currentTimeline = (edit.Timeline,edit.Secondary);
            var allowed = edit.Bones.Keys.ToHashSet(StringComparer.Ordinal);
            if (edit.ApplyConnected && edit.CaptureTimelines is {} timelines && previousTimeline != currentTimeline)
            {
                if (edit.TransitionTransfer.Prepare(json,currentTimeline,timelines,allowed,edit.SkeletonMapping?.RenderedNames) is {} payload)
                {
                    var setter = pi.GetIpcSubscriber<ushort,string,bool>("LivePose.SetPose");
                    edit.PendingTransfer = (currentTimeline,ImGui.GetTime()+2);
                    if (!setter.HasAction) throw new UserNoticeException("LivePose could not carry your changes to the connected animation. Freeze the animation before editing it.");
                    // All checks and IPC occur on the framework thread. LivePose
                    // applies its own pose action next tick; no redraw or reset loop.
                    setter.InvokeAction(0,payload);
                }
            }
            if (edit.PendingTransfer is {} pending)
            {
                var active = LivePoseCapture.Read(json,pending.Timeline.Main,pending.Timeline.Secondary,allowed,allowFrozen:true);
                if (pending.Timeline != currentTimeline || active is {Valid:true,Rotations.Length:>0}) edit.PendingTransfer=null;
                else if (ImGui.GetTime()>pending.Deadline)
                {
                    throw new UserNoticeException("LivePose could not carry your changes to the connected animation. Freeze the animation before editing it.");
                }
            }
            edit.Snapshot = LivePoseCapture.ReadSession(json,edit.CaptureTimelines?.Timelines ?? [currentTimeline],allowed,
                allowFrozen:true,renderedBones:edit.SkeletonMapping?.RenderedNames);
            edit.Error = edit.Snapshot.Error;
        }
        catch (Exception ex) { edit.Error = ex.Message; edit.ResetObservedAt = null; }
    }

    private void RequireLivePoseOriginal(LivePoseEdit edit)
    {
        RequireLivePoseSkeleton(edit);
        RequireLivePoseTimeline(edit,"Start the original animation manually to continue editing.");
        RequirePenumbraReady(edit.Mod);
        var expected = edit.CaptureExpected ?? LivePoseExpected(edit);
        if (!PlaybackRedirects.AllResolve(expected, path => penumbra.Resolve(path, 0)))
            throw new UserNoticeException("The original animation is not loaded yet. Press Start Animation to retry.");
    }

    private void RequireLivePoseSkeleton(LivePoseEdit edit)
    {
        const string checking = "Checking the loaded skeleton after redraw…";
        const string changed = "Your character or loaded skeleton changed. Close and reopen LivePose adjustments to refresh its bone mapping.";
        if(edit.SkeletonIdentity is null)return;
        if(edit.SkeletonReferences?.PathsMatch(path=>penumbra.Resolve(path,0))==false)
            throw new UserNoticeException("Penumbra's animation skeleton changed. Reopen LivePose adjustments to refresh its bone mapping.");
        var identity=playback.LivePoseSkeletonIdentity();
        if(identity==edit.SkeletonIdentity)
        {if(edit.Error==checking)edit.Error=null;return;}
        if(identity.Split(':')[0]!=edit.SkeletonIdentity.Split(':')[0] || edit.RejectedSkeletonIdentity==identity)
            throw new UserNoticeException(changed);
        if(edit.SkeletonCheck is {IsCompleted:true} complete)
        {
            edit.SkeletonCheck=null;
            var result=complete.GetAwaiter().GetResult();
            if(result.Identity==identity)
            {
                if(!result.Matches){edit.RejectedSkeletonIdentity=identity;throw new UserNoticeException(changed);}
                edit.SkeletonIdentity=identity;
                if(edit.Error==checking)edit.Error=null;
                return;
            }
        }
        if(edit.SkeletonCheck is null)
        {
            var capture=playback.CaptureLivePoseSkeleton();var mapping=edit.SkeletonMapping;
            edit.SkeletonCheck=RunDisk(()=>(identity,mapping?.MatchesLoadedSkeleton(capture.Complete())==true));
        }
        throw new UserNoticeException(checking);
    }

    private void WaitForLivePoseReset(LivePoseManualStep action)
    {
        var edit = livePoseEdit!;
        edit.Capturing = false;
        edit.ResumeOffsetsPending = false;
        edit.ManualStep = action;
        edit.WaitingForUnfreeze = edit.Snapshot.Frozen;
        edit.ResetObservedAt = null;
        edit.Error = null;
        edit.NextPoll = 0;
    }

    private void ResumeLivePoseCapture(LivePoseEdit edit, LivePoseCapture.Snapshot live)
    {
        edit.Snapshot = live;
        edit.ManualStep = LivePoseManualStep.None;
        edit.WaitingForUnfreeze = false;
        edit.OffsetsCleared = edit.ResumeOffsetsPending = false;
        edit.Capturing = true;
        edit.Error = null;
    }

    private void StartFreshLivePoseCapture()
    {
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        RequireLivePoseOriginal(edit);
        var live = ReadLivePoseSession(edit);
        if (!LivePoseCapture.IsReset(live))
        {
            WaitForLivePoseReset(LivePoseManualStep.FreshReset);
            return;
        }
        ResumeLivePoseCapture(edit, live);
    }

    private void ExitLivePoseEditor()
    {
        EndTest(); livePoseEdit = null; screen = Screen.Review;
        reviewSummary = batchSummary = null;
    }

    private void RecoverLivePoseStartup()
    {
        screen = Screen.LivePose;
        var pending = livePosePreviews.Load()!;
        var keeping = pending.Completed == LivePosePreviewStore.PreviewCompletion.Keep;
        screen = Screen.Convert;
        StartStage(keeping ? "Completing confirmed animation preview…" : "Restoring unconfirmed animation preview…", .4f, RunDisk(() => livePosePreviews.Restore(backups), writes: true), _ =>
        {
            Run(() => penumbra.Reload(pending.Mod));
            screen = playbackSettings.IntroductionCompleted && !IntroductionSetup.NeedsStudioWelcome(playbackSettings) ? Screen.Welcome : Screen.Introduction;
            Notify(keeping ? "Your confirmed animation changes were kept." : "The unconfirmed animation preview was restored.");
        }, Screen.LivePose);
    }

    private void StartLivePoseAnimation()
    {
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        var current = edit.Preview ? review! : edit.Original;
        var test = edit.Test(current);
        var companion = ConnectedLivePoseTest(edit, current);
        RequirePenumbraReady(edit.Mod);
        playback.ValidateGender(test.PlaybackAnimations);
        EndTest();
        activeReviewTest = test;
        reviewManualTest = !playback.CanPlayAutomatically(edit.Emote) || edit.Emote.Furniture is not null && !playbackSettings.SitDozeAnywhere;
        testToken = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        testToken.CancelAfter(TimeSpan.FromMinutes(15));
        var extraSettings = modBatch is null && expressQueue is null ? TestSettingEdits(edit.Mod) : null;
        testing = backgroundWork.Start(() => playback.Test(edit.Mod, current.Session, test.Option, test.PlaybackAnimations, edit.Emote, reviewManualTest,
            playbackSettings.SitDozeAnywhere, () => RequirePenumbraReady(edit.Mod), testToken.Token, testSettings: extraSettings, connectedIdle: companion));
    }

    private void BeginLivePoseCapture()
    {
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        RequireLivePoseSkeleton(edit);
        playback.ValidateGender(edit.Test(edit.Original).PlaybackAnimations);
        RequirePenumbraReady(edit.Mod);
        var expected = LivePoseExpected(edit);
        if (!PlaybackRedirects.AllResolve(expected, path => penumbra.Resolve(path, 0)))
            throw new UserNoticeException("Enable the selected mod option before capturing. Start Animation can prepare the option for you.");
        var timeline = LivePoseTimeline();
        if (timeline.Main == 0) throw new UserNoticeException("Start the animation before capturing.");
        var companion = ConnectedLivePoseTest(edit, edit.Original);
        var ids = companion is null ? [] : LivePoseTimelineSession.Resolve(
            edit.Test(edit.Original).PlaybackAnimations.SelectMany(a => a.TargetKeys),
            companion.PlaybackAnimations.SelectMany(a => a.TargetKeys),
            emotes.LivePoseTimelines());
        var timelines = new LivePoseTimelineSession(timeline, ids);
        var json = ReadLivePose();
        var snapshot = LivePoseCapture.ReadSession(json, timelines.Timelines, edit.Bones.Keys.ToHashSet(StringComparer.Ordinal), allowFrozen:true, renderedBones:edit.SkeletonMapping?.RenderedNames);
        if (!snapshot.Valid) throw new UserNoticeException(snapshot.Error ?? "LivePose data could not be validated.");
        if (snapshot.Rotations.Length > 0 || snapshot.IgnoredFaceBones > 0)
            throw new UserNoticeException(companion is null ? "Reset the current animation's LivePose changes before starting capture."
                : "Reset LivePose changes on the startup and loop before starting capture.");
        edit.Timeline = timeline.Main; edit.Secondary = timeline.Secondary;
        edit.CaptureTimelines = timelines;
        edit.CaptureExpected = expected;
        edit.TransitionTransfer = new();
        edit.PendingTransfer = null;
        edit.Capturing = true; edit.Error = null; edit.Snapshot = snapshot; edit.NextPoll = 0;
    }

    private void PreviewLivePose()
    {
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        if (edit.ApplyAllAnimations && modBatch is not null)
            throw new UserNoticeException("Open this mod on its own to apply LivePose changes across the whole mod.");
        if (edit.PendingTransfer is not null) throw new UserNoticeException("Wait for LivePose to carry your changes, or freeze and adjust the connected animation before previewing.");
        RequireLivePoseSkeleton(edit);
        RequireLivePoseOriginal(edit);
        var snapshot = ReadLivePoseSession(edit, allowFrozen:true);
        if (!snapshot.Valid || snapshot.Rotations.Length == 0) throw new UserNoticeException(snapshot.Error ?? "Adjust at least one bone before previewing.");
        edit.Snapshot = snapshot;
        WaitForLivePoseReset(LivePoseManualStep.PreviewReset);
    }

    private void ApplyLivePosePreview()
    {
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        if (edit.ApplyAllAnimations && modBatch is not null)
            throw new UserNoticeException("Open this mod on its own to apply LivePose changes across the whole mod.");
        RequireLivePoseSkeleton(edit);
        var rotations = edit.Snapshot.Rotations.ToDictionary(r => r.Bone, r => r.Offset);
        var positions=edit.Snapshot.Rotations.Where(r=>r.Position!=Vector3.Zero).ToDictionary(r=>r.Bone,r=>r.Position);
        var primary = edit.Test(edit.Original);
        var connected = ConnectedLivePoseTest(edit, edit.Original);
        edit.PreviewScope = (connected is null ? new[] { primary } : new[] { primary, connected })
            .SelectMany(t => t.PlaybackAnimations.Select(a => new LivePosePreviewStore.EditedAnimation(t.Option.Id,a.Id))).Distinct().ToArray();
        screen = Screen.Convert;
        StartStage("Baking captured adjustments for preview…", .2f, RunDisk(() => BoneFilterConversion.ForEditor(true, () =>
        {
            edit.SkeletonReferences?.VerifyFiles(OperationToken);
            var editor = edit.BoneEditor ?? boneFilters;
            var mapping = edit.SkeletonMapping;
            if (connected is not null)
            {
                var compatibility = editor.CheckCompatibility(edit.Original, connected, OperationToken);
                if (compatibility.LivePoseReason is { } reason) throw new UserNoticeException(reason);
                var rigs = editor.LivePoseRigs(edit.Original, primary, OperationToken);
                foreach (var pair in editor.LivePoseRigs(edit.Original, connected, OperationToken)) rigs[pair.Key] = pair.Value;
                mapping = LivePoseSkeletonMapping.Build(edit.LoadedSkeleton ?? throw new UserNoticeException("Reopen LivePose adjustments to refresh the skeleton."), rigs);
            }
            Conversion baked;
            if(edit.ApplyAllAnimations)
            {
                var bulk=editor.BakeLivePoseMod(edit.Original,primary,rotations,
                    edit.LoadedSkeleton??throw new UserNoticeException("Reopen LivePose adjustments to refresh the skeleton."),OperationToken,mapping,positions);
                baked=bulk.Conversion;edit.ModBakeResult=bulk.Report;edit.PreviewScope=bulk.Edited;
            }
            else
            {
                baked=editor.BakeLivePose(edit.Original,primary,rotations,OperationToken,mapping,connected,positions);
                edit.ModBakeResult=null;
            }
            edit.SkeletonReferences?.TrackSources(baked.Writer);
            return baked;
        })), conversion =>
        {
            RequireLivePoseMembership();
            RequireLivePoseOriginal(edit);
            var cleared = ReadLivePoseSession(edit);
            if (!cleared.Valid) throw new UserNoticeException(cleared.Error ?? "LivePose data could not be validated.");
            if (!LivePoseCapture.IsReset(cleared))
                throw new UserNoticeException("The pose changed while baking. Reset it in LivePose before previewing again.");
            StartStage("Applying temporary animation preview…", .6f, RunPrepared(conversion,() =>
            {
                RequireLivePoseMembership();
                edit.SkeletonReferences?.VerifyFiles(OperationToken);
                RequirePenumbraReady(edit.Mod);
                backups.Prepare(edit.Mod, conversion, OperationToken);
                livePosePreviews.BeginEdited(edit.Mod, edit.Original, conversion.Review, edit.PreviewScope);
                conversion.Writer.Write(() => { RequireLivePoseMembership(); RequirePenumbraReady(edit.Mod); });
                backups.SaveReview(edit.Mod, conversion.Review);
                return conversion.Review;
            }, writes: true), preview =>
            {
                review = preview; edit.Preview = true; edit.Error = null;
                StartStage("Reloading the baked preview…", .9f, ReloadOnFramework(edit.Mod), _ =>
                {
                    screen = Screen.LivePose;
                    Run(StartLivePoseAnimation);
                }, Screen.LivePose);
            }, Screen.LivePose);
        }, Screen.LivePose);
    }

    private void RestoreLivePosePreview(bool discard, bool leave = false)
    {
        if (stage is not null) return;
        leave |= !supporterMembership.Latest.Active;
        discard |= leave;
        var edit = livePoseEdit!;
        EndTest(); edit.Capturing = false;
        screen = Screen.Convert;
        StartStage("Restoring the pre-edit animation…", .5f, RunDisk(() =>
        {
            // Keep may already have committed and removed its journal. Never
            // substitute the pre-edit snapshot for the installed kept version.
            return livePosePreviews.RestoreOrLoadCurrent(backups,edit.Mod,OperationToken);
        }, writes: true), result =>
        {
            if (!result.Restored)
            {
                EndTest(); livePoseEdit = null; review = result.Review;
                reviewSummary = batchSummary = null;
                if (review is not null) screen = Screen.Review;
                else { selected = null; screen = Screen.Welcome; }
                Notify("No pending LivePose preview was found. The installed mod was left unchanged.");
                return;
            }
            var original = result.Review!;
            review = edit.Original = original; edit.Preview = edit.RecoveryFailed = false;
            edit.OffsetsCleared = true;
            StartStage("Reloading the pre-edit animation…", .85f, ReloadOnFramework(edit.Mod), _ =>
            {
                if (discard) ResetLivePoseWorkspace(leave);
                else
                {
                    screen = Screen.LivePose;
                    edit.ResumeOffsetsPending = true;
                    edit.Error = null;
                    Run(StartLivePoseAnimation);
                }
            }, Screen.LivePose);
        }, Screen.LivePose);
    }

    private void DrawLivePosePage()
    {
        if (livePoseEdit is not { } edit)
        {
            PadPlan(18);
            using (fonts?.Heading.Push()) ImGui.TextUnformatted("LivePose preview recovery");
            ImGui.TextWrapped("An unconfirmed preview needs to be restored before editing more animations. If the mod was changed or removed, restore it first so LalaLabs can safely recover the pre-edit version.");
            if (DrawReviewButton("Retry preview recovery", new Vector2(-1, 34 * Scale))) Run(RecoverLivePoseStartup);
            if (DrawCenteredLink("Abandon preview recovery", FontAwesomeIcon.Times)) livePoseAbandonPrompt = true;
            return;
        }
        DrawLivePoseWorkspace(edit);
    }

    private void KeepLivePoseChanges()
    {
        if (stage is not null) return;
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        var live = ReadLivePoseSession(edit);
        if (!live.Valid) throw new UserNoticeException(live.Error ?? "LivePose data could not be validated.");
        if (live.Rotations.Length > 0)
            throw new UserNoticeException("Clear additional LivePose changes before keeping the baked preview, or return to editing.");
        EndTest();
        screen = Screen.Convert;
        StartStage("Keeping LivePose adjustments…", .8f, RunDisk(() => { RequireLivePoseMembership(); return livePosePreviews.Keep(backups); }, writes: true), kept =>
        {
            review = kept;
            livePoseEdit = null; screen = Screen.Review; reviewSummary = batchSummary = null;
            Notify("LivePose adjustments saved.", FontAwesomeIcon.CheckCircle);
        }, Screen.LivePose);
    }

    private void ReturnLivePoseOffsets()
    {
        RequireLivePoseMembership();
        var edit = livePoseEdit!;
        edit.ManualStep = LivePoseManualStep.Resume;
        edit.Error = null;
        edit.NextPoll = 0;
    }

    private void DiscardLivePoseChanges()
        => DiscardLivePoseSession(leave: false);

    private void LeaveLivePoseEditor()
        => DiscardLivePoseSession(leave: true);

    private void DiscardLivePoseSession(bool leave)
    {
        if (stage is not null) return;
        var edit = livePoseEdit!;
        EndTest();
        edit.Capturing = edit.ResumeOffsetsPending = false;
        edit.ManualStep = LivePoseManualStep.None;
        edit.ResetObservedAt = null;
        // Discarding file edits never depends on the current emote or LivePose
        // state. Restore the journaled preview, then return to Play (or leave).
        if (edit.Preview || livePosePreviews.Exists) RestoreLivePosePreview(true, leave);
        else ResetLivePoseWorkspace(leave);
    }

    private void ResetLivePoseWorkspace(bool leave)
    {
        var edit = livePoseEdit!;
        review = edit.Original;
        reviewSummary = batchSummary = null;
        if (leave) { ExitLivePoseEditor(); return; }
        edit.Capturing = edit.Preview = edit.OffsetsCleared = edit.ResumeOffsetsPending = false;
        edit.ManualStep = LivePoseManualStep.None;
        edit.ResetObservedAt = null;
        edit.Timeline = edit.Secondary = 0;
        edit.CaptureTimelines = null;
        edit.CaptureExpected = null;
        edit.PendingTransfer = null;
        edit.NextPoll = 0;
        edit.Error = null;
        edit.Snapshot = new([], 0, null);
        screen = Screen.LivePose;
    }

    private void BackToLivePoseEditing()
    {
        if (stage is not null) return;
        RequireLivePoseMembership();
        WaitForLivePoseReset(LivePoseManualStep.EditReset);
    }

    private void CancelLivePoseManualStep()
    {
        var edit = livePoseEdit!;
        edit.ManualStep = LivePoseManualStep.None;
        edit.ResetObservedAt = null;
        edit.Error = null;
        // If the user has already reset, offer Undo/fresh capture instead of
        // silently losing the saved snapshot or baking it twice.
        if (!edit.Preview)
        {
            edit.OffsetsCleared = true;
            edit.ManualStep = LivePoseManualStep.Resume;
            edit.NextPoll = 0;
        }
    }

    private void DrawLivePoseConfirmation(Vector2 window, Vector2 size, bool focus)
    {
        if (livePoseConfirm is not { } choice) return;
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { livePoseConfirm = null; return; }
        var scale = Scale;
        var panelSize = new Vector2(Math.Min(330 * scale, size.X - 32 * scale), 236 * scale);
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window, window + size, Tint(.025f, .05f, .06f, .68f));
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(18 * scale));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Modify with LivePose?");
        ImGui.SetCursorScreenPos(panel + new Vector2(18, 55) * scale);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + panelSize.X - 36 * scale);
        ImGui.TextUnformatted("Confirm that this is the working version of the animation you intend to use. Converting it again may affect your LivePose adjustments.\n\nYou can preview your changes before keeping them.");
        ImGui.PopTextWrapPos();
        ImGui.SetCursorScreenPos(panel + new Vector2(18 * scale, panelSize.Y - 48 * scale));
        var half = (panelSize.X - 44 * scale) / 2;
        if (DrawReviewButton("Cancel", new Vector2(half, 32 * scale))) livePoseConfirm = null;
        ImGui.SameLine(0, 8 * scale);
        if (Primary("Continue", new Vector2(half, 32 * scale), out _)) { livePoseConfirm = null; Run(() => OpenLivePoseEditor(choice.Test, choice.Emote)); }
    }
    private void DrawAbandonLivePoseRecovery(Vector2 window, Vector2 size)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { livePoseAbandonPrompt = false; return; }
        var panelSize = new Vector2(Math.Min(330 * Scale, size.X - 32 * Scale), 245 * Scale);
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window, window + size, Tint(.025f, .05f, .06f, .68f));
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * Scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(18 * Scale));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Abandon recovery?");
        ImGui.SetCursorScreenPos(panel + new Vector2(18, 58) * Scale);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + panelSize.X - 36 * Scale);
        ImGui.TextWrapped("This leaves the installed mod exactly as it is. An unconfirmed preview may remain applied. Your backups and a copy of the recovery record are kept, but automatic recovery will stop.");
        ImGui.PopTextWrapPos();
        ImGui.SetCursorScreenPos(panel + new Vector2(18 * Scale, panelSize.Y - 48 * Scale));
        var half = (panelSize.X - 44 * Scale) / 2;
        if (DrawReviewButton("Cancel", new(half, 32 * Scale))) livePoseAbandonPrompt = false;
        ImGui.SameLine(0, 8 * Scale);
        if (DrawReviewButton("Abandon recovery", new(half, 32 * Scale)))
        {
            livePoseAbandonPrompt = false;
            Run(() =>
            {
                screen = Screen.Convert;
                StartStage("Archiving preview recovery…", .5f, RunDisk(() => { livePosePreviews.AbandonRecovery(); return true; }, writes: true), _ =>
                {
                    livePoseEdit = null; review = null; selected = null; screen = Screen.Welcome;
                    Notify("Recovery abandoned. Installed mod files were left unchanged.");
                }, Screen.LivePose);
            });
        }
    }
}
