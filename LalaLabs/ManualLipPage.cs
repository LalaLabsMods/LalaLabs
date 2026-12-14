using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly Func<string, byte[]?> manualLipGame;
    private ManualLipEdit? manualLipEdit;
    private sealed record ManualLipReplacement(ModEntry Mod, Review Original, ReviewTest Test, EmoteDisplay Emote, ManualLipConversion.Inspection Inspection);
    private ManualLipReplacement? manualLipReplacement;
    private bool manualLipDiscardPrompt;
    private bool manualLipClearPrompt;
    private bool manualLipLeaveHome;
    private void RequireManualLipMembership()
    {
        if (!supporterMembership.Latest.Active)
            throw new UserNoticeException("Lip-sync creation requires Ko-Fi membership.");
    }
    private sealed class ManualLipEdit(ModEntry mod, Review original, ReviewTest test, EmoteDisplay emote, double duration)
    {
        internal readonly ModEntry Mod = mod;
        internal Review Original = original;
        internal Review? RecordingReview;
        internal readonly int Option = test.Option.Id, Body = test.PlaybackAnimations.First().Id;
        internal readonly int[] Bodies = test.PlaybackAnimations.Select(a => a.Id).ToArray();
        internal readonly EmoteDisplay Emote = emote;
        internal readonly bool LoopOnly=ManualLipConversion.RecordsLoopOnly(test);
        internal readonly VocalTiming Timing = new() { Duration = duration };
        internal readonly VocalMarkerHistory Undo = new();
        internal readonly PendingVocalCapture Pending = new();
        internal bool Recording, BotPreview, Preview, EditingGenerated, Follow = true, GenerateOptions, SeenPlayback;
        internal bool ResumeChat;
        internal ManualLipGenerationSettings? LastGeneration;
        internal int MarkerColour,HoldColour;
        internal void LoadGenerationSettings()
        {
            var keys=Test(Original).PlaybackAnimations.SelectMany(a=>a.TargetKeys).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var previous=Original.Session.Options.Single(o=>o.Id==Option).Animations.FirstOrDefault(a=>a.ManualVocalTiming is not null
                &&a.LipSyncBodyTargets?.Any(keys.Contains)==true);
            if(previous?.ManualVocalTiming is not {} timing)return;
            LastGeneration=ManualLipGenerationSettings.From(previous);
            LastGeneration.Apply(Timing,ref ResumeChat);
        }
        internal string[] ReplaceLipMotions = [];
        internal double? ConfirmationReadyAt;
        internal double? Hold;
        internal double LastTime, ViewStart;
        internal float ViewSeconds = 20;
        internal int Selected = -1, DragEdge;
        internal VocalMarker? DragOriginal;
        internal double DragStart;
        internal bool DragChanged;
        internal VocalTimelineMode TimelineMode;
        internal double? PlacementStart;
        internal double PlacementEnd;
        internal bool PlacementDragged;
        internal int PlacementColour;
        internal void CancelTimelineGesture(){DragOriginal=null;PlacementStart=null;}
        internal float RobotMouth;
        internal string? TimingWarning;
        internal double LastObservedAt;
        internal bool LimitNotified;
        internal bool ClockFailureReported;
        internal ReviewTest Test(Review current)
        {
            var option = current.Session.Options.Single(o => o.Id == Option);
            return new(option, option.Animations.Where(a => Bodies.Contains(a.Id)).ToArray());
        }
        internal void Remember()
        {
            Undo.Capture(Timing.Markers);
        }
        internal void FinishHold()
        {
            if (VocalMarkerCapture.Finish(Timing, ref Hold, LastTime, Remember,HoldColour)) Selected = Timing.Markers.Count - 1;
        }
    }

    private string? ManualLipUnavailable(ReviewTest test, EmoteDisplay emote)
        => modBatch is not null || expressQueue is not null ? "Open this mod in standard conversion to create lip sync."
        : GenderLinked(test) ? "Unlink male and female versions to create lip sync for one version."
        : ManualLipConversion.SelectionReason(test) is { } reason ? reason
        : !playback.CanPlayAutomatically(emote) ? "This animation needs a manual trigger and cannot record vocal timing yet."
        : null;

    private void OpenManualLip(ReviewTest test, EmoteDisplay emote)
    {
        RequireManualLipMembership();
        if (ManualLipUnavailable(test, emote) is { } reason) throw new UserNoticeException(reason);
        var current = review!; var mod = selected!;
        RequirePenumbraReady(mod); EndTest();
        screen = Screen.Analyse;
        StartStage("Checking lip-sync creation…", .3f, RunDisk(() =>
        {
            livePosePreviews.CleanupRecordingAssets();
            var performance = ManualLipConversion.SelectPerformance(current, test, OperationToken);
            return (Test: performance, Inspection: ManualLipConversion.InspectForCreation(current, performance, OperationToken));
        }, writes: true), inspected =>
        {
            RequireManualLipMembership();
            if (inspected.Inspection.ExistingLipMotions.Length > 0)
            {
                manualLipReplacement = new(mod, current, inspected.Test, emote, inspected.Inspection);
                screen = Screen.Review;
            }
            else { manualLipEdit = new(mod, current, inspected.Test, emote, inspected.Inspection.Duration);manualLipEdit.LoadGenerationSettings(); screen = Screen.ManualLip; }
        }, Screen.Review);
    }

    private double? ManualLipTime()
    {
        var view = playback.PositionView;
        return activeReviewTest is not null && testing is null && view.Visible
            && view.Position(Playback.PositionClock) is { } position && view.Duration is { } duration
            && manualLipEdit is { } edit && Math.Abs(duration - edit.Timing.Duration) < .1
            ? position * duration : null;
    }

    private void TickManualLip()
    {
        if (manualLipEdit is not { } edit || stage is not null) return;
        if (!supporterMembership.Latest.Active)
        {
            edit.CancelTimelineGesture();
            edit.FinishHold(); edit.Recording = edit.BotPreview = edit.GenerateOptions = false;
            edit.TimingWarning = "Lip-sync creation requires Ko-Fi membership. You can still discard this session.";
            return;
        }
        if (testing is not null && visible && !docked) return;
        edit.ConfirmationReadyAt??=Playback.PositionClock;
        var time = ManualLipTime();
        if (time is null && !edit.SeenPlayback && activeReviewTest is not null && visible && !docked
            && VocalTimingClock.AwaitingConfirmation(Playback.PositionClock,edit.ConfirmationReadyAt.Value,playback.RecordingStartedAt)) return;
        if (!visible || docked || screen != Screen.ManualLip || time is null || playback.PositionView.Finished)
        {
            if(!visible||docked||screen!=Screen.ManualLip)edit.CancelTimelineGesture();
            edit.Pending.Clear();
            if (visible && !docked && screen == Screen.ManualLip && edit.SeenPlayback && time is null && edit.Recording)
            {
                edit.TimingWarning=PlaybackClockMessages.RecordingFailure(playback.RecordingClockIssue(edit.Timing.Duration),hadClock:true);
                if(!edit.ClockFailureReported){playback.RecordClockFailure(edit.Timing.Duration);edit.ClockFailureReported=true;}
            }
            else if (visible && !docked && screen == Screen.ManualLip && !edit.SeenPlayback && time is null && activeReviewTest is not null)
            {
                edit.TimingWarning=PlaybackClockMessages.RecordingFailure(playback.RecordingClockIssue(edit.Timing.Duration));
                if(!edit.ClockFailureReported){playback.RecordClockFailure(edit.Timing.Duration);edit.ClockFailureReported=true;}
            }
            edit.FinishHold(); edit.Recording = edit.BotPreview = false; return;
        }
        var now = Playback.PositionClock;
        if (edit.SeenPlayback && edit.Recording && VocalTimingClock.Unreliable(edit.LastTime, time.Value, now - edit.LastObservedAt, playback.PositionView.Speed))
        {
            edit.FinishHold(); edit.Recording = false;
            edit.TimingWarning = "Recording stopped because playback timing changed. Your markers are kept. Restart playback to continue.";
        }
        if (time < edit.LastTime - .2)
        {
            // A loop starts a new pass. Do not turn a held mark into a song-long span.
            edit.FinishHold(); edit.Recording = edit.BotPreview = false;
        }
        edit.LastTime = Math.Clamp(time.Value, 0, edit.Timing.Duration);
        edit.LastObservedAt = now;
        edit.SeenPlayback = true;
    }

    private void StartManualLip(bool botPreview)
    {
        RequireManualLipMembership();
        var edit = manualLipEdit!;
        if (!edit.Preview && !edit.EditingGenerated && edit.ReplaceLipMotions.Length > 0 && edit.RecordingReview is null)
        {
            EndTest(); screen = Screen.Analyse;
            StartStage("Preparing recording without the existing facial animation…", .3f,
                RunDisk(() => ManualLipConversion.PrepareRecording(edit.Original, edit.Option, edit.Body, edit.ReplaceLipMotions, OperationToken,
                    paths => livePosePreviews.TrackRecordingAssets(edit.Mod, edit.Original, paths), edit.Bodies), writes: true), prepared =>
                {
                    edit.RecordingReview = prepared; screen = Screen.ManualLip;
                    if (visible && !docked) Run(() => StartManualLip(botPreview));
                }, Screen.ManualLip);
            return;
        }
        edit.FinishHold(); edit.LastTime = 0; edit.SeenPlayback = false; edit.ConfirmationReadyAt=null;
        edit.Pending.Clear();
        edit.TimingWarning = null;edit.ClockFailureReported=false; edit.LastObservedAt = Playback.PositionClock;
        var playbackReview = edit.Preview || edit.EditingGenerated ? review! : edit.RecordingReview ?? review!;
        StartReviewTest(playbackReview, edit.Test(playbackReview), edit.Emote,
            exactFiles: edit.RecordingReview is not null && !edit.Preview && !edit.EditingGenerated, recordingRestart: true);
        edit.Recording = !botPreview; edit.BotPreview = botPreview;
    }

    private void LeaveManualLip()
        => RequestManualLipLeave(home: false);

    private void RequestManualLipLeave(bool home)
    {
        if (stage is not null || manualLipEdit is not { } edit) return;
        edit.FinishHold(); edit.Recording = false;
        if (edit.Timing.Markers.Count > 0 || edit.Preview || livePosePreviews.Exists)
        { manualLipLeaveHome = home; manualLipDiscardPrompt = true; return; }
        CompleteManualLipLeave(home);
    }

    private void CompleteManualLipLeave(bool home)
    {
        var edit = manualLipEdit!;
        manualLipDiscardPrompt = false;
        if (edit.Preview || livePosePreviews.Exists) { RestoreManualLip(leave: true, home: home); return; }
        edit.FinishHold(); EndTest();
        if (livePosePreviews.HasRecordingAssets)
        {
            screen = Screen.Convert;
            StartStage("Finishing lip-sync recording…", .8f, RunDisk(() => { livePosePreviews.CleanupRecordingAssets(); return true; }, writes: true),
                _ => { manualLipEdit = null; reviewSummary = null; screen = home ? Screen.Welcome : Screen.Review; }, Screen.ManualLip);
            return;
        }
        manualLipEdit = null;
        reviewSummary = null; screen = home ? Screen.Welcome : Screen.Review;
    }

    private void ResolvePendingManualLip(ManualLipEdit edit)
    {
        var time=ManualLipTime();
        VocalMarkerCapture.PrepareGeneration(edit.Pending,edit.Timing,ref edit.Hold,Playback.PositionClock,time,edit.Remember);
        if(time is {} value)edit.LastTime=Math.Clamp(value,0,edit.Timing.Duration);
    }

    private void GenerateManualLip()
    {
        RequireManualLipMembership();
        var edit = manualLipEdit!;
        ResolvePendingManualLip(edit);
        edit.FinishHold(); edit.Recording = edit.BotPreview = false;
        edit.Timing.Validate();
        edit.GenerateOptions = false;
        // Continue editing auditions the generated files, but a new bake must
        // always start from the pre-generation snapshot and clean mappings.
        if(edit.EditingGenerated || livePosePreviews.Exists)
        {RestoreManualLip(afterwards:GenerateManualLip);return;}
        var generation=ManualLipGenerationSettings.From(edit.Timing,edit.ResumeChat);
        // Copy UI-owned data before crossing into the worker thread.
        var timing = new VocalTiming { Duration = edit.Timing.Duration, Opening = edit.Timing.Opening,
            OffsetSeconds = edit.Timing.OffsetSeconds, Markers = [..edit.Timing.Markers] };
        var resumeChat = edit.ResumeChat;
        var replacing = edit.ReplaceLipMotions.ToArray();
        EndTest(); RequirePenumbraReady(edit.Mod); screen = Screen.Convert;
        StartStage("Generating Natural lip sync…", .3f,
            RunDisk(() => { RequireManualLipMembership(); return ManualLipConversion.Generate(edit.Original, edit.Option, edit.Body, timing, manualLipGame, OperationToken, resumeChat, replacing, edit.Bodies); }), conversion =>
        {
            StartStage("Applying temporary lip-sync preview…", .7f, RunPrepared(conversion, () =>
            {
                RequireManualLipMembership();
                RequirePenumbraReady(edit.Mod);
                backups.Prepare(edit.Mod, conversion, OperationToken);
                livePosePreviews.BeginEdited(edit.Mod, edit.Original, conversion.Review,
                    edit.Bodies.Select(id => new LivePosePreviewStore.EditedAnimation(edit.Option, id)).ToArray(), conversion.Writer.PreparedAssetPaths.ToArray());
                conversion.Writer.Write(() => { RequireManualLipMembership(); RequirePenumbraReady(edit.Mod); });
                backups.SaveReview(edit.Mod, conversion.Review);
                return conversion.Review;
            }, writes: true), result =>
            {
                review = result; edit.Preview = true; edit.EditingGenerated=false;edit.LastGeneration=generation;
                StartStage("Reloading lip-sync preview…", .9f, ReloadOnFramework(edit.Mod), _ =>
                { screen = Screen.ManualLip; if (visible && !docked) Run(() => StartManualLip(true)); }, Screen.ManualLip);
            }, Screen.ManualLip);
        }, Screen.ManualLip);
    }

    private void RestoreManualLip(bool leave = false, bool home = false,Action? afterwards=null)
    {
        var edit = manualLipEdit!;
        edit.FinishHold(); edit.Recording = edit.BotPreview = false; EndTest(); screen = Screen.Convert;
        StartStage("Restoring the animation…", .5f, RunDisk(() => livePosePreviews.RestoreOrLoadCurrent(backups, edit.Mod, OperationToken), writes: true), restored =>
        {
            review = restored.Review ?? throw new UserNoticeException("The preview could not be restored. Reopen the mod to recover it.");
            edit.Original = review; edit.RecordingReview = null; edit.Preview = edit.EditingGenerated = false; reviewSummary = null;
            StartStage("Reloading the animation…", .9f, ReloadOnFramework(edit.Mod), _ =>
            {
                if (leave) { manualLipEdit = null; screen = home ? Screen.Welcome : Screen.Review; }
                else
                {
                    screen = Screen.ManualLip;
                    if(restored.Restored)afterwards?.Invoke();
                    else if(afterwards is not null)Notify("The previous preview could not be confirmed. Check your settings and generate again.",FontAwesomeIcon.ExclamationTriangle);
                }
            }, Screen.ManualLip);
        }, Screen.ManualLip);
    }

    private void ContinueManualLip()
    {
        RequireManualLipMembership();
        if(stage is not null || manualLipEdit is not {Preview:true} edit)return;
        edit.FinishHold();EndTest();
        edit.Preview=false;edit.EditingGenerated=true;
        edit.LastGeneration?.Apply(edit.Timing,ref edit.ResumeChat);
        Run(()=>StartManualLip(false));
    }

    private void KeepManualLip()
    {
        RequireManualLipMembership();
        var edit = manualLipEdit!; EndTest(); screen = Screen.Convert;
        StartStage("Keeping the new lip sync…", .8f, RunDisk(() =>
        {
            RequireManualLipMembership();
            var current = review!;
            var option = current.Session.Options.Single(o => o.Id == edit.Option);
            PlaybackRedirects.VerifyFiles(current.Session, option, option.Animations.Where(a => edit.Bodies.Contains(a.Id)
                || !edit.Original.Session.Options.Single(o => o.Id == edit.Option).Animations.Any(old => old.Id == a.Id)).ToArray(), OperationToken);
            return livePosePreviews.Keep(backups);
        }, writes: true), kept =>
        { review = kept; manualLipEdit = null; reviewSummary = null; screen = Screen.Review; Notify("Lip sync saved.", FontAwesomeIcon.CheckCircle); }, Screen.ManualLip);
    }

    private void DrawManualLipPage()
    {
        // Transport and marker actions are mouse-only in this editor.
        ImGuiP.PushItemFlag(ImGuiItemFlags.NoNav, true);
        try { DrawManualLipWorkspace(); }
        finally { ImGuiP.PopItemFlag(); }
    }

    private void DrawManualLipWorkspace()
    {
        if (manualLipEdit is not { } edit) { screen = Screen.Review; return; }
        ImGui.SetScrollX(0);
        PadPlan(16);
        var headingAt = ImGui.GetCursorScreenPos();
        if (DrawReviewButton("##manual-lip-back", new(22 * Scale, 26 * Scale))) { Run(LeaveManualLip); return; }
        DrawGlyph(FontAwesomeIcon.ChevronLeft, headingAt + new Vector2(11, 13) * Scale, Accent);
        if (ImGui.IsItemHovered()) ShowTooltip("Back to animations");
        using (fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(headingAt + new Vector2(27 * Scale, (26 * Scale - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted("Create lip sync");
        }
        using (fonts?.Small.Push())
        {
            var label = edit.Emote.Name + " · " + ReviewOptionLabel(edit.Test(edit.Original).Option.Label).Name;
            ImGui.SetCursorScreenPos(headingAt + new Vector2(27, 30) * Scale);
            ImGui.TextColored(Muted, FitSingleLine(label, ImGui.GetContentRegionAvail().X));
            if (ImGui.IsItemHovered()) ShowTooltip(label);
        }
        if (!edit.Preview && !edit.EditingGenerated && livePosePreviews.Exists)
        {
            ImGui.TextWrapped("A temporary preview needs restoring before you can continue.");
            if (DrawReviewButton("Restore preview", new(-1, 30 * Scale))) Run(() => RestoreManualLip());
            return;
        }
        var time = ManualLipTime();
        var mouthTarget = time is { } t ? edit.Timing.Strength(t) : 0;
        if (edit.Hold is { } hold && time is { } heldTime)
            mouthTarget = Math.Max(mouthTarget, VocalTiming.MarkerStrength(new(hold, heldTime), heldTime));
        var mouthSpeed = mouthTarget > edit.RobotMouth ? .055f : .10f;
        edit.RobotMouth += (mouthTarget - edit.RobotMouth) * (1 - MathF.Exp(-Math.Clamp(ImGui.GetIO().DeltaTime, 0, .1f) / mouthSpeed));
        manualLipMouth = edit.RobotMouth;
        var heroAt = ImGui.GetCursorScreenPos();
        var pageWidth = ImGui.GetContentRegionAvail().X;
        try { DrawMascot(MascotExpression.Recording, .8f); }
        finally { manualLipMouth = 0; }
        var heroDraw = ImGui.GetWindowDrawList();
        var musicTint = Accent with { W = time is null ? .45f : .85f };
        DrawGlyph(FontAwesomeIcon.Music, heroAt + new Vector2(pageWidth / 2 - 77 * Scale, 59 * Scale), musicTint);
        DrawGlyph(FontAwesomeIcon.Music, heroAt + new Vector2(pageWidth / 2 + 75 * Scale, 76 * Scale), musicTint);
        var badgeText = testing is not null ? "Starting animation…" : activeReviewTest is not null&&time is null&&playback.RecordingStartedAt is not null ? "Confirming animation timing…" : edit.Preview ? "Generated preview"
            : edit.EditingGenerated ? "Editing generated lip sync" : edit.Recording && time is not null ? "Recording vocals" : time is not null ? "Playing animation" : "Ready to record";
        using (fonts?.Body.Push())
        {
            var badgeWidth = ImGui.CalcTextSize(badgeText).X + 36 * Scale;
            var badgeAt = SnapToPixel(ImGui.GetCursorScreenPos() + new Vector2((pageWidth - badgeWidth) / 2, 0));
            heroDraw.AddRectFilled(badgeAt, badgeAt + new Vector2(badgeWidth, 24 * Scale), Tint(.075f, .15f, .21f), 12 * Scale);
            heroDraw.AddRect(badgeAt, badgeAt + new Vector2(badgeWidth, 24 * Scale), Tint(.30f, .48f, .56f), 12 * Scale);
            heroDraw.AddCircleFilled(badgeAt + new Vector2(13, 12) * Scale, 4 * Scale,
                ImGui.GetColorU32(edit.Recording && time is not null ? new Vector4(1, .47f, .47f, 1) : Accent));
            heroDraw.AddText(SnapToPixel(badgeAt + new Vector2(24 * Scale, (24 * Scale - ImGui.GetTextLineHeight()) / 2)), ImGui.GetColorU32(Accent), badgeText);
            ImGui.Dummy(new Vector2(0, 28 * Scale));
        }
        PadPlan(6);
        if(edit.LoopOnly)
        {
            using(fonts?.Small.Push())Center("Markers repeat with the dance loop.",Muted);
            if(ImGui.IsItemHovered())ShowTooltip("Record one repeat of the dance. Lip sync is added to its repeating loop; the startup animation stays unchanged.");
            PadPlan(4);
        }
        DrawVocalPlaybackPanel(edit, time);
        PadPlan(10);
        var earlyCapture = !edit.SeenPlayback && activeReviewTest is not null && playback.RecordingStartedAt is not null;
        ImGui.BeginDisabled(edit.Preview || time is null && !earlyCapture || playback.PositionView.Finished || edit.TimingWarning is not null
            || edit.Timing.Markers.Count >= VocalTiming.MarkerLimit);
        bool marking, mousePressed;
        try
        {
            DrawVocalAction("Mark vocals", FontAwesomeIcon.Microphone, new(-1, 42 * Scale), true);
            marking = ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left);
            mousePressed = ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left, false);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(time is null && !earlyCapture || playback.PositionView.Finished
                ? "Press Play above and wait for the animation position, then tap or hold to mark vocals."
                : "Tap for a syllable, or hold for a vocal phrase.");
        }
        finally { ImGui.EndDisabled(); }
        if (!edit.Preview && (time is not null || earlyCapture) && !playback.PositionView.Finished && !PromptOpen && stage is null && edit.TimingWarning is null)
        {
            if (mousePressed) { edit.Recording = true; edit.BotPreview = false;edit.HoldColour=edit.MarkerColour; }
            if (time is not null) edit.LastTime = Math.Clamp(time.Value, 0, edit.Timing.Duration);
            if (edit.Recording)
            {
                var count = edit.Timing.Markers.Count;
                if (time is null) edit.Pending.Sample(Playback.PositionClock, mousePressed, marking,edit.HoldColour);
                else
                {
                    var hadPending=edit.Pending.HasEvents;
                    edit.Pending.Flush(edit.Timing, ref edit.Hold, Playback.PositionClock, time.Value, edit.Remember);
                    if(hadPending&&edit.Hold is not null)edit.HoldColour=edit.Pending.Colour;
                    VocalMarkerCapture.Sample(edit.Timing, ref edit.Hold, time.Value, mousePressed, marking, edit.Remember,edit.HoldColour);
                }
                if (edit.Timing.Markers.Count > count) edit.Selected = edit.Timing.Markers.Count - 1;
            }
        }
        using (fonts?.Small.Push())
        {
            PadPlan(3);
            Center("Tap for a syllable · Hold for a vocal phrase", Muted);
        }
        PadPlan(10);
        if (edit.Timing.Markers.Count >= VocalTiming.MarkerLimit && !edit.LimitNotified)
        { edit.LimitNotified = true; Notify("The vocal marker limit (4,096) has been reached. Remove some markers to add more.", FontAwesomeIcon.ExclamationTriangle); }
        if (edit.TimingWarning is { } timingWarning)
        {
            using (fonts?.Small.Push()) ImGui.TextWrapped(timingWarning);
            PadPlan(6);
        }
        if (!edit.Preview)
        {
            ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null || edit.Timing.Markers.Count == 0 || edit.Pending.HasEvents&&time is null);
            try
            {
                if (DrawVocalAction("Generate & test", FontAwesomeIcon.Flask, new(-1, 36 * Scale), true))
                {
                    ResolvePendingManualLip(edit);
                    edit.FinishHold(); edit.Recording = false;
                    edit.GenerateOptions = true;
                }
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)&&edit.Pending.HasEvents&&time is null)
                    ShowTooltip("Waiting for the animation clock to confirm your early vocal marks before generating.");
            }
            finally { ImGui.EndDisabled(); }
        }
        else
        {
            ImGui.BeginDisabled(!supporterMembership.Latest.Active);
            if (Primary("Keep lip sync", new(-1, 36 * Scale), out _)) Run(KeepManualLip);
            ImGui.EndDisabled();
            if (DrawReviewButton("Continue editing", new(-1, 29 * Scale))) Run(ContinueManualLip);
            if (DrawCenteredLink("Discard lip sync", FontAwesomeIcon.Times)) Run(() => RestoreManualLip(leave: true));
        }
        PadPlan(6);
        if (DrawCenteredLink("Back to animations", FontAwesomeIcon.ChevronLeft)) Run(LeaveManualLip);
        PadPlan(10);
    }

    private void DrawManualLipDiscardDialog(Vector2 window, Vector2 size)
    {
        var clear = manualLipClearPrompt;
        void Close() { manualLipDiscardPrompt = manualLipClearPrompt = false; }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { Close(); return; }
        var message = clear ? "Remove every vocal marker from this timeline? You can restore them with Undo."
            : "Your vocal markers and unsaved lip-sync changes will be discarded. The original animation will be kept.";
        var scale = Scale;
        var width = Math.Min(300 * scale, size.X - 40 * scale);
        float messageHeight;
        using (fonts?.Body.Push()) messageHeight = ImGui.CalcTextSize(message, false, width - 28 * scale).Y;
        var buttonsY = 46 * scale + messageHeight + 18 * scale;
        var dimensions = new Vector2(width, buttonsY + 46 * scale);
        var origin = SnapToPixel(window + (size - dimensions) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(window, window + size, false);
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.01f, .02f, .035f, .4f), 14 * scale);
        draw.PopClipRect();
        draw.AddRectFilled(origin, origin + dimensions, Tint(.06f, .115f, .18f), 9 * scale);
        draw.AddRect(origin, origin + dimensions, Tint(.30f, .48f, .56f), 9 * scale);
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 14) * scale);
        using (fonts?.Header.Push()) ImGui.TextUnformatted(clear ? "Clear all vocal markers?" : "Discard this lip sync?");
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 46) * scale);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - 28 * scale);
        try { using (fonts?.Body.Push()) ImGui.TextUnformatted(message); }
        finally { ImGui.PopTextWrapPos(); }
        var buttonWidth = (width - 36 * scale) / 2;
        ImGui.SetCursorScreenPos(origin + new Vector2(14 * scale, buttonsY));
        if (DrawReviewButton("Keep editing##keep-vocal-draft", new(buttonWidth, 32 * scale))) Close();
        ImGui.SetCursorScreenPos(origin + new Vector2(22 * scale + buttonWidth, buttonsY));
        if (Primary(clear ? "Clear all##clear-vocal-draft" : "Discard##discard-vocal-draft", new(buttonWidth, 32 * scale), out _))
        {
            if (clear && manualLipEdit is { } edit)
            {
                edit.FinishHold(); edit.Remember(); edit.Timing.Markers.Clear(); edit.Selected = -1;
                edit.CancelTimelineGesture(); edit.LimitNotified = false; Close();
            }
            else Run(() => CompleteManualLipLeave(manualLipLeaveHome));
        }
    }

    private void DrawManualLipReplacementDialog(ManualLipReplacement pending, Vector2 window, Vector2 size)
    {
        if (stage is not null) return;
        var scale = Scale;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { manualLipReplacement = null; return; }
        var title = pending.Inspection.RemovesExpression ? "Replace attached facial animation?" : "Replace existing lip sync?";
        var message = pending.Inspection.RemovesExpression
            ? "This animation has an attached facial expression. Generating lip sync will remove that expression and replace it with mouth-only movements."
            : "This animation already has lip sync. Generating a new one will replace it for this animation.";
        const string detail = "A backup will be kept. Files shared by other animations will stay untouched. Nothing changes until you generate a test.";
        var width = Math.Min(300 * scale, size.X - 40 * scale);
        var innerWidth = width - 28 * scale;
        float titleHeight, messageHeight, detailHeight;
        using (fonts?.Header.Push()) titleHeight = ImGui.CalcTextSize(title, false, innerWidth).Y;
        using (fonts?.Body.Push()) messageHeight = ImGui.CalcTextSize(message, false, innerWidth).Y;
        using (fonts?.Small.Push()) detailHeight = ImGui.CalcTextSize(detail, false, innerWidth).Y;
        var messageY = 14 * scale + titleHeight + 14 * scale;
        var detailY = messageY + messageHeight + 10 * scale;
        var buttonsY = detailY + detailHeight + 18 * scale;
        var dimensions = new Vector2(width, buttonsY + 46 * scale);
        var origin = SnapToPixel(window + (size - dimensions) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(window, window + size, false);
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.01f, .02f, .035f, .40f), 14 * scale);
        draw.PopClipRect();
        draw.AddRectFilled(origin, origin + dimensions, Tint(.06f, .115f, .18f), 9 * scale);
        draw.AddRect(origin, origin + dimensions, Tint(.30f, .48f, .56f), 9 * scale);
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 14) * scale);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + innerWidth);
        try { using (fonts?.Header.Push()) ImGui.TextUnformatted(title); }
        finally { ImGui.PopTextWrapPos(); }
        ImGui.SetCursorScreenPos(origin + new Vector2(14 * scale, messageY));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + dimensions.X - 28 * scale);
        draw.PushClipRect(origin + new Vector2(14 * scale), origin + dimensions - new Vector2(14 * scale), true);
        try
        {
            using (fonts?.Body.Push()) ImGui.TextUnformatted(message);
            // Text advances back to the overlay's left edge after each paragraph.
            // Anchor both paragraphs explicitly inside the card's padding.
            ImGui.SetCursorScreenPos(origin + new Vector2(14 * scale, detailY));
            using (fonts?.Small.Push()) ImGui.TextUnformatted(detail);
        }
        finally { draw.PopClipRect(); ImGui.PopTextWrapPos(); }
        var buttonWidth = (dimensions.X - 36 * scale) / 2;
        ImGui.SetCursorScreenPos(origin + new Vector2(14 * scale, buttonsY));
        if (DrawReviewButton("Cancel##replace-lips", new(buttonWidth, 32 * scale))) manualLipReplacement = null;
        ImGui.SetCursorScreenPos(origin + new Vector2(22 * scale + buttonWidth, buttonsY));
        if (Primary("Continue##replace-lips", new(buttonWidth, 32 * scale), out _))
        {
            RequireManualLipMembership();
            manualLipEdit = new(pending.Mod, pending.Original, pending.Test, pending.Emote, pending.Inspection.Duration)
                { ReplaceLipMotions = pending.Inspection.ExistingLipMotions.ToArray() };
            manualLipEdit.LoadGenerationSettings();
            manualLipReplacement = null; screen = Screen.ManualLip;
        }
    }

    private void DrawManualLipGenerateDialog(ManualLipEdit edit, Vector2 window, Vector2 size)
    {
        var scale = Scale;
        string? popupTooltip = null;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { edit.GenerateOptions = false; return; }
        var dimensions = new Vector2(Math.Min(290 * scale, size.X - 40 * scale), 282 * scale);
        var origin = SnapToPixel(window + (size - dimensions) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(window, window + size, false);
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.01f, .02f, .035f, .40f), 14 * scale);
        draw.PopClipRect();
        draw.AddRectFilled(origin, origin + dimensions, Tint(.06f, .115f, .18f), 9 * scale);
        draw.AddRect(origin, origin + dimensions, Tint(.30f, .48f, .56f), 9 * scale);
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 13) * scale);
        using (fonts?.Header.Push()) ImGui.TextUnformatted("Generate lip sync");
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 41) * scale);
        using (fonts?.Small.Push()) ImGui.TextUnformatted("Choose how far the mouth opens.");
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 65) * scale);
        ImGui.SetNextItemWidth(dimensions.X - 28 * scale);
        var opening = edit.Timing.Opening;
        if (ImGui.SliderInt("##generate-mouth-opening", ref opening, 0, 120, "%d%%", ImGuiSliderFlags.AlwaysClamp)) edit.Timing.Opening = opening;
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 98) * scale);
        const string offsetHint = "Shifts all vocal markers earlier (-) or later (+).\nUseful when mouth movements do not line up with the song.\n0.2 seconds = 200 milliseconds.";
        using (fonts?.Small.Push())
        {
            ImGui.TextUnformatted("Global offset");
            if (ImGui.IsItemHovered()) popupTooltip = offsetHint;
            var offsetLabel = edit.Timing.OffsetSeconds.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
            draw.AddText(SnapToPixel(origin + new Vector2(dimensions.X - 14 * scale - ImGui.CalcTextSize(offsetLabel).X, 98 * scale)), ImGui.GetColorU32(Accent), offsetLabel);
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 120) * scale);
        ImGui.SetNextItemWidth(dimensions.X - 28 * scale);
        var offsetStep = (int)Math.Round(edit.Timing.OffsetSeconds * 5, MidpointRounding.AwayFromZero);
        if (ImGui.SliderInt("##generate-global-offset", ref offsetStep, -5, 5, "", ImGuiSliderFlags.AlwaysClamp | ImGuiSliderFlags.NoInput))
            edit.Timing.OffsetSeconds = offsetStep / 5d;
        if (ImGui.IsItemHovered()) popupTooltip = offsetHint;
        var sliderMin = ImGui.GetItemRectMin(); var sliderMax = ImGui.GetItemRectMax();
        var halfGrab = Math.Max(ImGui.GetStyle().GrabMinSize, (sliderMax.X - sliderMin.X - 4 * scale) / 11) / 2;
        var left = sliderMin.X + 2 * scale + halfGrab; var right = sliderMax.X - 2 * scale - halfGrab;
        using (fonts?.Small.Push())
        {
            for (var step = -5; step <= 5; step++)
            {
                var x = left + (right - left) * (step + 5) / 10;
                draw.AddLine(SnapToPixel(new(x, sliderMax.Y + scale)), SnapToPixel(new(x, sliderMax.Y + (step == 0 ? 6 : 4) * scale)), ImGui.GetColorU32(step == 0 ? Accent : Muted));
                var label = (step / 5d).ToString("+0.0;-0.0;0", System.Globalization.CultureInfo.InvariantCulture);
                // Label alternating steps plus centre; every selectable position
                // still has its own tick, without crowding a narrow popup.
                if (step is -5 or -3 or 0 or 3 or 5)
                    draw.AddText(SnapToPixel(new(x - ImGui.CalcTextSize(label).X / 2, sliderMax.Y + 7 * scale)), ImGui.GetColorU32(step == 0 ? Accent : Muted), label);
            }
        }
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 174) * scale);
        ImGui.Checkbox("Continue after speaking in chat", ref edit.ResumeChat);
        if (ImGui.IsItemHovered()) popupTooltip = "Allows lip sync to resume after chat. Brief pauses may occur.";
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 204) * scale);
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, "Natural mouth movements · test before keeping");
        var buttonWidth = (dimensions.X - 36 * scale) / 2;
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 236) * scale);
        if (DrawReviewButton("Cancel##generate-lips", new(buttonWidth, 32 * scale))) edit.GenerateOptions = false;
        ImGui.SetCursorScreenPos(origin + new Vector2(22 * scale + buttonWidth, 236 * scale));
        if (Primary("Generate & test##confirm-lips", new(buttonWidth, 32 * scale), out _)) Run(GenerateManualLip);
        if (popupTooltip is not null) DrawWindowTooltip(popupTooltip, window, size);
    }

    private bool DrawVocalAction(string text, FontAwesomeIcon icon, Vector2 size, bool primary)
    {
        var clicked = primary ? Primary("##vocal-action-" + text, size, out _) : DrawReviewButton("##vocal-action-" + text, size);
        var a = ImGui.GetItemRectMin(); var b = ImGui.GetItemRectMax();
        using (fonts?.Action.Push())
        {
            var visibleText = FitSingleLine(text, Math.Max(1, b.X - a.X - 34 * Scale));
            var textSize = ImGui.CalcTextSize(visibleText);
            var left = SnapToPixel(a + new Vector2(Math.Max(6 * Scale, (b.X - a.X - textSize.X - 22 * Scale) / 2), (b.Y - a.Y - textSize.Y) / 2));
            var tint = primary ? Ink : Accent;
            DrawGlyph(icon, new(left.X + 7 * Scale, (a.Y + b.Y) / 2), tint);
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(a, b, true);
            try { draw.AddText(SnapToPixel(left + new Vector2(22 * Scale, 0)), ImGui.GetColorU32(tint), visibleText); }
            finally { draw.PopClipRect(); }
            if (visibleText != text && ImGui.IsItemHovered()) ShowTooltip(text);
        }
        return clicked;
    }

    private void DrawVocalPlaybackPanel(ManualLipEdit edit, double? time)
    {
        var scale = Scale;
        var panel = SnapToPixel(ImGui.GetCursorScreenPos());
        var width = ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        const float panelHeight = 186;
        draw.AddRectFilled(panel, panel + new Vector2(width, panelHeight * scale), Tint(.045f, .095f, .145f), 9 * scale);
        draw.AddRect(panel, panel + new Vector2(width, panelHeight * scale), Tint(.25f, .43f, .52f), 9 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(9, 9) * scale);
        ImGui.BeginDisabled(livePosePreviews.Exists && !edit.Preview && !edit.EditingGenerated);
        try
        {
            var restartAt = ImGui.GetCursorScreenPos();
            ImGui.BeginDisabled(testing is not null);
            var restartClicked=DrawReviewButton("##restart-vocals", new(27 * scale, 28 * scale));
            ImGui.EndDisabled();
            if(restartClicked)Run(() => StartManualLip(edit.Preview));
            DrawGlyph(FontAwesomeIcon.UndoAlt, restartAt + new Vector2(13.5f, 14) * scale, Accent);
            if (ImGui.IsItemHovered()) ShowTooltip("Restart animation");
            ImGui.SameLine(0, 5 * scale);
            var playAt = ImGui.GetCursorScreenPos();
            var transportActive=VocalTimingClock.TransportActive(activeReviewTest is not null,testing is not null,playback.RecordingStartedAt,playback.PositionView.Finished);
            if (Primary("##play-stop-vocals", new(27 * scale, 28 * scale), out _))
            {
                if (!transportActive) Run(() => StartManualLip(edit.Preview));
                else
                {
                    edit.FinishHold();edit.Pending.Clear();edit.Recording=edit.BotPreview=false;
                    if(testing is not null)EndTest();else EndTestFromButton();
                }
            }
            DrawGlyph(!transportActive ? FontAwesomeIcon.Play : FontAwesomeIcon.Stop,
                playAt + new Vector2(13.5f, 14) * scale, Ink);
            if (ImGui.IsItemHovered()) ShowTooltip(!transportActive?"Play and record vocals":testing is not null?"Cancel starting animation":"Stop playback");
        }
        finally { ImGui.EndDisabled(); }
        DrawVocalMarkerColour(edit,panel+new Vector2(76,12)*scale);
        using (fonts?.Small.Push())
        {
            var stamp = $"{VocalStamp(time ?? 0)} / {VocalStamp(edit.Timing.Duration)}";
            var stampWidth = ImGui.CalcTextSize(stamp).X;
            var stampAt = SnapToPixel(panel + new Vector2(width - 9 * scale - stampWidth, 16 * scale));
            draw.AddText(stampAt, ImGui.GetColorU32(Accent), stamp);
            var left = panel.X + 104 * scale; var right = Math.Max(left,stampAt.X - 9 * scale); var y = panel.Y + 23 * scale;
            draw.AddRectFilled(new(left, y - 2 * scale), new(right, y + 2 * scale), Tint(.24f, .39f, .48f), 2 * scale);
            if (time is { } seconds)
            {
                var x = left + (right - left) * (float)Math.Clamp(seconds / edit.Timing.Duration, 0, 1);
                draw.AddRectFilled(new(left, y - 2 * scale), new(x, y + 2 * scale), ImGui.GetColorU32(Accent), 2 * scale);
                draw.AddCircleFilled(new(x, y), 4 * scale, ImGui.GetColorU32(Accent));
            }
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(9, 45) * scale);
        DrawVocalTimeline(edit, time, width - 18 * scale);
        var canEdit=!edit.Preview&&supporterMembership.Latest.Active&&stage is null&&!PromptOpen;
        ImGui.SetCursorScreenPos(panel + new Vector2(9, 119) * scale);
        ImGui.BeginDisabled(!canEdit || edit.Undo.Count == 0);
        try
        {
            var undoAt=ImGui.GetCursorScreenPos();
            if (DrawReviewButton("##vocal-undo", new(32 * scale, 24 * scale)))
            { edit.FinishHold();edit.Recording=false;edit.Pending.Clear();edit.Undo.Undo(edit.Timing); edit.Selected = -1; edit.CancelTimelineGesture();edit.LimitNotified=false; }
            DrawGlyph(FontAwesomeIcon.UndoAlt,undoAt+new Vector2(16,12)*scale,Accent);
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ShowTooltip("Undo the last marker edit");
        }
        finally { ImGui.EndDisabled(); }
        ImGui.BeginDisabled(!canEdit);
        try
        {
            var groupWidth=110*scale;var groupLeft=(width-groupWidth)/2;
            Mode(VocalTimelineMode.Select,FontAwesomeIcon.MousePointer,0,"Select markers. Drag to move; drag a phrase's ends to resize.");
            Mode(VocalTimelineMode.Add,FontAwesomeIcon.PlusCircle,1,"Add markers. Click the track for a syllable; click and drag for a phrase. Works while playing or stopped.");
            Mode(VocalTimelineMode.Delete,FontAwesomeIcon.Eraser,2,"Delete markers. Click a marker to remove it. Use Undo to restore it.");
            void Mode(VocalTimelineMode mode,FontAwesomeIcon icon,int column,string hint)
            {
                var pos=panel+new Vector2(groupLeft+column*38*scale,119*scale);ImGui.SetCursorScreenPos(pos);
                var selectedMode=edit.TimelineMode==mode;
                var click=selectedMode?Primary("##vocal-mode-"+mode,new(34*scale,24*scale),out _)
                    :DrawReviewButton("##vocal-mode-"+mode,new(34*scale,24*scale));
                DrawGlyph(icon,pos+new Vector2(17,12)*scale,selectedMode?Ink:Accent);
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ShowTooltip(hint);
                if(click){edit.FinishHold();edit.CancelTimelineGesture();edit.TimelineMode=mode;}
            }
        }
        finally{ImGui.EndDisabled();}
        ImGui.SetCursorScreenPos(panel + new Vector2(width-41*scale,119*scale));
        ImGui.BeginDisabled(!canEdit || edit.Timing.Markers.Count == 0 && edit.Hold is null);
        try
        {
            var clearAt = ImGui.GetCursorScreenPos();
            if (DrawReviewButton("##clear-all-vocal-markers", new(32 * scale, 24 * scale)))
            { edit.FinishHold();edit.CancelTimelineGesture();edit.Recording = false; manualLipClearPrompt = true; }
            DrawGlyph(FontAwesomeIcon.TrashAlt, clearAt + new Vector2(16, 12) * scale, Accent);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Clear all vocal markers. You can restore them with Undo.");
        }
        finally { ImGui.EndDisabled(); }
        using (fonts?.Small.Push())
        {
            var hint=edit.TimelineMode switch{VocalTimelineMode.Add=>"Click to add · Drag for a phrase",VocalTimelineMode.Delete=>"Click a marker to delete",_=>"Drag to move · Drag ends to resize"};
            var hintSize=ImGui.CalcTextSize(hint);
            draw.AddText(SnapToPixel(panel+new Vector2((width-hintSize.X)/2,145*scale)),ImGui.GetColorU32(Muted),hint);
            draw.AddLine(panel+new Vector2(9,160)*scale,panel+new Vector2(width-9*scale,160*scale),Tint(.25f,.40f,.48f));
            var count = $"{edit.Timing.Markers.Count} markers";
            var followWidth = ImGui.CalcTextSize("Follow playback").X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;
            var countAt = SnapToPixel(panel + new Vector2(10 * scale, 166 * scale));
            var countWidth = width - 26 * scale - followWidth;
            var displayCount = ImGui.CalcTextSize(count).X <= countWidth ? count : edit.Timing.Markers.Count.ToString();
            draw.AddText(countAt, ImGui.GetColorU32(Muted), displayCount);
            if (ImGui.IsMouseHoveringRect(countAt, countAt + ImGui.CalcTextSize(displayCount))) ShowTooltip(count);
            ImGui.SetCursorScreenPos(panel + new Vector2(width - 8 * scale - followWidth, 163 * scale));
            ImGui.Checkbox("Follow playback", ref edit.Follow);
        }
        if (edit.Selected >= 0 && canEdit)
        {
            if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            { var selected=edit.Selected;edit.FinishHold();edit.Recording=false;edit.Pending.Clear();VocalTimelineEdits.Delete(edit.Timing,edit.Undo,selected);edit.Selected=-1;edit.CancelTimelineGesture();edit.LimitNotified=false; }
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(0, panelHeight * scale));
        ImGui.Dummy(new Vector2(width, 0));
    }

    private static string VocalStamp(double time) => $"{(int)Math.Max(0, time) / 60:00}:{(int)Math.Max(0, time) % 60:00}";

    private static readonly (string Name,Vector4 Colour)[] VocalMarkerColours=
    [
        ("Blue",new(.56f,.81f,.96f,1)),("Mint",new(.41f,.91f,.75f,1)),
        ("Lilac",new(.76f,.65f,.98f,1)),("Pink",new(.97f,.61f,.79f,1)),
        ("Cyan",new(.35f,.91f,.96f,1)),("White",new(.93f,.96f,.99f,1)),
    ];
    private static Vector4 VocalMarkerColour(int index)=>VocalMarkerColours[Math.Clamp(index,0,VocalMarkerColours.Length-1)].Colour;
    private void DrawVocalMarkerColour(ManualLipEdit edit,Vector2 at)
    {
        var s=Scale;ImGui.SetCursorScreenPos(SnapToPixel(at));
        ImGui.BeginDisabled(edit.Preview);
        var clicked=ImGui.InvisibleButton("##vocal-marker-colour",new(21*s,21*s));
        var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
        var draw=ImGui.GetWindowDrawList();var center=SnapToPixel(at+new Vector2(10.5f*s));
        draw.AddCircleFilled(center,5.5f*s,ImGui.GetColorU32(VocalMarkerColour(edit.MarkerColour) with{W=edit.Preview ? .45f : 1}));
        draw.AddCircle(center,8*s,ImGui.GetColorU32(hovered?Accent:Muted),24,s);
        if(hovered)ShowTooltip("Marker colour: "+VocalMarkerColours[Math.Clamp(edit.MarkerColour,0,VocalMarkerColours.Length-1)].Name
            +"\nClick to cycle through six colours. Sets the colour for new markers and the selected marker. Orange marks the active selection.");
        if(clicked)
        {
            edit.MarkerColour=(edit.MarkerColour+1)%VocalMarkerColours.Length;
            if(edit.Selected>=0&&edit.Selected<edit.Timing.Markers.Count)
            {edit.Remember();edit.Timing.Markers[edit.Selected]=edit.Timing.Markers[edit.Selected] with{Colour=edit.MarkerColour};}
        }
    }

    private void DrawVocalTimeline(ManualLipEdit edit, double? time, float width)
    {
        // Keep wheel zoom/pan local to the editor instead of also scrolling
        // the surrounding page. Both flags prevent wheel forwarding to it.
        var opened = ImGui.BeginChild("vocal-timeline-surface", new Vector2(width, 70 * Scale), false,
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try { if (opened) DrawVocalTimelineContents(edit, time, width); }
        finally { ImGui.EndChild(); }
    }

    private void DrawVocalTimelineContents(ManualLipEdit edit, double? time, float width)
    {
        var scale = Scale; var duration = edit.Timing.Duration;
        var span = Math.Min(duration, edit.ViewSeconds);
        if (edit.DragOriginal is null && edit.PlacementStart is null && edit.Follow && time is { } current && (current < edit.ViewStart || current > edit.ViewStart + span * .9))
            edit.ViewStart = Math.Clamp(current - span * .15, 0, Math.Max(0, duration - span));
        var at = SnapToPixel(ImGui.GetCursorScreenPos()); var size = new Vector2(width, 70 * scale);
        ImGui.InvisibleButton("##vocal-timeline", size);
        ImGuiP.SetItemUsingMouseWheel();
        ImGui.SetScrollX(0);
        var hovered = ImGui.IsItemHovered(); var active = ImGui.IsItemActive();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + size, Tint(.035f, .075f, .12f), 7 * scale);
        draw.AddRect(at, at + size, Tint(.25f, .40f, .48f), 7 * scale);
        float X(double t) => at.X + 8 * scale + (float)((t - edit.ViewStart) / span) * (size.X - 16 * scale);
        double Seconds(float x) => edit.ViewStart + (x - at.X - 8 * scale) / (size.X - 16 * scale) * span;
        var mouse = ImGui.GetIO().MousePos;
        var canEdit=!edit.Preview&&supporterMembership.Latest.Active&&stage is null&&!PromptOpen;
        var inTrack=hovered&&mouse.Y>=at.Y+37*scale&&mouse.Y<=at.Y+63*scale
            &&mouse.X>=at.X+7*scale&&mouse.X<=at.X+size.X-7*scale;
        draw.PushClipRect(at + new Vector2(2 * scale), at + size - new Vector2(2 * scale), true);
        var tickStep = span > 90 ? 30 : span > 40 ? 10 : 5;
        for (var second = Math.Ceiling(edit.ViewStart); second <= edit.ViewStart + span; second++)
        {
            var major = (int)second % tickStep == 0;
            draw.AddLine(new(X(second), at.Y + (major ? 25 : 30) * scale), new(X(second), at.Y + 34 * scale), Tint(.35f, .52f, .62f, major ? .9f : .45f));
            if (major)
                using (fonts?.Small.Push())
                {
                    var label = VocalStamp(second); var labelSize = ImGui.CalcTextSize(label);
                    var x = Math.Clamp(X(second) - labelSize.X / 2, at.X + 5 * scale, at.X + width - labelSize.X - 5 * scale);
                    draw.AddText(SnapToPixel(new(x, at.Y + 6 * scale)), ImGui.GetColorU32(Muted), label);
                }
        }
        draw.AddLine(at + new Vector2(7, 34) * scale, at + new Vector2(width - 7 * scale, 34 * scale), Tint(.25f, .43f, .52f));
        draw.AddRectFilled(at + new Vector2(7, 41) * scale, at + new Vector2(width - 7 * scale, 61 * scale), Tint(.095f, .18f, .23f), 5 * scale);
        var hit = -1;
        var nearest = float.MaxValue;
        for (var i = 0; i < edit.Timing.Markers.Count; i++)
        {
            var mark = edit.Timing.Markers[i];
            if (mark.End < edit.ViewStart || mark.Start > edit.ViewStart + span) continue;
            var dot = mark.End - mark.Start <= .25;
            var left = X(mark.Start); var right = X(mark.End);
            var colour = ImGui.GetColorU32(i == edit.Selected ? Amber : VocalMarkerColour(edit.Timing.Markers[i].Colour));
            if (dot) draw.AddCircleFilled(new(left, at.Y + 49 * scale), 4 * scale, colour);
            else draw.AddRectFilled(new(left, at.Y + 44 * scale), new(Math.Max(left + 3 * scale, right), at.Y + 54 * scale), colour, 5 * scale);
            var distance = dot ? Math.Abs(mouse.X - left) : Math.Max(0, Math.Max(left - mouse.X, mouse.X - right));
            if (hovered && mouse.Y >= at.Y + 37 * scale && mouse.Y <= at.Y + 63 * scale
                && distance <= 5 * scale && distance < nearest) { hit = i; nearest = distance; }
        }
        if (edit.Hold is { } hold) draw.AddRectFilled(new(X(hold), at.Y + 44 * scale), new(Math.Max(X(hold) + 12 * scale, X(edit.LastTime)), at.Y + 54 * scale), ImGui.GetColorU32(Amber), 5 * scale);
        if(canEdit&&edit.PlacementStart is {} anchor
            &&VocalTimelineEdits.Placement(anchor,edit.PlacementEnd,edit.PlacementDragged,duration,edit.PlacementColour) is {} placing)
        {
            var colour=ImGui.GetColorU32(VocalMarkerColour(placing.Colour) with{W=.65f});
            if(placing.End-placing.Start<=.25)draw.AddCircleFilled(new(X(placing.Start),at.Y+49*scale),4*scale,colour);
            else draw.AddRectFilled(new(X(placing.Start),at.Y+44*scale),new(X(placing.End),at.Y+54*scale),colour,5*scale);
        }
        else if(canEdit&&inTrack&&edit.TimelineMode==VocalTimelineMode.Add)
            draw.AddCircle(new(mouse.X,at.Y+49*scale),5*scale,ImGui.GetColorU32(Accent),16,scale);
        if(canEdit&&inTrack&&edit.TimelineMode==VocalTimelineMode.Delete&&hit>=0)
        {
            var mark=edit.Timing.Markers[hit];var red=ImGui.GetColorU32(new Vector4(1,.42f,.43f,1));
            if(mark.End-mark.Start<=.25)draw.AddCircle(new(X(mark.Start),at.Y+49*scale),6*scale,red,16,1.5f*scale);
            else draw.AddRect(new(X(mark.Start)-2*scale,at.Y+42*scale),new(X(mark.End)+2*scale,at.Y+56*scale),red,6*scale,ImDrawFlags.None,1.5f*scale);
        }
        if (time is { } position)
        {
            draw.AddLine(new(X(position), at.Y + 31 * scale), new(X(position), at.Y + size.Y - 4 * scale), ImGui.GetColorU32(Amber), 1.5f * scale);
            draw.AddCircleFilled(new(X(position), at.Y + 30 * scale), 3 * scale, ImGui.GetColorU32(Amber));
        }
        draw.PopClipRect();
        if (canEdit && hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            edit.FinishHold();
            edit.CancelTimelineGesture();
            if(edit.TimelineMode==VocalTimelineMode.Add&&inTrack&&edit.Timing.Markers.Count<VocalTiming.MarkerLimit)
            {
                edit.Recording=false;edit.Pending.Clear();edit.Follow=false;
                edit.PlacementStart=Math.Clamp(Seconds(mouse.X),0,duration);edit.PlacementEnd=edit.PlacementStart.Value;
                edit.PlacementDragged=false;edit.PlacementColour=edit.MarkerColour;
            }
            else if(edit.TimelineMode==VocalTimelineMode.Delete)
            {
                if(inTrack&&VocalTimelineEdits.Delete(edit.Timing,edit.Undo,hit))
                {edit.Selected=-1;edit.Recording=false;edit.Pending.Clear();edit.Follow=false;edit.LimitNotified=false;}
            }
            else if(edit.TimelineMode==VocalTimelineMode.Select)
            {
                edit.Selected = hit; edit.DragOriginal = hit < 0 ? null : edit.Timing.Markers[hit];
                edit.DragChanged = false;
                if (edit.DragOriginal is { } original)
                {
                    edit.Recording = false; edit.Pending.Clear();edit.BotPreview = true; edit.Follow = false;
                    edit.DragStart = Seconds(mouse.X);
                    // Dots move as one syllable; only longer phrases expose resize edges.
                    edit.DragEdge = original.End - original.Start <= .25 || X(original.End) - X(original.Start) < 20 * scale ? 0
                        : Math.Abs(mouse.X - X(original.Start)) < 5 * scale ? -1 : Math.Abs(mouse.X - X(original.End)) < 5 * scale ? 1 : 0;
                }
            }
        }
        if (active && canEdit && edit.TimelineMode==VocalTimelineMode.Select&&edit.DragOriginal is { } mark0 && edit.Selected >= 0)
        {
            var delta = Seconds(mouse.X) - edit.DragStart;
            var moved = VocalMarkerHistory.Drag(mark0, delta, edit.DragEdge, duration);
            if (moved != edit.Timing.Markers[edit.Selected])
            {
                if (!edit.DragChanged) { edit.Remember(); edit.DragChanged = true; }
                edit.Timing.Markers[edit.Selected] = moved;
            }
        }
        if(edit.PlacementStart is {} start)
        {
            if(!canEdit||edit.TimelineMode!=VocalTimelineMode.Add)edit.PlacementStart=null;
            else
            {
                edit.PlacementEnd=Math.Clamp(Seconds(mouse.X),0,duration);
                edit.PlacementDragged|=Math.Abs(mouse.X-X(start))>3*scale||ImGui.IsMouseDragging(ImGuiMouseButton.Left,3*scale);
                if(ImGui.IsMouseReleased(ImGuiMouseButton.Left))
                {
                    var placed=VocalTimelineEdits.Place(edit.Timing,edit.Undo,start,edit.PlacementEnd,edit.PlacementDragged,edit.PlacementColour);
                    if(placed>=0)edit.Selected=placed;
                    edit.PlacementStart=null;
                }
                else if(!ImGui.IsMouseDown(ImGuiMouseButton.Left))edit.PlacementStart=null;
            }
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) edit.DragOriginal = null;
        if (hovered && !active && (ImGui.GetIO().MouseWheel != 0 || ImGui.GetIO().MouseWheelH != 0))
        {
            var wheel = ImGui.GetIO().MouseWheel;
            if (ImGui.GetIO().KeyShift || ImGui.GetIO().MouseWheelH != 0)
            { edit.ViewStart -= (wheel != 0 ? wheel : ImGui.GetIO().MouseWheelH) * span * .15; edit.Follow = false; }
            else edit.ViewSeconds = Math.Clamp(edit.ViewSeconds * MathF.Pow(.8f, wheel), 5, (float)Math.Max(5, duration));
        }
        if(hovered)ShowTooltip((edit.TimelineMode switch{VocalTimelineMode.Add=>"Click the track to add a syllable. Click and drag for a phrase.",
            VocalTimelineMode.Delete=>"Click a marker to delete it. Empty space leaves markers unchanged.",
            _=>"Drag a marker to move it; drag its ends to resize."})+"\nScroll to zoom · Shift + scroll to move along the timeline.");
        edit.ViewStart = Math.Clamp(edit.ViewStart, 0, Math.Max(0, duration - Math.Min(duration, edit.ViewSeconds)));
    }

}
