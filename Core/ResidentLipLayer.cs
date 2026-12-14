using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Native face cfxl controls use blendHint=1. Encode deltas rather than
    // relabeling absolute local transforms. This Havok convention applies the
    // additive transform before the base: posed = delta * reference.
    internal static byte[] MakeResidentLipAdditive(byte[] absolute,YasMotionTransfer.FaceRig rig,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PrepareSafeAnimation(absolute,"ResidentLipLayerInput",token,rig,repair:false);
        var pap=ReadYasPap(absolute,AnimationEditValueLimit);
        if(pap.Blend!=0 || rig.Names.Length!=80 || pap.Indices.Length==0
            || pap.Indices.Any(i=>i<0 || i>=rig.Names.Length || !IsMouthBone(rig.Names[i]))
            || pap.Animation.GetValueOrDefault("$class") as string!="hkaInterleavedUncompressedAnimation"
            || pap.Animation.GetValueOrDefault("transforms") is not object?[] poses || poses.Length%pap.Indices.Length!=0)
            throw new InvalidDataException("Native resident lip layers require a validated modern mouth-only animation.");
        var container=EditingContainer(absolute);
        if(container.Bindings.Length!=1)throw new InvalidDataException("Convert the mouth before attaching facial companions.");
        var objects=container.Objects.Select(o=>new Dictionary<string,object?>(o)).ToList();
        var binding=objects[container.Bindings[0]];
        var motion=objects[Convert.ToInt32(binding["animation"])-1];
        RequireIndependentFacialMotion(binding,motion);
        var deltas=new object?[poses.Length];
        Vector3 V(float[] p,int at)=>new(p[at],p[at+1],p[at+2]);
        Quaternion Q(float[] p)=>Quaternion.Normalize(new(p[4],p[5],p[6],p[7]));
        for(var i=0;i<poses.Length;i++)
        {
            if((i&255)==0)token.ThrowIfCancellationRequested();
            var pose=(float[])poses[i]!;var rest=rig.Rest[pap.Indices[i%pap.Indices.Length]];
            var baseScale=V(rest,8);
            if(MathF.Min(MathF.Abs(baseScale.X),MathF.Min(MathF.Abs(baseScale.Y),MathF.Abs(baseScale.Z)))<.000001f)
                throw new InvalidDataException("A zero-scale facial reference cannot define an additive mouth layer.");
            var rotation=Quaternion.Normalize(Q(pose)*Quaternion.Conjugate(Q(rest)));
            if(rotation.W<0)rotation=new(-rotation.X,-rotation.Y,-rotation.Z,-rotation.W);
            var scale=V(pose,8)/baseScale;
            var translation=V(pose,0)-Vector3.Transform(V(rest,0)*scale,rotation);
            var reconstructed=translation+Vector3.Transform(V(rest,0)*scale,rotation);
            if(Vector3.Distance(reconstructed,V(pose,0))>.00002f
                || MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation*Q(rest)),Q(pose)))<.99999f)
                throw new InvalidDataException("The native mouth layer failed pose reconstruction.");
            deltas[i]=new float[]{translation.X,translation.Y,translation.Z,0,rotation.X,rotation.Y,rotation.Z,rotation.W,scale.X,scale.Y,scale.Z,0};
        }
        binding["blendHint"]=1;motion["transforms"]=deltas;
        var hk=SerializeSummonObjects(container,objects,[],token);
        var result=absolute[..container.Havok].Concat(hk).Concat(absolute[container.Timeline..]).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22),container.Havok+hk.Length);
        var verified=EditingContainer(result);
        if(verified.Objects.Count!=objects.Count || !verified.Bindings.SequenceEqual(container.Bindings)
            || !absolute.AsSpan(0,22).SequenceEqual(result.AsSpan(0,22))
            || !absolute.AsSpan(26,container.Havok-26).SequenceEqual(result.AsSpan(26,container.Havok-26))
            || !absolute.AsSpan(container.Timeline).SequenceEqual(result.AsSpan(verified.Timeline)))
            throw new InvalidDataException("Native mouth layer conversion changed its clip identity or timeline.");
        for(var i=0;i<objects.Count;i++)if(!SameSummonValue(objects[i],verified.Objects[i]))
            throw new InvalidDataException("Native mouth layer read-back verification failed.");
        return PrepareSafeAnimation(result,"ResidentLipLayerOutput",token,rig,repair:false);
    }
}
