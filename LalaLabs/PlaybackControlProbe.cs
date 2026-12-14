using LalaTrainer.Runtime;

namespace LalaLabs;

internal sealed partial class DiagnosticRuntimeEvidence
{
    internal sealed record ControlProof(EmoteControl Value,nint Binding,nint Animation,nint Pap,nint Controller);

    // Revalidate ownership and identities, but reuse already-proved PAP bindings
    // instead of walking every listener and binding table eight times a second.
    internal static bool TryObserveKnownControls(nint actor,bool allPartials,NativeRead read,
        Dictionary<nint,ControlProof> known,out EmoteControl[] controls)
    {
        controls=[];
        if(known.Count==0)return false;
        read.ResetBudget(1.5,800);
        try
        {
            var draw=read.Pointer(actor,"GameObject","DrawObject");
            var skeleton=read.Pointer(draw,"CharacterBase","Skeleton");
            var count=read.UShort(read.Field(skeleton,"Skeleton","PartialSkeletonCount"));
            if(count is <1 or >16)return false;
            var body=read.Pointer(skeleton,"Skeleton","PartialSkeletons");
            var result=new List<EmoteControl>();
            for(var partial=0;partial<(allPartials?count:1);partial++)
            for(var slot=0;slot<2;slot++)
            {
                var part=body+partial*read.Size("PartialSkeleton");
                var animated=read.Ptr(read.Field(part,"PartialSkeleton","_havokAnimatedSkeletons")+slot*8);
                if(animated==0)continue;
                var array=read.Array(read.Field(animated,"hkaAnimatedSkeleton","AnimationControls"),8,128);
                for(var i=0;i<array.Length/8;i++)
                {
                    if(read.BudgetExhausted)return false;
                    var control=(nint)BitConverter.ToInt64(array,i*8);
                    var weight=read.Float(read.Field(control,"hkaDefaultAnimationControl","Weight"));
                    if(weight<.05f)continue;
                    if(!known.TryGetValue(control,out var proof)
                        ||read.Pointer(control,"hkaDefaultAnimationControl","Binding")!=proof.Binding
                        ||read.Pointer(proof.Binding,"hkaAnimationBinding","Animation")!=proof.Animation
                        ||read.Pointer(proof.Controller,"AnimationController","HavokAnimationControl")!=control
                        ||read.Pointer(proof.Controller,"AnimationController","PapResourceHandle")!=proof.Pap
                        ||read.ResourcePath(proof.Pap)!=proof.Value.Path)return false;
                    var time=read.Float(read.Field(control,"hkaDefaultAnimationControl","LocalTime"));
                    var duration=read.Float(read.Field(proof.Animation,"hkaAnimation","Duration"));
                    var speed=read.Float(read.Field(control,"hkaDefaultAnimationControl","PlaybackSpeed"));
                    if(read.Pointer(control,"hkaDefaultAnimationControl","Binding")!=proof.Binding
                        ||read.Pointer(proof.Binding,"hkaAnimationBinding","Animation")!=proof.Animation
                        ||read.Pointer(proof.Controller,"AnimationController","PapResourceHandle")!=proof.Pap)return false;
                    result.Add(proof.Value with {Time=time,Duration=duration,Speed=speed,Weight=weight});
                }
            }
            if(draw!=read.Pointer(actor,"GameObject","DrawObject")||skeleton!=read.Pointer(draw,"CharacterBase","Skeleton"))return false;
            controls=result.ToArray();return true;
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){return false;}
    }
}
