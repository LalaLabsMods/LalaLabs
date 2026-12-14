using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    internal (nint Address,int Index,string Race,string Face) StudioActor()
    {
        var player=RequirePlayer();var face=$"f{RenderedFace:D4}";
        if(face is not ("f0002" or "f0004"))throw new UserNoticeException("Expression preview currently needs a standard Lalafell face.");
        return(player.Address,player.Index,LalafellVersions.Race(TestGender),face);
    }
    internal async Task PreviewStudioFace(Dictionary<string,string> paths,(nint Address,int Index,string Race,string Face) actor,uint emote,CancellationToken token,Action? start=null)
    {
        void Guard()
        {
            token.ThrowIfCancellationRequested();
            var player=objects.LocalPlayer;
            if(player is null||player.Address!=actor.Address||player.ObjectIndex!=actor.Index||!penumbra.IsPreview(token)||!penumbra.IsCurrent(actor.Index))
                throw new UserNoticeException("Your character or collection changed. Preview again.");
        }
        await RedirectReadiness.Wait(()=>framework.RunOnTick(()=>{Guard();return PlaybackRedirects.AllResolve(paths,p=>penumbra.Resolve(p,actor.Index));},cancellationToken:token),token).ConfigureAwait(false);
        var safety=await framework.RunOnTick(()=>{Guard();return CaptureSafetyPaths(paths,actor.Index);},cancellationToken:token).ConfigureAwait(false);
        var verified=await Task.Run(()=>VerifySafetyFiles(safety,token),token).ConfigureAwait(false);
        try
        {
            var redraw=await framework.RunOnTick(()=>{Guard();return(Completion:penumbra.BeginRedraw(actor.Address,actor.Index),Actor:actor);},cancellationToken:token).ConfigureAwait(false);
            try{await redraw.Completion.WaitAsync(TimeSpan.FromSeconds(5),token).ConfigureAwait(false);}
            catch(TimeoutException){throw new UserNoticeException("Penumbra did not finish the preview redraw. Try again.");}
            await ModelReadiness.Wait(()=>framework.RunOnTick(()=>
            {
                Guard();
                try
                {
                    (nint Address,int Index,string Race,string Face) currentActor;
                    try{currentActor=StudioActor();}catch(UserNoticeException){return false;}
                    if(currentActor!=actor)throw new UserNoticeException("Your character's face changed. Preview again.");
                    var current=CaptureSafetyPaths(paths,actor.Index);
                    if(!SafetyPathsSame(safety,current))throw new UserNoticeException("The preview resources changed. Preview again.");
                    return !verified.Any(file=>current.Values.Any(p=>SamePath(p.SkeletonPath,file.SkeletonPath)&&p.LoadedBones!=file.Bones));
                }
                catch(AnimationSafetyException ex) when(ex.Code=="SkeletonNotReady"){return false;}
            },cancellationToken:token),()=>Task.Delay(100,token),token).ConfigureAwait(false);
            var checkedAgain=await Task.Run(()=>VerifySafetyFiles(safety,token),token).ConfigureAwait(false);
            if(!SafetyFilesSame(verified,checkedAgain))throw new UserNoticeException("The preview files changed. Preview again.");
            await framework.RunOnTick(()=>{Guard();if(start is null)PlayStudioExpression(emote);else start();},cancellationToken:token).ConfigureAwait(false);
        }
        finally
        {
            try{await framework.RunOnTick(penumbra.StopRedrawWait,cancellationToken:token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(token.IsCancellationRequested){ /* EndTest owns teardown after cancellation. */ }
        }
    }
    internal unsafe void PlayStudioExpression(uint id)
    {
        RequirePlayer();
        var agent=AgentEmote.Instance();
        if(id>ushort.MaxValue||agent==null||!agent->CanUseEmote((ushort)id))
            throw new UserNoticeException("Your character cannot preview this expression right now.");
        agent->ExecuteEmote((ushort)id,null,false,false);
    }
}
