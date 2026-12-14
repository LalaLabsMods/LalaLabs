using System.Diagnostics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.Player;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using LalaTrainer.Core;
using NativePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace LalaLabs;

internal sealed class BypassPoseException()
    : InvalidOperationException("Bypass Emote needs the default pose for your current stance. Switch to that pose and test again.");

internal sealed class PlaybackGenderMismatchException(string message) : UserNoticeException(message);

internal sealed partial class Playback(Penumbra penumbra, IFramework framework, IObjectTable objects, IPlayerState playerState,
    ICondition conditions, IUnlockState unlocks, IChatGui chat, Func<string, byte[]?> readGameFile)
{
    private PlaybackTrace? diagnosticTrace;
    private LalaTrainer.Runtime.NativeRead? traceReader;
    internal Func<bool> DiagnosticsEnabled { get; set; } = () => false;
    private int diagnosticEpoch;
    internal int DiagnosticEpoch => Volatile.Read(ref diagnosticEpoch);
    internal void CancelDiagnosticCapture()
    {
        Interlocked.Increment(ref diagnosticEpoch);
        diagnosticTrace?.Stop();diagnosticTrace=null;traceReader=null;
    }
    internal System.Text.Json.Nodes.JsonObject? PlaybackTraceSnapshot() => diagnosticTrace?.Snapshot();
    internal void EndDiagnosticTrace()
    {
        diagnosticTrace?.Request("End test requested", "Preview cleanup follows; not an emote stop command");
        diagnosticTrace?.Stop();
    }
    internal unsafe void TickPlaybackTrace()
    {
        if(!DiagnosticsEnabled())return;
        var trace = diagnosticTrace;
        if (trace is null || !trace.ReserveSample()) return;
        try
        {
            var player = RequirePlayer();
            var sample = DiagnosticRuntimeEvidence.TraceBodyControls(player.Address, trace,traceReader ??= new());
            var actor = (Character*)player.Address;
            sample["MainTimeline"] = actor->Timeline.TimelineSequencer.GetSlotTimeline(0);
            sample["SecondaryTimeline"] = actor->Timeline.TimelineSequencer.GetSlotTimeline(1);
            sample["StandingPose"] = ReadPoseIndex(player.Address, EmoteController.PoseType.Idle);
            trace.Sample(sample);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { trace.Sample(new() { ["Unavailable"] = "Character not ready for playback trace" }); }
    }

    private unsafe LalafellGender PlayerGender => RenderedAppearance.Gender(RequireRenderedHuman()->RaceSexId);
    internal LalafellGender TestGender => PlayerGender;
    internal LalafellGender? AvailableTestGender
    {get{try{return PlayerGender;}catch(ModelLoadingException){return null;}}}
    internal Task<LalafellGender> WaitForTestCharacter(CancellationToken token)
        =>PlaybackTick(()=>{_ = RequirePlayer();return PlayerGender;},cancellationToken:token);
    internal unsafe string EditingCharacter=>(objects.LocalPlayer?.Address??throw new UserNoticeException("Your character is unavailable. Reopen the bone editor after loading."))
        +":"+RequireRenderedHuman()->RaceSexId;

    private unsafe Human* RequireRenderedHuman()
    {
        var player = objects.LocalPlayer ?? throw new UserNoticeException("Your character is not ready to test.");
        var draw = ((Character*)player.Address)->DrawObject;
        if (draw == null || draw->GetObjectType() != ObjectType.CharacterBase
            || ((CharacterBase*)draw)->GetModelType() != CharacterBase.ModelType.Human)
            throw new ModelLoadingException();
        return (Human*)draw;
    }

    private unsafe ushort RenderedFace
    {
        get
        {
            var human = RequireRenderedHuman();
            var skeleton = human->Skeleton;
            if (skeleton == null || skeleton->PartialSkeletonCount is < 1 or > 16)
                throw new ModelLoadingException();
            Span<byte> buffer = stackalloc byte[1024];
            // Face appearance IDs can share a different animation skeleton. Ask
            // the rendered model's resolver, including its active EST selection,
            // instead of comparing Customize.FaceType to an fXXXX animation path.
            for (uint partial = 0; partial < skeleton->PartialSkeletonCount; partial++)
            {
                buffer.Clear();
                var path = human->ResolveSklbPath(buffer, partial);
                if (FacialConversion.FaceSkeletonId(System.Text.Encoding.UTF8.GetString(path)) is { } id) return id;
            }
            throw new UserNoticeException("Your character's facial animation skeleton could not be identified. Wait for the model to load and try again.");
        }
    }
    internal unsafe DeferredDiagnostic CaptureDiagnostic(ModEntry? mod = null, ModSession? session = null,
        TestOption? option = null, AnimationCase[]? animations = null, bool includeSourceSkeletons = false,DeferredDiagnostic? prepared=null,
        IReadOnlyDictionary<string,string>? expectedLocals=null)
    {
        if(!DiagnosticsEnabled())throw new UserNoticeException("Enable diagnostics capture in Settings before creating reports.");
        var deferred = prepared ?? new DeferredDiagnostic();
        try
        {
            var human = RequireRenderedHuman();
            var snapshot = prepared?.Root ?? DiagnosticCharacter.Capture(objects.LocalPlayer!.Address, human->RaceSexId, deferred);
            var actor = (BattleChara*)objects.LocalPlayer!.Address;
            snapshot["ActivePose"] = new System.Text.Json.Nodes.JsonObject
            {
                ["Posture"] = actor->EmoteController.GetPosture().ToString(),
                ["StandingPose"] = ReadPoseIndex(objects.LocalPlayer!.Address,EmoteController.PoseType.Idle),
                ["GroundSitPose"] = ReadPoseIndex(objects.LocalPlayer!.Address,EmoteController.PoseType.GroundSit),
                ["ChairSitPose"] = ReadPoseIndex(objects.LocalPlayer!.Address,EmoteController.PoseType.Sit),
                ["DozePose"] = ReadPoseIndex(objects.LocalPlayer!.Address,EmoteController.PoseType.Doze),
                ["MainTimeline"] = ((Character*)objects.LocalPlayer!.Address)->Timeline.TimelineSequencer.GetSlotTimeline(0),
                ["SecondaryTimeline"] = ((Character*)objects.LocalPlayer!.Address)->Timeline.TimelineSequencer.GetSlotTimeline(1),
            };
            snapshot["RenderedFace"] = human->Customize.Data[(int)CustomizeIndex.FaceType];
            try { snapshot["RenderedFaceSkeleton"] = RenderedFace; }
            catch (UserNoticeException ex) { snapshot["RenderedFaceSkeletonUnavailable"] = ex.Message; }
            if (includeSourceSkeletons)
            {
                var sources = new System.Text.Json.Nodes.JsonArray();
                snapshot["ResolvedSourceSkeletons"] = sources;
                // Alias paths can claim a different race than the PAP header, so inspect
                // every supported source race. Resolve on the framework; read on the worker.
                var resolvedDefinitions = new Dictionary<string, Lazy<object?>>(StringComparer.OrdinalIgnoreCase);
                foreach (var race in ModScanner.Priority.Append("C1101").Append("C1201").Distinct())
                {
                    var model = race.ToLowerInvariant();
                    var key = $"chara/human/{model}/skeleton/base/b0001/skl_{model}b0001.sklb";
                    var entry = new System.Text.Json.Nodes.JsonObject { ["GamePath"] = key };
                    sources.Add(entry);
                    try
                    {
                        var resolved = penumbra.Resolve(key, objects.LocalPlayer!.ObjectIndex);
                        entry["ResolvedPathHash"] = DiagnosticRuntimeEvidence.PathHash(resolved);
                        var local = Path.IsPathFullyQualified(resolved);
                        entry["IsLocalOverride"] = local;
                        if (!local) { entry["Status"] = "Game default; base definitions are reported with the asset"; continue; }
                        if (!resolvedDefinitions.TryGetValue(resolved, out var definition))
                        {
                            definition = new Lazy<object?>(() =>
                            {
                                using var file = File.OpenRead(resolved);
                                if (file.Length > 2 * 1024 * 1024) throw new InvalidDataException("Resolved source skeleton exceeds the diagnostic limit.");
                                var bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
                                return PapInspector.DiagnosticSkeletonDefinitions(bytes);
                            });
                            resolvedDefinitions[resolved] = definition;
                        }
                        deferred.Put(entry, "Definitions", () => definition.Value);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { entry["Unavailable"] = ex.Message; }
                }
            }
            if (mod is not null && session is not null && option is not null && animations is not null)
            {
                var paths = new System.Text.Json.Nodes.JsonArray();
                snapshot["PenumbraResolvedTargets"] = paths;
                foreach (var key in animations.SelectMany(a => a.TargetKeys).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var path = new System.Text.Json.Nodes.JsonObject { ["GamePath"] = key };
                    paths.Add(path);
                    try
                    {
                        var resolved = penumbra.Resolve(key, objects.LocalPlayer!.ObjectIndex);
                        path["ResolvedPathHash"] = DiagnosticRuntimeEvidence.PathHash(resolved);
                        path["ResolvedToGamePath"] = string.Equals(resolved, key, StringComparison.OrdinalIgnoreCase);
                        var local = expectedLocals is not null ? expectedLocals.GetValueOrDefault(key) : ModScanner.Files(session, option)[key]?.GetValue<string>();
                        if (local is not null)
                        {
                            var selectedPath = SampleCollector.ResolveLocalPap(session.Directory, local);
                            path["SelectedFilePathHash"] = DiagnosticRuntimeEvidence.PathHash(selectedPath);
                            path["ResolvedToSelectedFile"] = DiagnosticRuntimeEvidence.PathHash(selectedPath) == DiagnosticRuntimeEvidence.PathHash(resolved);
                        }
                        path["ExpectedFileHash"] = animations.Select(a => a.PreparedTargetHashes?.GetValueOrDefault(key)).FirstOrDefault(hash => hash is not null);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { path["Unavailable"] = ex.Message; }
                }
                try { if(prepared is null)snapshot["PenumbraSettings"] = penumbra.DiagnosticSettings(mod, objects.LocalPlayer!.ObjectIndex); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { snapshot["PenumbraSettingsUnavailable"] = ex.Message; }
            }
            deferred.Root = snapshot; return deferred;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { deferred.Root = new() { ["CapturedUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["Unavailable"] = ex.Message }; return deferred; }
    }
    private string NofflebonesSkeleton => $"chara/human/{LalafellVersions.Race(PlayerGender)}/skeleton/base/b0001/skl_{LalafellVersions.Race(PlayerGender)}b0001.sklb";
    private const string NofflebonesNoEars = "1892C9B9C0997B99754CDE643F3D084C012CDBABCC1AA6CF6B926EE3EFFFB103";
    internal void ValidateGender(IEnumerable<AnimationCase> animations)
    {
        ValidateGender(animations,PlayerGender);
    }
    internal static void ValidateGender(IEnumerable<AnimationCase> animations,LalafellGender gender)
    {
        if (animations.Any(animation => animation.Gender != LalafellGender.Shared && animation.Gender != gender))
            throw new PlaybackGenderMismatchException($"This version requires a {(gender == LalafellGender.Male ? "female" : "male")} Lalafell character to test. Switch versions or characters.");
    }
    public bool IsUnlocked(EmoteDisplay emote) => playerState.IsLoaded && emote.Emote is { } row && unlocks.IsEmoteUnlocked(row);
    internal unsafe (ushort Main, ushort Secondary) LivePoseTimeline()
    {
        _ = RequirePlayer();
        var player = objects.LocalPlayer ?? throw new UserNoticeException("A local character is required.");
        if (conditions[ConditionFlag.InCombat]) throw new UserNoticeException("Leave combat before capturing LivePose changes.");
        var character = (Character*)player.Address;
        return (character->Timeline.TimelineSequencer.GetSlotTimeline(0), character->Timeline.TimelineSequencer.GetSlotTimeline(1));
    }
    internal unsafe (ushort Main,ushort Secondary) DiagnosticTimeline()
    {
        _ = RequirePlayer();
        var character=(Character*)objects.LocalPlayer!.Address;
        return(character->Timeline.TimelineSequencer.GetSlotTimeline(0),character->Timeline.TimelineSequencer.GetSlotTimeline(1));
    }
    public bool CanPlayAutomatically(EmoteDisplay emote) => emote.StandingPose is not null || emote.Furniture is not null || emote.GroundSitPose is not null || emote.Emote is not null
        && emote.Command.StartsWith('/');

    internal static EmoteDisplay PoseDisplay(EmoteDisplay display, AnimationCase[] animations)
        => PosePlaybackSelection.Required(animations.SelectMany(a=>a.TargetKeys)) is { } required
            ? display with { StandingPose=required.Standing,GroundSitPose=required.Ground,Furniture=required.Furniture }
            : display;

    public async Task<string> Test(ModEntry mod, ModSession session, TestOption option, AnimationCase[] animations,
        EmoteDisplay display, bool manual, bool sitDozeAnywhere, Action requireReady, CancellationToken token, bool exactFiles = false,
        ConnectedLipSyncPlayback.Selection? connectedBody = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>>? testSettings = null, ReviewTest? connectedIdle = null,
        bool recordingRestart = false)
    {
        display = PoseDisplay(display,animations);
        var trace = new PlaybackTrace(enabled:DiagnosticsEnabled());
        diagnosticTrace?.Stop();
        diagnosticTrace = DiagnosticsEnabled() ? trace : null;
        trace.Request("Test started", manual ? "Manual playback" : "Automatic playback");
        var safetyEvidence = new List<AnimationSafetyEvent>();
        using var safetyScope = AnimationSafetyLog.Capture(safetyEvidence);
        try
        {
            if (connectedBody is not null) trace.Request("Connected lip-sync animation selected",
                $"Option={connectedBody.Option.Id}; Animation={connectedBody.Animation.Id}");
            var result = await RunTest(mod, session, option, animations, display, manual, sitDozeAnywhere, requireReady, token, trace,
                exactFiles || connectedBody is not null || connectedIdle is not null, connectedBody, testSettings, connectedIdle, recordingRestart).ConfigureAwait(false);
            trace.Request("Preparation completed");
            return result;
        }
        catch (Exception ex)
        {
            if (ex is AnimationSafetyException safety)
                AnimationSafetyLog.Add(new("PlaybackGate", "Blocked", safety.Code, safety.Message, ""));
            trace.Request("Preparation failed", ex is OperationCanceledException ? "Cancelled" : ex.GetType().Name);
            trace.Request("Preview cleanup requested");
            penumbra.RequestCleanup(token);
            if (ex is not (OperationCanceledException or ModInstallMissingException) && mod.IsMissing())
                throw new ModInstallMissingException();
            throw;
        }
        finally
        {
            foreach (var animation in animations)
            {
                lock (animation)
                {
                animation.CrashPrevention.AddRange(safetyEvidence);
                if (animation.CrashPrevention.Count > 128) animation.CrashPrevention.RemoveRange(0, animation.CrashPrevention.Count - 128);
                }
            }
        }
    }

    private async Task<string> RunTest(ModEntry mod, ModSession session, TestOption option, AnimationCase[] animations,
        EmoteDisplay display, bool manual, bool sitDozeAnywhere, Action requireReady, CancellationToken token, PlaybackTrace trace, bool exactFiles,
        ConnectedLipSyncPlayback.Selection? connectedBody, IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>>? testSettings, ReviewTest? connectedIdle,
        bool recordingRestart)
    {
        if(animations.Any(a=>a.SafetyBlocked)) throw new UserNoticeException("This animation is blocked by the safety list.");
        if (animations.Any(a => a.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true))
            throw new AnimationSafetyException("PreviouslyBlocked", "This animation failed crash-prevention checks. Restore and rescan it before testing again.");
        var (expected, optionConditions) = await Task.Run(() =>
            (ConnectedLipSyncPlayback.Verify(session, option, animations, connectedBody, token), new ModOptionConditions(session)), token)
            .ConfigureAwait(false);
        expected = IncludeSafetyCompanions(session, option, animations, expected);
        if (connectedIdle is not null)
        {
            foreach (var pair in PlaybackRedirects.VerifyFiles(session, connectedIdle.Option, connectedIdle.PlaybackAnimations, token))
                if (!expected.TryAdd(pair.Key, pair.Value) && !string.Equals(expected[pair.Key],pair.Value,StringComparison.OrdinalIgnoreCase))
                    throw new UserNoticeException("The connected startup and loop have conflicting preview mappings.");
            expected = IncludeSafetyCompanions(session, connectedIdle.Option, connectedIdle.PlaybackAnimations, expected);
            animations = animations.Concat(connectedIdle.PlaybackAnimations).Distinct().ToArray();
        }
        if (connectedBody is not null)
        {
            expected = IncludeSafetyCompanions(session, connectedBody.Option, [connectedBody.Animation], expected);
            animations = animations.Append(connectedBody.Animation).Distinct().ToArray();
        }
        if(session.Options.SelectMany(o=>o.Animations).Any(a=>a.AddedVfx is {FormatVersion:0} && a.TargetKeys.Any(expected.ContainsKey)))
            throw new UserNoticeException("This VFX needs to be updated. Open Attach VFX and replace or remove it before testing.");
        var needsSkeleton = animations.Any(animation => animation.PapTrials?.Any(
            trial => trial.Inspection == AutomaticConversion.NofflebonesInspection) == true);
        if (recordingRestart && !manual && display.StandingPose is null && display.GroundSitPose is null && display.Furniture is null)
            await PrepareRecordingRestart(requireReady,token,trace).ConfigureAwait(false);
        var initial=await PlaybackTick(()=>
        {
            token.ThrowIfCancellationRequested();requireReady();var player=RequirePlayer();ValidateGender(animations);
            var targets=expected.Keys.Any(key=>key.Contains("/animation/f",StringComparison.Ordinal))
                ?FacialConversion.PlaybackTargets(expected,RenderedFace,TestGender):expected;
            return(Player:player,Targets:targets,SkeletonPath:needsSkeleton?NofflebonesSkeleton:null);
        },cancellationToken:token).ConfigureAwait(false);
        expected=initial.Targets;
        // Validate before enabling test settings, so an already-playing idle cannot load an unchecked PAP.
        var initialSafety=await WithValidatedPlayback(initial.Player,expected,null,animations,requireReady,token,snapshot=>snapshot,
            preview:false,requireLoaded:false).ConfigureAwait(false);
        var state = await penumbra.WithPreviewLease(framework, () => RequirePlayerIdentity().Index, mod.Key, lease =>
        {
            token.ThrowIfCancellationRequested();
            requireReady();
            var player = RequirePlayerIdentity();
            if(player!=initial.Player)throw new UserNoticeException("Your character changed during the test.");
            var playbackTargets = expected;
            trace.Request("Prepare test redirects requested");
            penumbra.PrepareTest(mod, optionConditions, option, player.Address, player.Index, token, playbackTargets.Keys,
                exactFiles ? playbackTargets : null, connectedIdle?.Option ?? connectedBody?.Option,
                testSettings, lease);
            if (exactFiles) trace.Request("Verified animation preview installed", $"Selected PAP redirects: {playbackTargets.Count}");
            var ready = PlaybackRedirects.AllResolve(playbackTargets, path => penumbra.Resolve(path, player.Index));
            var skeleton = initial.SkeletonPath is {} skeletonPath ? penumbra.Resolve(skeletonPath, player.Index) : null;
            return (Player: player, Skeleton: skeleton, Expected: playbackTargets,
                Safety: initialSafety.Paths, Ready: ready);
        }, token).ConfigureAwait(false);

        if (!state.Ready)
        {
            trace.Request("Waiting for test redirects");
            try
            {
                var probes = await RedirectReadiness.Wait(() => PlaybackTick(() =>
                {
                    token.ThrowIfCancellationRequested();
                    requireReady();
                    if (RequirePlayerIdentity() != state.Player || !penumbra.IsPreview(token) || !penumbra.IsCurrent(state.Player.Index))
                        throw new UserNoticeException("Your character or collection changed during the test.");
                    return PlaybackRedirects.AllResolve(state.Expected, path => penumbra.Resolve(path, state.Player.Index));
                }, delay: TimeSpan.FromMilliseconds(1), cancellationToken: token), token).ConfigureAwait(false);
                trace.Request("Test redirects ready", $"Readiness probes: {probes}");
            }
            catch (UserNoticeException ex) when (ex.Message == RedirectReadiness.UnavailableNotice)
            {
                await PlaybackTick(() => TraceRedirectMismatches(state.Expected, state.Player.Index, trace),
                    cancellationToken: token).ConfigureAwait(false);
                throw;
            }
        }
        var preparedSafety=await WithValidatedPlayback(state.Player,state.Expected,initialSafety.Files,animations,requireReady,token,
            snapshot=>snapshot,requireLoaded:false).ConfigureAwait(false);
        state.Safety=preparedSafety.Paths;
        var checkedFiles=preparedSafety.Files;
        void AcceptSafety(ValidatedPlayback snapshot)
        {
            if(initial.SkeletonPath is not null)
            {
                var body=snapshot.Files.FirstOrDefault(f=>f.ResourceKey.Contains("/animation/a",StringComparison.OrdinalIgnoreCase));
                if(body is null||!Path.IsPathFullyQualified(body.ResolvedSkeleton)||body.Hash!=NofflebonesNoEars)
                    throw new UserNoticeException("Activate the verified Lalafell Nofflebones skeleton before using Test.");
                state.Skeleton=body.ResolvedSkeleton;
            }
            state.Safety=snapshot.Paths;checkedFiles=snapshot.Files;
        }
        AcceptSafety(preparedSafety);
        var redraw = await WithValidatedPlayback(state.Player,state.Expected,checkedFiles,animations,requireReady,token,snapshot =>
        {
            token.ThrowIfCancellationRequested();
            requireReady();
            var player = RequirePlayerIdentity();
            if (player != state.Player || !penumbra.IsCurrent(player.Index))
                throw new UserNoticeException("Your character or collection changed during the test.");
            AcceptSafety(snapshot);
            // Wrap the event task so the game-thread callback only queues the redraw.
            trace.Request("Redraw requested");
            return (Completion: penumbra.BeginRedraw(player.Address, player.Index), Player: player);
        },requireLoaded:false).ConfigureAwait(false);
        // The notification is advisory. Other appearance plugins may redraw too;
        // actual loaded resources, not callback delivery, determine readiness.
        _=redraw.Completion.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        using var refreshScope=new PlaybackRefreshScope(playbackRefresh,async()=>
        {
            await WithValidatedPlayback(redraw.Player,state.Expected,checkedFiles,animations,requireReady,token,snapshot=>
            {VerifyWinningPaps(state.Expected,redraw.Player.Index,trace);AcceptSafety(snapshot);return true;},settle:true).ConfigureAwait(false);
        });

        var positionTargets = await Task.Run(() => PreparePosition(state.Expected, animations.SelectMany(a => a.TargetKeys), session, animations), token).ConfigureAwait(false);

        var bypassRefused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watchingBypass = false;
        var bypassRecovery = new BypassRecovery();
        EmoteStartSnapshot? beforeEmote = null;
        void GuardEmoteRequest()
        {
            token.ThrowIfCancellationRequested();
            requireReady();
            if (mod.IsMissing()) throw new ModInstallMissingException();
            var player = RequirePlayer();
            if (player != redraw.Player || !penumbra.IsCurrent(player.Index))
                throw new UserNoticeException("Your character or collection changed during the test.");
            ValidateGender(animations);
            VerifyWinningPaps(state.Expected,player.Index,trace);
            VerifySafetyUnchanged(state.Safety,CaptureSafetyPaths(state.Expected,player.Index,animations),checkedFiles);
        }

        void OnChatMessage(IHandleableChatMessage message)
        {
            var body = message.Message.TextValue;
            if (EmoteStartDetection.IsBypassRefusal(message.Sender.TextValue, body))
                bypassRefused.TrySetResult();
        }

        async Task<bool> RecoverBypassIfNeeded()
        {
            if (!bypassRefused.Task.IsCompletedSuccessfully) return false;
            var recovered = await bypassRecovery.TryRecover(
                () => PrepareBypassIdle(mod, redraw.Player, GuardEmoteRequest, token, trace), async () =>
                {
                    var retryFiles = await Task.Run(() => VerifySafetyFiles(state.Safety, token), token).ConfigureAwait(false);
                    if (!SafetyFilesSame(checkedFiles,retryFiles))
                        throw new AnimationSafetyException("ValidatedFileChanged", "An animation or skeleton changed before retry. No emote was requested.");
                    await PlaybackTick(() =>
                    {
                        GuardEmoteRequest();
                        var retryPlayer = RequirePlayer();
                        if (ReadPoseIndex(retryPlayer.Address, EmoteController.PoseType.Idle) != 0
                            || !Landed(retryPlayer.Address) || BypassHasActiveEmote(retryPlayer.Address))
                            throw new BypassPoseException();
                        // Earlier refusal messages may arrive together. Reset only after
                        // recovery, immediately before the new command on the game thread.
                        bypassRefused = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        beforeEmote = ObserveEmoteStart(RequirePlayer().Address, display);
                        trace.Request("Bypass recovery retry requested", "Standing idle Pose 0 confirmed");
                        if (!TrySendEmoteCommand(display.Command, trace)) throw new BypassPoseException();
                        if (recordingRestart) Volatile.Write(ref recordingStartedAt, PositionClock);
                    }, cancellationToken: token).ConfigureAwait(false);
                    try { await bypassRefused.Task.WaitAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                    return !bypassRefused.Task.IsCompletedSuccessfully;
                }, token).ConfigureAwait(false);
            if (!recovered) throw new BypassPoseException();
            return true;
        }

        try
        {
            await WithValidatedPlayback(redraw.Player,state.Expected,checkedFiles,animations,requireReady,token,snapshot =>
            {
                AcceptSafety(snapshot);
                token.ThrowIfCancellationRequested();
                if (mod.IsMissing()) throw new ModInstallMissingException();
                requireReady();
                var player = RequirePlayer();
                ValidateGender(animations);
                if (player != redraw.Player || !penumbra.IsCurrent(player.Index))
                    throw new UserNoticeException("Your character or collection changed during the test.");
                penumbra.StopRedrawWait();
                ArmPosition(positionTargets, player.Address, token,recordingRestart);
                VerifyWinningPaps(state.Expected, player.Index,trace);
                VerifySafetyUnchanged(state.Safety, CaptureSafetyPaths(state.Expected, player.Index, animations), checkedFiles);
                if (state.Skeleton is { } checkedSkeleton && !string.Equals(checkedSkeleton,
                        penumbra.Resolve(NofflebonesSkeleton, player.Index), StringComparison.OrdinalIgnoreCase))
                    throw new UserNoticeException("The active skeleton changed during the test.");
                if (manual || display.StandingPose is not null || display.GroundSitPose is not null || display.Furniture is not null) return true;
                if (state.Expected.Keys.Any(key => key.Contains("/animation/a",StringComparison.OrdinalIgnoreCase)))
                    beforeEmote = ObserveEmoteStart(player.Address,display);
                if (!IsUnlocked(display))
                {
                    // Bypass Emote can queue its warning to chat after the command returns.
                    chat.ChatMessage += OnChatMessage;
                    watchingBypass = true;
                }
                if (!TrySendEmoteCommand(display.Command, trace))
                    throw new UserNoticeException("The emote command could not be sent. Try again in game.");
                if (recordingRestart) Volatile.Write(ref recordingStartedAt, PositionClock);
                return true;
            },settle:true).ConfigureAwait(false);

            if (watchingBypass)
            {
                try { await bypassRefused.Task.WaitAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false); }
                catch (TimeoutException) { }
                await RecoverBypassIfNeeded().ConfigureAwait(false);
            }
            if (beforeEmote is not null && EmoteStartDetection.Restricted(beforeEmote.Posture))
            {
                var started = await WaitForEmoteStart(beforeEmote,display,state.Expected,GuardEmoteRequest,token,trace).ConfigureAwait(false);
                if (started == EmoteStartResult.Started) return "Selected animation started in your current posture. Check playback.";
                if (started == EmoteStartResult.Refused)
                {
                    trace.Request("Emote did not start during complete unchanged-posture observations");
                    if (await ExitTestPosture(GuardEmoteRequest,token,trace).ConfigureAwait(false))
                    {
                        var retryFiles = await Task.Run(() => VerifySafetyFiles(state.Safety,token),token).ConfigureAwait(false);
                        if (!SafetyFilesSame(checkedFiles,retryFiles))
                            throw new AnimationSafetyException("ValidatedFileChanged", "An animation or skeleton changed before retry. No emote was requested.");
                        var retryBefore = await PlaybackTick(() =>
                        {
                            GuardEmoteRequest();
                            var observed = ObserveEmoteStart(RequirePlayer().Address,display,inspectControls:true);
                            if (!TrySendEmoteCommand(display.Command,trace)) throw new UserNoticeException("The emote command could not be sent.");
                            return observed;
                        },cancellationToken:token).ConfigureAwait(false);
                        var retried = await WaitForEmoteStart(retryBefore,display,state.Expected,GuardEmoteRequest,token,trace).ConfigureAwait(false);
                        if (await RecoverBypassIfNeeded().ConfigureAwait(false))
                            return "Emote requested after returning to idle Pose 0. Confirm the animation played.";
                        return retried == EmoteStartResult.Started ? "Selected animation started after standing up. Check playback."
                            : UnconfirmedEmoteNotice;
                    }
                }
                return UnconfirmedEmoteNotice;
            }
        }
        finally
        {
            if (watchingBypass) chat.ChatMessage -= OnChatMessage;
        }

        if (display.Furniture is { } furniture)
        {
            if (!sitDozeAnywhere) return FurniturePose.DisabledNotice;
            var requiredPosture = furniture.Stance == FurnitureStance.Doze ? TestPosture.Doze : TestPosture.ChairSit;
            if (!await EnsureTestStance(requiredPosture,GuardEmoteRequest,token,trace).ConfigureAwait(false))
                return UnconfirmedEmoteNotice;
            if(furniture.Stance==FurnitureStance.Doze)
                return await TestDozeLoop(mod,state.Expected,redraw.Player,GuardEmoteRequest,token,trace).ConfigureAwait(false);
            if (furniture.SeatedCommand is not null)
                return await TestSeatedEmote(mod, furniture, display, state.Expected, redraw.Player,
                    GuardEmoteRequest, token, trace).ConfigureAwait(false);
            return await TestPose(mod, furniture.PlaybackPose, redraw.Player, GuardEmoteRequest, token,
                furniture.Stance == FurnitureStance.ChairSit ? EmoteController.PoseType.Sit : EmoteController.PoseType.Doze, trace).ConfigureAwait(false);
        }
        if (display.GroundSitPose is { } targetPose)
        {
            if (!await EnsureTestStance(TestPosture.GroundSit,GuardEmoteRequest,token,trace).ConfigureAwait(false))
                return UnconfirmedEmoteNotice;
            return await TestPose(mod, targetPose, redraw.Player, GuardEmoteRequest, token, EmoteController.PoseType.GroundSit, trace,
                PosePlaybackSelection.NeedsEntryReplay(animations.SelectMany(a => a.TargetKeys))).ConfigureAwait(false);
        }
        if (!manual && display.StandingPose is { } standingPose)
        {
            if (!await EnsureTestStance(TestPosture.Standing,GuardEmoteRequest,token,trace).ConfigureAwait(false))
                return UnconfirmedEmoteNotice;
            return await TestPose(mod, standingPose, redraw.Player, GuardEmoteRequest, token, EmoteController.PoseType.Idle, trace,
                PosePlaybackSelection.NeedsEntryReplay(animations.SelectMany(a => a.TargetKeys))).ConfigureAwait(false);
        }

        return manual ? "Test option ready. Play the emote in game." : "Emote requested. Confirm the animation played.";
    }

    private async Task<string> TestPose(ModEntry mod, int target, (nint Address, int Index) expectedPlayer,
        Action requireReady, CancellationToken token, EmoteController.PoseType type, PlaybackTrace trace, bool replayEntry = false)
    {
        int? ReadPose()
        {
            token.ThrowIfCancellationRequested();
            requireReady();
            var player = RequirePlayer();
            if (player != expectedPlayer || !penumbra.IsCurrent(player.Index))
                throw new UserNoticeException("Your character or collection changed during the test.");
            return ReadPoseIndex(player.Address, type);
        }

        async Task<int?> WaitForPose(int? previous)
        {
            var started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3))
            {
                var pose = await PlaybackTick(ReadPose, delay: TimeSpan.FromMilliseconds(150),
                    cancellationToken: token).ConfigureAwait(false);
                if (pose.HasValue && pose != previous) return pose;
            }
            return null;
        }

        var initial = await PlaybackTick(() =>
        {
            if (mod.IsMissing()) throw new ModInstallMissingException();
            var pose = ReadPose();
            var lastPose = EmoteController.GetAvailablePoses(type);
            var available = target >= 0 && target <= lastPose && lastPose < 16;
            return (Pose: pose, LastPose: lastPose, Started: available && (pose.HasValue || StartPose(type, trace)));
        }, cancellationToken: token).ConfigureAwait(false);

        var current = initial.Pose;
        if (initial.Started && current is null) current = await WaitForPose(null).ConfigureAwait(false);
        // CurrentPose changes before its entry animation finishes. If already in
        // the requested pose, leave it once and cycle back to trigger its start.
        // Starting the stance above already plays the entry; don't cycle twice.
        var replayPending = replayEntry && initial.Pose == target;
        if (replayPending && initial.LastPose == 0)
            return "Trigger this pose's starting transition manually in game; no alternate pose is available to replay it automatically.";
        if (replayPending) trace.Request("Pose entry replay requested", type.ToString());
        var selection = initial.Started ? await PosePlaybackSelection.Cycle(current, target, initial.LastPose, replayPending,
            forceEntry => PlaybackTick(() =>
            {
                if (mod.IsMissing()) throw new ModInstallMissingException();
                var pose = ReadPose();
                return (Pose: pose, Sent: pose.HasValue && (pose != target || forceEntry) && TrySendEmoteCommand("/cpose", trace));
            }, delay: TimeSpan.FromMilliseconds(500), cancellationToken: token), WaitForPose).ConfigureAwait(false)
            : (Current: current, LastSeen: current);
        current = selection.Current;
        var lastSeen = selection.LastSeen;

        if (current == target) return "";
        if (type == EmoteController.PoseType.Idle)
            return $"Couldn’t confirm the standing idle pose. Stand still with your weapon sheathed, then test again or use /cpose to select Pose {target}.";
        if (type != EmoteController.PoseType.GroundSit)
            return $"Couldn’t confirm the {(type == EmoteController.PoseType.Sit ? "chair-sit" : "doze")} pose. Trigger it manually and use /cpose to select Pose {target}.";
        var status = lastSeen is { } poseIndex ? $"Last detected ground-sit pose: {poseIndex}. " : "";
        return $"{status}Couldn’t confirm Pose {target}. Use /groundsit and /cpose to test it manually.";
    }

    private static unsafe int? ReadPoseIndex(nint address, EmoteController.PoseType type)
    {
        var state = NativePlayerState.Instance();
        var character = (BattleChara*)address;
        var posture = type switch
        {
            EmoteController.PoseType.Idle => EmoteController.Posture.Normal,
            EmoteController.PoseType.Sit => EmoteController.Posture.SittingInChair,
            EmoteController.PoseType.Doze => EmoteController.Posture.Dozing,
            _ => EmoteController.Posture.SittingOnGround,
        };
        return state != null && state->IsLoaded && character->EmoteController.GetPosture() == posture
            && (type != EmoteController.PoseType.Idle || !character->IsWeaponDrawn)
            ? state->CurrentPose(type) : null;
    }

    private static unsafe bool StartPose(EmoteController.PoseType type, PlaybackTrace trace)
    {
        // /cpose changes the current stance; never cycle a seated or weapon pose for an idle test.
        if (type == EmoteController.PoseType.Idle) return false;
        if (type == EmoteController.PoseType.GroundSit) return TrySendEmoteCommand("/groundsit", trace);
        var agent = AgentEmote.Instance();
        if (agent == null) return false;
        // Hidden furniture emotes enter their stance without changing settings in other plugins.
        trace.Request("Furniture emote requested", type.ToString());
        agent->ExecuteEmote(type == EmoteController.PoseType.Sit ? (ushort)96 : (ushort)88, null, false, false);
        return true;
    }

    private static unsafe bool TrySendEmoteCommand(string command, PlaybackTrace trace)
    {
        var ui = UIModule.Instance();
        if (ui == null || !command.StartsWith('/'))
        {
            trace.Request("Emote command unavailable");
            return false;
        }

        var input = Utf8String.FromString($"{command} motion");
        trace.Request("Emote command requested", command);
        try { ui->ProcessChatBoxEntry(input); }
        finally { input->Dtor(true); }
        return true;
    }

    public bool IsPreviewActor(nint address) => playerState.IsLoaded && objects.LocalPlayer?.Address == address
        && !conditions[ConditionFlag.BetweenAreas] && !conditions[ConditionFlag.BetweenAreas51] && !conditions[ConditionFlag.InCombat];

    public unsafe void Jump(nint previewActor)
        => _ = RequestJump(previewActor);

    private unsafe bool RequestJump(nint previewActor)
    {
        const uint jumpActionId = 2;
        if (!IsPreviewActor(previewActor)) return false;
        var actions = ActionManager.Instance();
        return actions != null && actions->UseAction(ActionType.GeneralAction, jumpActionId);
    }

    private unsafe (nint Address, int Index) RequirePlayer()
    {
        var player=RequirePlayerIdentity();
        if (!RenderedAppearance.IsLalafell(RequireRenderedHuman()->RaceSexId))
            throw new UserNoticeException("Automatic playback testing requires a Lalafell character.");
        return player;
    }

    private (nint Address,int Index) RequirePlayerIdentity()
    {
        if (objects.LocalPlayer is not { } player || !playerState.IsLoaded || conditions[ConditionFlag.BetweenAreas]
            || conditions[ConditionFlag.BetweenAreas51] || conditions[ConditionFlag.InCombat])
            throw new UserNoticeException("Test in the world when your character is ready.");
        return (player.Address, player.ObjectIndex);
    }

    private void VerifyWinningPaps(Dictionary<string, string> expected, int playerIndex, PlaybackTrace? trace = null)
    {
        if (!PlaybackRedirects.AllResolve(expected, path => penumbra.Resolve(path, playerIndex)))
        {
            if (trace is not null) TraceRedirectMismatches(expected, playerIndex, trace);
            throw new UserNoticeException("The selected animation changed during test setup. Test again or check conflicting mods.");
        }
    }

    private void TraceRedirectMismatches(Dictionary<string, string> expected, int playerIndex, PlaybackTrace trace)
    {
        static string Identity(string value) => ModScanner.Hash(System.Text.Encoding.UTF8.GetBytes(value.Replace('\\', '/').ToLowerInvariant()));
        var count = 0;
        foreach (var (key, wanted) in expected)
        {
            var resolved = penumbra.Resolve(key, playerIndex);
            if (PlaybackRedirects.AllResolve(new() { [key] = wanted }, _ => resolved)) continue;
            trace.Request("Test redirect mismatch", $"Target={Identity(key)}; ExpectedPath={Identity(wanted)}; ResolvedPath={Identity(resolved)}; Local={Path.IsPathFullyQualified(resolved)}");
            if (++count >= 8) break;
        }
    }
}

