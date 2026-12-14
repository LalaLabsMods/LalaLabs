using System.Diagnostics;
using System.Numerics;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private string quickEmotesPath="";
    private QuickEmoteLibrary quickEmotes=new();
    private Task? quickEmoteSave;
    private long quickDirtyAt;
    private bool quickSaveFailed;
    private bool quickLoadBlocked;
    private Task<string>? quickPlaybackTask;
    private CancellationTokenSource? quickPlaybackToken;
    private string? quickActiveEntry;
    private QuickEmoteWatch? quickWatch;
    private long quickNextWatch;
    private string? quickPlaybackError;
    private string? quickSettingsError;
    private bool quickBarOpen;
    private sealed record QuickResolved(ModEntry Mod,Review Review,ReviewTest Test);

    private void InitializeQuickEmotes(string config)
    {
        quickEmotesPath=Path.Combine(config,"quick-emotes.json");
        try{quickEmotes=QuickEmoteLibrary.Load(quickEmotesPath);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {quickEmotes.Normalize();quickLoadBlocked=true;log.Warning(ex,"LalaLabs could not load Quick Emotes");quickSettingsError="Quick Emotes settings could not be loaded. Your previous file has been kept. Restore quick-emotes.json in the plugin configuration folder, then reload LalaLabs.";}
    }
    private void QuickChanged(){quickDirtyAt=Stopwatch.GetTimestamp();quickSaveFailed=false;}
    private void FlushQuickEmotes()
    {
        if(quickLoadBlocked)return;
        try{quickEmoteSave?.GetAwaiter().GetResult();}
        catch(Exception ex){log.Warning(ex,"Retrying the last Quick Emotes save before unloading");quickDirtyAt=Stopwatch.GetTimestamp();}
        if(quickDirtyAt!=0){QuickEmoteLibrary.Save(quickEmotesPath,quickEmotes.Snapshot());quickDirtyAt=0;}
    }
    private void MaintainQuickEmotes()
    {
        if(quickEmoteSave is {IsCompleted:true} saved)
        {
            quickEmoteSave=null;
            try{saved.GetAwaiter().GetResult();quickSettingsError=null;}
            catch(Exception ex){log.Warning(ex,"LalaLabs could not save Quick Emotes");quickDirtyAt=Stopwatch.GetTimestamp();quickSaveFailed=true;quickSettingsError="Quick Emotes could not be saved. Check the plugin configuration folder.";}
        }
        if(quickDirtyAt!=0&&!quickSaveFailed&&quickEmoteSave is null&&Stopwatch.GetElapsedTime(quickDirtyAt).TotalMilliseconds>=400)
        {
            var snapshot=quickEmotes.Snapshot();quickDirtyAt=0;
            quickEmoteSave=backgroundWork.Start(()=>Task.Run(()=>QuickEmoteLibrary.Save(quickEmotesPath,snapshot)));
        }
        if(quickPlaybackTask is {IsCompleted:true} finished)
        {
            quickPlaybackTask=null;
            try
            {
                var message=finished.GetAwaiter().GetResult();
                if(message==Playback.UnconfirmedEmoteNotice||message==FurniturePose.DisabledNotice||message==DozeLoopSelection.Unavailable
                    ||message.StartsWith("Couldn’t confirm the",StringComparison.Ordinal)||message.StartsWith("Trigger this pose",StringComparison.Ordinal))
                {quickPlaybackError=message;StopQuickPlayback();}
            }
            catch(OperationCanceledException){StopQuickPlayback();}
            catch(Exception ex){quickPlaybackError=ex.Message;log.Warning(ex,"Quick Emote playback failed");StopQuickPlayback();}
        }
        if(quickPlaybackToken is not {} owner||quickPlaybackTask is not null)return;
        var now=Stopwatch.GetTimestamp();if(now<quickNextWatch)return;quickNextWatch=now+Stopwatch.Frequency/5;
        try
        {
            if(!quickEmotes.Enabled||owner.IsCancellationRequested||!penumbra.IsPreview(owner.Token)
                ||!playback.KeepQuickEmote(quickWatch!))StopQuickPlayback();
        }
        catch(Exception ex)when(ex is not OutOfMemoryException)
        {log.Debug(ex,"Quick Emote ended or character changed");StopQuickPlayback();}
    }
    private string? QuickEmoteUnavailable(ReviewTest test,EmoteDisplay emote)=>!quickEmotes.Enabled?"Enable Quick Emotes from its homepage button first."
        :stage is not null||reloadPending?"Wait for the current operation to finish."
        :test.PlaybackAnimations.Length==0||!test.CanTest?"Prepare this animation before adding it to Quick Emotes."
        :test.PlaybackAnimations.Any(a=>a.IsLipSync)?"Add the connected body animation instead of its lip-sync track."
        :!playback.CanPlayAutomatically(emote)?"This animation needs manual playback and cannot be added to Quick Emotes yet.":null;

    private ModEntry QuickMod(QuickEmoteEntry entry)
    {
        RequirePenumbraReady();
        var mods=QuickInstalledMods(entry.ModKey);
        if(!mods.TryGetValue(entry.ModKey,out var name))
            throw new UserNoticeException("This Quick Emote's mod is missing or moved. Add the animation again from its Animation tools panel.");
        return new(name,Path.Combine(penumbra.Directory(),entry.ModKey),entry.ModKey,DateTime.UtcNow);
    }
    private QuickResolved ResolveQuickEmote(QuickEmoteEntry entry,ModEntry mod,LalafellGender gender,CancellationToken token)
    {
        var current=backups.LoadPlaybackReview(mod,token);
        AnimationSafetyList.Default.Apply(current,playbackSettings.EnableSafetyList,token);
        return new(mod,current,entry.Resolve(current,gender));
    }
    private void PlayQuickEmote(QuickEmoteEntry entry)
    {
        if(!quickEmotes.Enabled)return;
        if(stage is not null||testing is not null||ExpressBusyCommand||expressQueue is not null||modBatch is not null||LivePoseBusy||studioPreview||livePoseEdit is not null
            ||manualLipEdit is not null||vfxLibrary is not null||tailMovementEdit is not null)
            throw new UserNoticeException("Finish the current animation edit or test before playing a Quick Emote.");
        var mod=QuickMod(entry);
        EndTest();quickPlaybackError=null;
        quickActiveEntry=entry.Id;
        quickPlaybackToken=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var owner=quickPlaybackToken;var token=owner.Token;
        // Capture a private copy; editing a slot never mutates an in-flight request.
        var copy=System.Text.Json.JsonSerializer.Deserialize<QuickEmoteEntry>(System.Text.Json.JsonSerializer.Serialize(entry))!;
        quickPlaybackTask=backgroundWork.Start(()=>RunQuickEmote(copy,mod,owner,token));
    }
    private async Task<string> RunQuickEmote(QuickEmoteEntry entry,ModEntry mod,CancellationTokenSource owner,CancellationToken token)
    {
        var gender=await playback.WaitForTestCharacter(token).ConfigureAwait(false);
        var ready=await Task.Run(()=>ResolveQuickEmote(entry,mod,gender,token),token).ConfigureAwait(false);
        var display=await framework.RunOnTick(()=>
        {
            token.ThrowIfCancellationRequested();
            if(quickPlaybackToken!=owner)throw new OperationCanceledException(token);
            var label=Playback.PoseDisplay(Label(ready.Test.PlaybackAnimations[0]),ready.Test.PlaybackAnimations);
            if(!playback.CanPlayAutomatically(label))throw new UserNoticeException("This animation needs manual playback. Update its Quick Emote slot.");
            Playback.ValidateGender(ready.Test.PlaybackAnimations,gender);return label;
        },cancellationToken:token).ConfigureAwait(false);
        var settings=entry.Settings.ToDictionary(p=>p.Key,p=>(IReadOnlyDictionary<string,bool>)p.Value,StringComparer.Ordinal);
        var result=await playback.Test(mod,ready.Review.Session,ready.Test.Option,ready.Test.PlaybackAnimations,display,false,entry.SitDozeAnywhere,
            ()=>RequirePenumbraReady(mod),token,exactFiles:true,testSettings:settings).ConfigureAwait(false);
        await framework.RunOnTick(()=>
        {
            token.ThrowIfCancellationRequested();
            if(quickPlaybackToken!=owner)throw new OperationCanceledException(token);
            quickWatch=playback.WatchQuickEmote(display,ready.Test.PlaybackAnimations.All(FacialConversion.IsFace));
        },cancellationToken:token).ConfigureAwait(false);
        return result;
    }
    private void StopQuickPlayback()
    {
        var owner=quickPlaybackToken;var work=quickPlaybackTask;
        quickPlaybackToken=null;quickPlaybackTask=null;quickActiveEntry=null;quickWatch=null;
        if(owner is null)return;
        playback.EndDiagnosticTrace();playback.ClearPosition();
        owner.Cancel();var token=owner.Token;
        void Clear(){if(penumbra.IsPreview(token)){playback.ClearPosition();ClearPlayback();}}
        if(framework.IsInFrameworkUpdateThread)Clear();
        else _=framework.RunOnTick(Clear,cancellationToken:lifetime.Token).ContinueWith(t=>{_=t.Exception;},TaskScheduler.Default);
        if(work is null||work.IsCompleted){_=work?.Exception;owner.Dispose();}
        else _=work.ContinueWith(t=>{_=t.Exception;owner.Dispose();},TaskScheduler.Default);
    }
}

internal sealed record QuickEmoteWatch(nint Actor,Vector3 Position,bool Face,uint EmoteId,QuickEmoteContinuity Continuity)
{
    internal bool FaceObserved;
}

internal sealed partial class Playback
{
    internal unsafe QuickEmoteWatch WatchQuickEmote(EmoteDisplay display,bool face)
    {
        var player=RequirePlayer();var actor=(FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        return new(player.Address,objects.LocalPlayer!.Position,face,actor->EmoteController.EmoteId,
            new(actor->Timeline.TimelineSequencer.GetSlotTimeline(face?1u:0u),
                display.Emote?.ActionTimeline.Where(t=>t.RowId>0&&t.RowId<=ushort.MaxValue).Select(t=>(ushort)t.RowId).Distinct().ToArray()??[],
                PositionClock,BypassHasActiveEmote(player.Address)));
    }
    internal unsafe bool KeepQuickEmote(QuickEmoteWatch watch)
    {
        var player=RequirePlayer();
        if(player.Address!=watch.Actor||!penumbra.IsCurrent(player.Index)||Vector3.DistanceSquared(objects.LocalPlayer!.Position,watch.Position)>.0001f)return false;
        var actor=(FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        if(actor->IsJumping())return false;
        var timeline=actor->Timeline.TimelineSequencer.GetSlotTimeline(watch.Face?1u:0u);
        if(watch.Face)
        {
            TickPosition();var view=PositionView;
            if(view.Visible)watch.FaceObserved=true;
            if(watch.FaceObserved&&(view.Finished||positionSession?.State.Stopped==true))return false;
        }
        return watch.Continuity.Observe(PositionClock,false,BypassHasActiveEmote(player.Address),timeline,
            watch.EmoteId==0?null:actor->EmoteController.EmoteId==watch.EmoteId);
    }
}
