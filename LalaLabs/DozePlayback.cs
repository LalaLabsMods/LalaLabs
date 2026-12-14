using System.Diagnostics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    private async Task<string> TestDozeLoop(ModEntry mod,IReadOnlyDictionary<string,string> expected,
        (nint Address,int Index) actor,Action requireReady,CancellationToken token,PlaybackTrace trace)
    {
        int? ReadPose()
        {
            token.ThrowIfCancellationRequested();requireReady();
            if(mod.IsMissing())throw new ModInstallMissingException();
            if(RequirePlayer()!=actor || !penumbra.IsCurrent(actor.Index))
                throw new UserNoticeException("Your character or collection changed during the test.");
            return ReadPoseIndex(actor.Address,EmoteController.PoseType.Doze);
        }
        var enteredDoze = false;
        var last=await PlaybackTick(()=>
        {
            _=ReadPose();
            var count=EmoteController.GetAvailablePoses(EmoteController.PoseType.Doze);
            if(count>=16)throw new UserNoticeException("The available doze poses could not be verified. Test this animation manually.");
            if(ReadPose() is null)
            {
                if(!StartPose(EmoteController.PoseType.Doze,trace))
                    throw new UserNoticeException("Doze could not be started. Trigger it manually in game.");
                enteredDoze = true;
            }
            return count;
        },cancellationToken:token).ConfigureAwait(false);
        var visited=new HashSet<int>();
        int? leavingPose=null;
        string[]? leavingPaths=null;
        var loopPaths=expected.Where(p=>!DozeLoopSelection.IsTransition(p.Key)
            && p.Key.Contains("/animation/a",StringComparison.OrdinalIgnoreCase)).Select(p=>p.Value).ToArray();
        if(loopPaths.Length==0)
        {
            if(expected.Keys.Any(key => key.EndsWith("/emote/bed_liedown_start.pap",StringComparison.OrdinalIgnoreCase)))
                return DozeLoopSelection.SleepEntryNotice(enteredDoze);
            return DozeLoopSelection.Unavailable;
        }
        for(var attempt=0;attempt<=last;attempt++)
        {
            var began=Stopwatch.GetTimestamp();
            int? current=null;string? stablePaths=null;long stableSince=0;var settled=false;
            // Wait through bed_liedown_start and pose-entry animations. Compare
            // actual resources, not CurrentPose alone (which updates early).
            while(Stopwatch.GetElapsedTime(began).TotalSeconds<12)
            {
                var state=await PlaybackTick(()=>
                {
                    var pose=ReadPose();
                    string[] paths;
                    try{paths=DiagnosticRuntimeEvidence.LoadedBodyResourcePaths(actor.Address);}
                    catch(Exception ex)when(ex is not OutOfMemoryException)
                    {throw new UserNoticeException("The loaded doze animation could not be verified. Test it manually.");}
                    return(Pose:pose,Paths:paths);
                },delay:TimeSpan.FromMilliseconds(250),cancellationToken:token).ConfigureAwait(false);
                current=state.Pose;
                if(DozeLoopSelection.Matches(state.Paths,loopPaths))return "Selected doze animation loaded. Check playback.";
                var signature=string.Join('|',state.Paths.Order(StringComparer.OrdinalIgnoreCase));
                if(signature!=stablePaths){stablePaths=signature;stableSince=Stopwatch.GetTimestamp();}
                if(DozeLoopSelection.CanAdvance(current,leavingPose,state.Paths,leavingPaths)
                    && Stopwatch.GetElapsedTime(stableSince).TotalSeconds>=1){settled=true;break;}
            }
            if(!settled || current is null || !visited.Add(current.Value) || attempt==last)break;
            var sent=await PlaybackTick(()=>
            {
                var pose=ReadPose();
                var paths=DiagnosticRuntimeEvidence.LoadedBodyResourcePaths(actor.Address);
                return(Sent:TrySendEmoteCommand("/cpose",trace),Pose:pose,Paths:paths);
            },cancellationToken:token).ConfigureAwait(false);
            if(!sent.Sent)break;
            leavingPose=sent.Pose;
            leavingPaths=sent.Paths;
        }
        return DozeLoopSelection.Unavailable;
    }
}
