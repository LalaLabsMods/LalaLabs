using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record CombinedEditingClip(int Index, byte[] Source);

    private static void ValidateCombinedPredictiveBody(byte[] source, string stage, CancellationToken token,
        YasMotionTransfer.FaceRig? rig)
    {
        var container=EditingContainer(source);
        if(container.Bindings.Length!=2 || container.Objects.Count!=6
            || container.Objects.Count(o=>o.GetValueOrDefault("$class") as string=="hkaPredictiveCompressedAnimation")!=1
            || container.Objects.Count(o=>o.GetValueOrDefault("$class") as string=="hkaSplineCompressedAnimation")!=1)
            throw new AnimationSafetyException("UnverifiedCompressedClips","This combination of compressed animation clips is not supported yet.");
        foreach(var key in new[]{"skeletons","skins","attachments"})
            if(container.Objects[1].GetValueOrDefault(key) is object?[] {Length:>0})
                throw new InvalidDataException("Combined animation contains unsupported resource references.");
        for(var index=0;index<container.Bindings.Length;index++)
        {
            token.ThrowIfCancellationRequested();
            var binding=container.Objects[container.Bindings[index]];
            if(Convert.ToInt32(binding.GetValueOrDefault("blendHint"))!=0)
                throw new InvalidDataException("Combined compressed additive clips are not supported yet.");
            var animation=container.Objects[Convert.ToInt32(binding["animation"])-1];
            if(Convert.ToInt32(animation.GetValueOrDefault("extractedMotion"))!=0
                || animation.GetValueOrDefault("annotationTracks") is object?[] {Length:>0})
                throw new InvalidDataException("Combined compressed animation has unsupported auxiliary tracks.");
            var local=new Dictionary<string,object?>(container.Objects[1])
                {["bindings"]=new object?[]{3},["animations"]=new object?[]{4}};
            var isolatedBinding=new Dictionary<string,object?>(binding){["animation"]=4};
            var hk=SerializeSummonObjects(container,[container.Objects[0],local,isolatedBinding,animation],[],token);
            var timeline=SummonTimelineSlice(container,index);
            var isolated=new byte[66+hk.Length+timeline.Length];
            source.AsSpan(0,26).CopyTo(isolated);
            source.AsSpan(container.Info+40*index,40).CopyTo(isolated.AsSpan(26));
            BinaryPrimitives.WriteUInt16LittleEndian(isolated.AsSpan(8),1);
            BinaryPrimitives.WriteInt16LittleEndian(isolated.AsSpan(60),0);
            BinaryPrimitives.WriteInt32LittleEndian(isolated.AsSpan(14),26);
            BinaryPrimitives.WriteInt32LittleEndian(isolated.AsSpan(18),66);
            BinaryPrimitives.WriteInt32LittleEndian(isolated.AsSpan(22),66+hk.Length);
            hk.CopyTo(isolated,66);timeline.CopyTo(isolated,66+hk.Length);
            _=PrepareSafeAnimation(isolated,stage+"/Clip"+index,token,rig,repair:false);
        }
    }

    private static SummonContainer EditingContainer(byte[] source)
    {
        if (source.Length > AnimationEditByteLimit || source.Length < 66 || source[12] != 0 || source[13] != 0)
            throw new InvalidDataException("Combined editing requires a supported human animation PAP.");
        var temporary=source.ToArray(); temporary[12]=3;
        return ReadSummonContainer(temporary);
    }

    internal static CombinedEditingClip PrepareCombinedEditing(byte[] source,CancellationToken token=default)
    {
        try { return PrepareCombinedEditingCore(source,token); }
        catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException or InvalidCastException)
        { throw new InvalidDataException("This PAP contains multiple animation clips. "+ex.Message.Replace("summon","animation",StringComparison.OrdinalIgnoreCase),ex); }
    }

    private static CombinedEditingClip PrepareCombinedEditingCore(byte[] source,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var container=EditingContainer(source);
        if(container.Bindings.Length is <2 or >16)
            throw new InvalidDataException("This combined PAP exceeds the supported clip count.");
        var info=InspectDiagnostic(source,AnimationEditValueLimit,allowPredictivePadding:true);
        var editable=info.Motions.Where(m=>m.Blend==0).ToArray();
        var ordinaryAuxiliary=false;
        // Reviewed C0801 body/auxiliary layout: a complete sampled body plus
        // the game's six-track spline layer. Its independent duration is valid;
        // neither that payload nor its schedule is part of the body edit.
        if(info.DeclaredModel=="C0801" && info.Motions.Count==2 && container.Bindings.Length==2 && container.Objects.Count==6
            && editable.Length==2)
        {
            var body=editable.Where(m=>m is {Codec:"hkaInterleavedUncompressedAnimation",Binding:"skeleton",Tracks:>=90 and <=166}).ToArray();
            var auxiliary=editable.Where(m=>m is {Codec:"hkaSplineCompressedAnimation",Binding:"c0801_0:mdl:n_root",Tracks:6}
                && m.TrackToBone.SequenceEqual(new short[]{57,58,68,69,88,89})).ToArray();
            if(body.Length==1 && auxiliary.Length==1 && body[0].Index!=auxiliary[0].Index
                && info.Motions.All(m=>BinaryPrimitives.ReadInt16LittleEndian(source.AsSpan(container.Info+m.Index*40+34))==m.Index))
            {
                _=PrepareSafeAnimation(source,"CombinedBodyEditing",token,repair:false);
                editable=body;
                ordinaryAuxiliary=true;
            }
        }
        if(info.Motions.Count!=container.Bindings.Length || editable.Length!=1
            || !ordinaryAuxiliary && info.Motions.Where(m=>m.Index!=editable[0].Index).Any(m=>m.Blend!=1))
            throw new InvalidDataException("This combined PAP has no single main clip to edit. Multiple ordinary clips or unsupported layers remain unavailable.");
        var main=editable[0];
        if(main.Codec is not ("hkaInterleavedUncompressedAnimation" or "hkaSplineCompressedAnimation"))
            throw new InvalidDataException("This combined PAP's main clip uses unsupported compression. Its additive clips are preserved.");
        foreach(var key in new[]{"skeletons","skins","attachments"})
            if(container.Objects[1].GetValueOrDefault(key) is object?[]{Length:>0})
                throw new InvalidDataException("This combined PAP contains unsupported external animation references.");
        var binding=container.Objects[container.Bindings[main.Index]];
        var animation=container.Objects[Convert.ToInt32(binding["animation"])-1];
        if(Convert.ToInt32(animation.GetValueOrDefault("numberOfFloatTracks")??0)!=0
            || animation.GetValueOrDefault("floats") is object?[]{Length:>0}
            || animation.GetValueOrDefault("annotationTracks") is object?[]{Length:>0}
            || animation.GetValueOrDefault("extractedMotion") is int extracted && extracted!=0
            || binding.GetValueOrDefault("floatTrackToFloatSlotIndices") is object?[]{Length:>0})
            throw new InvalidDataException("The combined main clip contains unsupported float, annotation or extracted-motion data.");
        var root=new Dictionary<string,object?>(container.Objects[0]);
        var local=new Dictionary<string,object?>(container.Objects[1]) { ["bindings"]=new object?[]{3},["animations"]=new object?[]{4} };
        var localBinding=new Dictionary<string,object?>(binding){["animation"]=4};
        var hk=SerializeSummonObjects(container,[root,local,localBinding,animation],[],token);
        var timeline=SummonTimelineSlice(container,main.Index);
        var output=new byte[66+hk.Length+timeline.Length];
        source.AsSpan(0,26).CopyTo(output); source.AsSpan(container.Info+main.Index*40,40).CopyTo(output.AsSpan(26));
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(8),1);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(60),0);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(14),26);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(18),66);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22),66+hk.Length);
        hk.CopyTo(output,66); timeline.CopyTo(output,66+hk.Length);
        var single=ReadYasPap(output,AnimationEditValueLimit);
        if(single.Blend!=0 || single.BindingName!=main.Binding || !single.Indices.SequenceEqual(main.TrackToBone.Select(b=>(int)b)))
            throw new InvalidDataException("The main animation clip could not be isolated safely.");
        return new(main.Index,output);
    }

    internal static byte[] MergeCombinedEditing(byte[] source,int clipIndex,byte[] edited,CancellationToken token)
    {
        var selected=PrepareCombinedEditing(source,token);
        if(selected.Index!=clipIndex) throw new InvalidDataException("The selected main animation clip changed.");
        var original=EditingContainer(source); var replacement=EditingContainer(edited);
        if(replacement.Bindings.Length!=1) throw new InvalidDataException("The edited main clip must remain a single animation.");
        var objects=original.Objects.Select(o=>new Dictionary<string,object?>(o)).ToList();
        var bindingIndex=original.Bindings[clipIndex]; var binding=objects[bindingIndex];
        var animationIndex=Convert.ToInt32(binding["animation"])-1; var animation=objects[animationIndex];
        var newBinding=replacement.Objects[replacement.Bindings[0]];
        var newAnimation=replacement.Objects[Convert.ToInt32(newBinding["animation"])-1];
        if(!SameSummonValue(animation.GetValueOrDefault("duration"),newAnimation.GetValueOrDefault("duration"))
            || !SameSummonValue(binding.GetValueOrDefault("originalSkeletonName"),newBinding.GetValueOrDefault("originalSkeletonName"))
            || newAnimation.GetValueOrDefault("$class") as string!="hkaInterleavedUncompressedAnimation")
            throw new InvalidDataException("The edited main clip changed its identity, format or duration.");
        binding["transformTrackToBoneIndices"]=newBinding["transformTrackToBoneIndices"];
        // Sampling a spline main clip changes its class to interleaved. Replace
        // its complete object and import that schema; never leave spline tables
        // attached to an object whose transforms were edited.
        objects[animationIndex]=new Dictionary<string,object?>(newAnimation);
        var hk=SerializeSummonObjects(original,objects,[replacement.Reader],token,retainExistingSchemas:true);
        var output=new byte[checked(original.Havok+hk.Length+source.Length-original.Timeline)];
        source.AsSpan(0,original.Havok).CopyTo(output); hk.CopyTo(output,original.Havok);
        source.AsSpan(original.Timeline).CopyTo(output.AsSpan(original.Havok+hk.Length));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(22),original.Havok+hk.Length);
        var verified=EditingContainer(output);
        if(!source.AsSpan(0,22).SequenceEqual(output.AsSpan(0,22))
            || !source.AsSpan(26,original.Havok-26).SequenceEqual(output.AsSpan(26,verified.Havok-26))
            || !source.AsSpan(original.Timeline).SequenceEqual(output.AsSpan(verified.Timeline))
            || verified.Objects.Count!=original.Objects.Count || !verified.Bindings.SequenceEqual(original.Bindings))
            throw new InvalidDataException("Combined editing changed the PAP headers, clip order or timelines.");
        for(var i=0;i<objects.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            if(!SameSummonValue(objects[i],verified.Objects[i]))
                throw new InvalidDataException("Combined editing failed full object read-back verification.");
            if(i!=bindingIndex && i!=animationIndex && !SameSummonValue(original.Objects[i],verified.Objects[i]))
                throw new InvalidDataException("Combined editing changed an unrelated animation clip.");
        }
        return output;
    }
}
