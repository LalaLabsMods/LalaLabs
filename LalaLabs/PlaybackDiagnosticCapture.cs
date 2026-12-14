using System.Text.Json.Nodes;
using LalaTrainer.Runtime;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    internal sealed record TestDiagnosticSnapshot(DeferredDiagnostic Capture,string Identity,DeferredDiagnostic Structure,IReadOnlyDictionary<string,string> Expected,NativeRead RuntimeReader);

    internal async Task<TestDiagnosticSnapshot> CaptureTestDiagnostic(ModEntry mod,ModSession session,TestOption option,
        AnimationCase[] animations,TestDiagnosticSnapshot? baseline,CancellationToken token)
    {
        var epoch=DiagnosticEpoch;
        token.ThrowIfCancellationRequested();
        if(!DiagnosticsEnabled())throw new OperationCanceledException(token);
        var deferred=new DeferredDiagnostic();
        var expected=baseline?.Expected ?? await Task.Run(()=>ModScanner.Files(session,option).Where(p=>p.Value is not null)
            .ToDictionary(p=>p.Key,p=>p.Value!.GetValue<string>(),StringComparer.OrdinalIgnoreCase),token).ConfigureAwait(false);
        var runtimeReader=baseline?.RuntimeReader ?? new NativeRead();
        var runtime=new DiagnosticRuntimeEvidence(deferred,runtimeReader);
        var runtimeRoot=runtime.NewStagedRoot();
        var read=new NativeRead();
        var setup=await framework.RunOnTick(()=>
        {
            token.ThrowIfCancellationRequested();
            if(!DiagnosticsEnabled()||epoch!=DiagnosticEpoch)throw new OperationCanceledException(token);
            var actor=RequirePlayer().Address;
            var draw=read.Pointer(actor,"GameObject","DrawObject");
            var skeleton=read.Pointer(draw,"CharacterBase","Skeleton");
            var count=read.UShort(read.Field(skeleton,"Skeleton","PartialSkeletonCount"));
            if(count is <1 or >16)throw new InvalidDataException("The diagnostic skeleton is unavailable.");
            return (Actor:actor,Identity:LivePoseSkeletonIdentity(),Count:count,Race:RenderedRaceForCapture());
        },cancellationToken:token).ConfigureAwait(false);
        var reuse=baseline?.Identity==setup.Identity;
        var started=DateTimeOffset.UtcNow;
        // No native pointers are dereferenced by this worker. Each section is
        // copied on a separate framework tick under its own time/read budget.
        for(var partial=0;partial<setup.Count;partial++)
        {
            var index=partial;
            if(!reuse)
                await framework.RunOnTick(()=>
                {
                    Check();read.ResetBudget(6,5000);
                    deferred.Root=DiagnosticCharacter.Capture(setup.Actor,setup.Race,deferred,index,false,
                        index==0?null:deferred.Root,read);
                },delayTicks:1,cancellationToken:token).ConfigureAwait(false);
            await framework.RunOnTick(()=>
            {
                Check();runtime.ResetCaptureBudget();
                try { runtime.Read(setup.Actor,index,runtimeRoot,lightweight:reuse); }
                catch(Exception ex)when(ex is not OutOfMemoryException){runtimeRoot["PartialCaptureUnavailable"]=ex.Message;}
            },delayTicks:1,cancellationToken:token).ConfigureAwait(false);
        }
        if(reuse)
        {
            deferred.Root=new JsonObject{["CapturedUtc"]=DateTimeOffset.UtcNow.ToString("O"),["RenderedRaceSexId"]=setup.Race};
            foreach(var key in new[]{"RenderedModel","Gender","Race","ClientStructsVersion"})
                if(baseline!.Structure.Root[key] is {} value)deferred.Root[key]=value.DeepClone();
            deferred.Put(deferred.Root,"Skeletons",()=>baseline!.Structure.Complete()["Skeletons"]?.DeepClone());
            deferred.Root["SkeletonEvidence"]="Reused from the initial capture; loaded skeleton identity was rechecked on each capture frame.";
        }
        deferred.Root["RuntimePlayback"]=runtimeRoot;
        runtimeRoot["EvidenceScope"]=reuse
            ? "Compact active-control sample. Rig and mapper definitions are in the initial retained capture; their absence here does not mean the game has no mapper."
            : "Initial budgeted rig, mapper and active-control capture. Loaded PAP buffers are omitted during automatic monitoring.";
        deferred.Root["CaptureStartedUtc"]=started.ToString("O");
        deferred.Root["CaptureCompletedUtc"]=DateTimeOffset.UtcNow.ToString("O");
        deferred.Root["CaptureTimingEvidence"]="Budgeted section captures across multiple frames, not one atomic instant. Later snapshots reuse unchanged skeleton definitions and omit repeated loaded PAP buffers.";
        await framework.RunOnTick(()=>{Check();CaptureDiagnostic(mod,session,option,animations,prepared:deferred,expectedLocals:expected);},
            delayTicks:1,cancellationToken:token).ConfigureAwait(false);
        return new(deferred,setup.Identity,reuse?baseline!.Structure:deferred,expected,runtimeReader);
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if(!DiagnosticsEnabled()||epoch!=DiagnosticEpoch||RequirePlayer().Address!=setup.Actor||LivePoseSkeletonIdentity()!=setup.Identity)
                throw new OperationCanceledException("The character changed during diagnostic capture.",token);
        }
    }
    private unsafe int RenderedRaceForCapture()=>RequireRenderedHuman()->RaceSexId;
}
