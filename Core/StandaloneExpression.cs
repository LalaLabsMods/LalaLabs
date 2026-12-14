using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Keep the requested facial clip's identity/timeline while copying a native
    // expression's independent motion. Compressed payloads remain opaque.
    internal static byte[] ReplaceStandaloneExpression(byte[] requested,byte[] selected,string motionName,
        YasMotionTransfer.FaceRig rig,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PrepareSafeAnimation(requested,"StandaloneExpressionTemplate",token,rig,repair:false);
        var target=InspectDiagnostic(requested,AnimationEditValueLimit);
        var source=InspectDiagnostic(selected,AnimationEditValueLimit);
        if(target.PapAnimationCount!=1 || target.Motions.Count!=1 || source.PapAnimationCount!=source.Motions.Count
            || source.DeclaredModel!=target.DeclaredModel || rig.Names.Length!=80)
            throw new InvalidDataException("The vanilla expression does not match the receiving facial animation.");
        var matches=Enumerable.Range(0,source.PapAnimationCount).Where(i=>
            Encoding.ASCII.GetString(selected,source.InfoOffset+i*40,32).TrimEnd('\0')==motionName).ToArray();
        if(matches.Length!=1)throw new InvalidDataException("The selected vanilla expression clip is unavailable or ambiguous.");
        var index=matches[0];var description=source.Motions[index];
        if(description.Binding!=target.Motions[0].Binding || description.Blend!=1
            || description.Codec!="hkaSplineCompressedAnimation" || description.Tracks is <1 or >80
            || description.TrackToBone.Any(b=>b<0 || b>=rig.Names.Length)
            || MathF.Abs(description.Duration-target.Motions[0].Duration)>.000001f)
            throw new InvalidDataException("The selected expression does not share this face's native binding and timing.");
        var container=EditingContainer(selected);
        if(container.Bindings.Length!=source.PapAnimationCount)throw new InvalidDataException("Incomplete native expression library.");
        foreach(var name in new[]{"skeletons","skins","attachments"})
            if(container.Objects[1].GetValueOrDefault(name) is object?[]{Length:>0})
                throw new InvalidDataException("The expression has unsupported external resources.");
        var binding=container.Objects[container.Bindings[index]];
        var motion=container.Objects[Convert.ToInt32(binding["animation"])-1];
        RequireIndependentFacialMotion(binding,motion);
        var root=new Dictionary<string,object?>(container.Objects[0]);
        var local=new Dictionary<string,object?>(container.Objects[1]){["bindings"]=new object?[]{3},["animations"]=new object?[]{4}};
        var ownedBinding=new Dictionary<string,object?>(binding){["animation"]=4};
        var objects=new[]{root,local,ownedBinding,new Dictionary<string,object?>(motion)};
        var havok=SerializeSummonObjects(container,objects,[],token);
        var output=requested[..target.HavokOffset].Concat(havok).Concat(requested[target.TimelineOffset..]).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22),target.HavokOffset+havok.Length);
        var verified=EditingContainer(output);
        if(verified.Objects.Count!=4 || !requested.AsSpan(target.TimelineOffset).SequenceEqual(output.AsSpan(verified.Timeline))
            || !requested.AsSpan(target.InfoOffset,40).SequenceEqual(output.AsSpan(target.InfoOffset,40)))
            throw new InvalidDataException("Expression replacement changed the requested clip identity or timeline.");
        for(var i=0;i<4;i++)if(!SameSummonValue(objects[i],verified.Objects[i]))
            throw new InvalidDataException("The native expression failed exact object/payload verification.");
        return PrepareSafeAnimation(output,"StandaloneExpressionOutput",token,rig,repair:false);
    }
}
