using System.Text.Json.Nodes;
using LalaTrainer.Runtime;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class DiagnosticRuntimeEvidence
{
    internal static DeferredDiagnostic CaptureLivePoseSkeleton(nint actor)
    {
        var deferred=new DeferredDiagnostic();var capture=new DiagnosticRuntimeEvidence(deferred);var r=capture.r;
        var draw=r.Pointer(actor,"GameObject","DrawObject");var skeleton=r.Pointer(draw,"CharacterBase","Skeleton");
        var count=r.UShort(r.Field(skeleton,"Skeleton","PartialSkeletonCount"));
        if(count is <1 or >16)throw new UserNoticeException("The rendered body skeleton is unavailable.");
        var partial=r.Pointer(skeleton,"Skeleton","PartialSkeletons");
        var handle=r.Pointer(partial,"PartialSkeleton","SkeletonResourceHandle");
        var pose=r.Ptr(r.Field(partial,"PartialSkeleton","_havokPoses"));
        var body=pose!=0?r.Pointer(pose,"hkaPose","Skeleton"):r.Pointer(handle,"SkeletonResourceHandle","HavokSkeleton");
        var root=new JsonObject{["Rigs"]=capture.rigData,["Mappers"]=capture.mapperData,["BodyRigId"]=capture.Rig(body)};
        for(var dictionary=1;dictionary<=2;dictionary++)
        {
            try
            {
                foreach(var entry in r.MapperEntries(r.Field(handle,"SkeletonResourceHandle","SkeletonMapperDict"+dictionary)))
                    try{capture.Mapper(entry.Value);}catch(Exception ex)when(ex is not OutOfMemoryException){root["MapperUnavailable"]=ex.Message;}
            }
            catch(Exception ex)when(ex is not OutOfMemoryException){root["MapperUnavailable"]=ex.Message;}
        }
        if(draw!=r.Pointer(actor,"GameObject","DrawObject")||skeleton!=r.Pointer(draw,"CharacterBase","Skeleton"))
            throw new UserNoticeException("Your character changed while reading its skeleton. Try again.");
        deferred.Root=root;return deferred;
    }
}

internal sealed partial class Playback
{
    internal DeferredDiagnostic CaptureLivePoseSkeleton()=>DiagnosticRuntimeEvidence.CaptureLivePoseSkeleton(RequirePlayer().Address);
    internal string LivePoseSkeletonIdentity()
    {
        var r=new NativeRead();var actor=RequirePlayer().Address;
        var draw=r.Pointer(actor,"GameObject","DrawObject");var skeleton=r.Pointer(draw,"CharacterBase","Skeleton");
        var count=r.UShort(r.Field(skeleton,"Skeleton","PartialSkeletonCount"));
        if(count is <1 or >16)throw new UserNoticeException("The rendered skeleton is unavailable.");
        var partials=r.Pointer(skeleton,"Skeleton","PartialSkeletons");
        var identities=new List<nint>{actor,(nint)count};
        for(var i=0;i<count;i++)
        {
            var partial=partials+i*r.Size("PartialSkeleton");var handle=r.Pointer(partial,"PartialSkeleton","SkeletonResourceHandle");
            if(handle!=0)identities.Add(r.Pointer(handle,"SkeletonResourceHandle","HavokSkeleton"));
            var pose=r.Ptr(r.Field(partial,"PartialSkeleton","_havokPoses"));
            if(pose!=0)identities.Add(r.Pointer(pose,"hkaPose","Skeleton"));
        }
        return string.Join(":",identities);
    }
}
