using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private static readonly Lazy<SummonSchemaTemplate> ResidentFacialSchema=new(()=>
    {
        var baseline=TrustedSummonPredictiveSchema.Value;
        using var output=new MemoryStream();using var writer=new BinaryWriter(output,Encoding.UTF8,true);
        output.Write(baseline.Prefix);
        void Text(string value){var data=Encoding.UTF8.GetBytes(value);WriteTagInt(writer,data.Length);writer.Write(data);}
        var parent=baseline.Reader.Schemas.ToList().FindIndex(c=>c?.Name=="hkaAnimation");
        WriteTagInt(writer,2);Text("hkaSplineCompressedAnimation");WriteTagInt(writer,0);WriteTagInt(writer,parent);
        WriteTagInt(writer,BodySplineFields.Length);
        foreach(var field in BodySplineFields){Text(field.Name);WriteTagInt(writer,field.Type);}
        var prefix=output.ToArray();WriteTagInt(writer,7);var reader=new TagReader(output.ToArray());reader.Read();
        return new(prefix,reader);
    });

    private static void ValidateResidentCompanionSchema(TagReader source)
    {
        var canonical=ResidentFacialSchema.Value.Reader;
        foreach(var name in new[]{"hkBaseObject","hkReferencedObject","hkaAnimationBinding","hkaAnimation","hkaSplineCompressedAnimation","hkaInterleavedUncompressedAnimation"})
        {
            var matches=source.Schemas.Where(c=>c?.Name==name).ToArray();
            // The unused codec need not be declared by the source library.
            if(matches.Length==0 && name is "hkaSplineCompressedAnimation" or "hkaInterleavedUncompressedAnimation")continue;
            if(matches.Length!=1)throw new InvalidDataException("Ambiguous resident companion schema: "+name);
            var actual=matches[0]!;var expected=canonical.Schemas.Single(c=>c?.Name==name)!;
            var parent=actual.Parent==0?null:source.Schemas[actual.Parent]!.Name;
            var expectedParent=expected.Parent==0?null:canonical.Schemas[expected.Parent]!.Name;
            var fields=expected.Fields.AsEnumerable();var version=expected.Version;
            if(name=="hkaAnimationBinding" && actual.Version==1){version=1;fields=fields.Where(f=>f.Name!="partitionIndices");}
            // Both SDK declarations represent nonserialized runtime bookkeeping.
            if(name=="hkReferencedObject" && actual.Fields.Select(f=>f.Name).SequenceEqual(new[]{"memSizeAndFlags","referenceCount"}))
                fields=new[]{new Field("memSizeAndFlags",0,0,""),new Field("referenceCount",0,0,"")};
            if(actual.Version!=version || parent!=expectedParent || !actual.Fields.SequenceEqual(fields))
                throw new InvalidDataException("Unvalidated resident companion schema: "+name);
        }
    }

    private static Dictionary<string,object?> OwnedResidentObject(Dictionary<string,object?> source)
    {
        var result=new Dictionary<string,object?>(source);
        foreach(var name in new[]{"memSizeAndFlags","referenceCount"})
            if(result.Remove(name,out var value) && value is not null)
                throw new InvalidDataException("Unexpected serialized runtime bookkeeping in a facial companion.");
        return result;
    }
    private static byte[] ExtractUncompressedResidentMouth(byte[] source,int index,string clip,string library,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var container=EditingContainer(source);
        var binding=container.Objects[container.Bindings[index]];
        var motion=container.Objects[Convert.ToInt32(binding["animation"])-1];
        foreach(var key in new[]{"skeletons","skins","attachments"})
            if(container.Objects[1].GetValueOrDefault(key) is object?[]{Length:>0})
                throw new InvalidDataException("The resident mouth library contains unsupported external references.");
        if(Convert.ToInt32(motion["numberOfTransformTracks"])!=22 || Convert.ToInt32(binding.GetValueOrDefault("blendHint"))!=0)
            throw new InvalidDataException("Uncompressed resident mouth conversion currently requires the verified 22-bone layout.");
        RequireIndependentFacialMotion(binding,motion);
        var root=new Dictionary<string,object?>(container.Objects[0]);
        var local=new Dictionary<string,object?>(container.Objects[1]){["bindings"]=new object?[]{3},["animations"]=new object?[]{4}};
        var localBinding=new Dictionary<string,object?>(binding){["animation"]=4};
        var hk=SerializeSummonObjects(container,[root,local,localBinding,motion],[],token);
        var timeline=SummonTimelineSlice(container,index);
        var result=new byte[checked(66+hk.Length+timeline.Length)];
        source.AsSpan(0,26).CopyTo(result);source.AsSpan(container.Info+index*40,40).CopyTo(result.AsSpan(26));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8),1);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(60),0);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(14),26);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(18),66);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22),66+hk.Length);
        hk.CopyTo(result,66);timeline.CopyTo(result,66+hk.Length);
        return RouteLipTrack(result,library,true,clip);
    }

    private static void RequireIndependentFacialMotion(Dictionary<string,object?> binding,Dictionary<string,object?> motion)
    {
        if(Convert.ToInt32(motion.GetValueOrDefault("numberOfFloatTracks"))!=0
            || Convert.ToInt32(motion.GetValueOrDefault("extractedMotion"))!=0
            || motion.GetValueOrDefault("annotationTracks") is object?[]{Length:>0}
            || motion.GetValueOrDefault("floats") is object?[]{Length:>0}
            || binding.GetValueOrDefault("floatTrackToFloatSlotIndices") is object?[]{Length:>0}
            || binding.GetValueOrDefault("partitionIndices") is object?[]{Length:>0})
            throw new InvalidDataException("The facial clip has unsupported dependent channels.");
    }

    internal static (object?[] Poses,int[] Bones) ReadResidentMouthFrames(byte[] isolated,YasMotionTransfer.FaceRig rig,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PrepareSafeAnimation(isolated,"ResidentMouthFrames",token,rig,repair:false);
        var pap=ReadYasPap(isolated,AnimationEditValueLimit);
        if(pap.Animation.GetValueOrDefault("$class") as string!="hkaInterleavedUncompressedAnimation"
            || pap.Blend!=0 || rig.Names.Length!=22 || pap.Indices.Length!=22
            || !pap.Indices.Order().SequenceEqual(Enumerable.Range(0,22))
            || pap.Animation.GetValueOrDefault("transforms") is not object?[] poses
            || poses.Length==0 || poses.Length%22!=0 || poses.Length/22>LipSyncFrameLimit)
            throw new InvalidDataException("The resident mouth frames do not match the verified 22-bone layout.");
        return(poses,pap.Indices);
    }

    // Package already-validated vanilla expressions with a newly retargeted mouth.
    // Compressed expression objects are copied intact, never decoded or rewritten.
    internal static byte[] BundleResidentExpressions(byte[] mouth,IReadOnlyList<(string Motion,byte[] Bytes)> expressions,
        YasMotionTransfer.FaceRig rig,CancellationToken token)
    {
        if(expressions.Count==0)return mouth;
        if(expressions.Count>4 || expressions.Select(e=>e.Motion).Distinct().Count()!=expressions.Count)
            throw new InvalidDataException("Too many or conflicting facial companion clips.");
        var primary=EditingContainer(mouth);
        if(primary.Bindings.Length!=1)throw new InvalidDataException("The mouth library is not a single prepared clip.");
        var objects=primary.Objects.Select(o=>new Dictionary<string,object?>(o)).ToList();
        // Generated mouth wrappers have exactly the four independently owned objects.
        if(objects.Count!=4)throw new InvalidDataException("The prepared mouth contains unsupported objects.");
        var headers=new List<byte[]>{mouth.AsSpan(primary.Info,40).ToArray()};
        var timelines=new List<byte[]>{mouth[primary.Timeline..]};
        var bindingRefs=new List<object?>{primary.Bindings[0]+1};
        var animationRefs=new List<object?>{objects[primary.Bindings[0]]["animation"]};
        foreach(var expression in expressions)
        {
            token.ThrowIfCancellationRequested();
            PrepareSafeAnimation(expression.Bytes,"ResidentCompanion",token,rig,repair:false);
            var info=InspectDiagnostic(expression.Bytes,AnimationEditValueLimit);
            if(info.PapAnimationCount!=1 || info.Motions.Count!=1 || info.Motions[0].Blend!=1
                || info.DeclaredModel!=InspectDiagnostic(mouth).DeclaredModel
                || info.Motions[0].Binding!=InspectDiagnostic(mouth).Motions[0].Binding
                || Encoding.ASCII.GetString(expression.Bytes,info.InfoOffset,32).TrimEnd('\0')!=expression.Motion
                || !expression.Motion.StartsWith("cfxf_",StringComparison.Ordinal))
                throw new InvalidDataException("The facial companion does not match the receiving face rig and motion.");
            var reader=new TagReader(expression.Bytes[info.HavokOffset..info.TimelineOffset],valueLimit:AnimationEditValueLimit);
            var sourceObjects=reader.Read();
            ValidateResidentCompanionSchema(reader);
            var binding=sourceObjects.Single(o=>o.GetValueOrDefault("$class") as string=="hkaAnimationBinding");
            var motion=sourceObjects[Convert.ToInt32(binding["animation"])-1];
            RequireIndependentFacialMotion(binding,motion);
            var codec=motion.GetValueOrDefault("$class") as string;
            if(codec is not ("hkaSplineCompressedAnimation" or "hkaInterleavedUncompressedAnimation"))
                throw new InvalidDataException("The facial companion codec is unsupported.");
            var sourceContainer=sourceObjects.Single(o=>o.GetValueOrDefault("$class") as string=="hkaAnimationContainer");
            foreach(var key in new[]{"skeletons","skins","attachments"})
                if(sourceContainer.GetValueOrDefault(key) is object?[]{Length:>0})throw new InvalidDataException("Dependent facial companion references are unsupported.");
            var bindingRef=objects.Count+1;var motionRef=bindingRef+1;
            var ownedBinding=OwnedResidentObject(binding);ownedBinding["animation"]=motionRef;
            objects.Add(ownedBinding);objects.Add(OwnedResidentObject(motion));
            bindingRefs.Add(bindingRef);animationRefs.Add(motionRef);
            headers.Add(expression.Bytes.AsSpan(info.InfoOffset,40).ToArray());timelines.Add(expression.Bytes[info.TimelineOffset..]);
        }
        objects[1]["bindings"]=bindingRefs.ToArray();objects[1]["animations"]=animationRefs.ToArray();
        var hk=SerializeSummonObjects(primary,objects,[],token,trusted:ResidentFacialSchema.Value);
        using var output=new MemoryStream();using var writer=new BinaryWriter(output);
        var prefix=mouth[..26];var start=26+headers.Count*40;
        BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(8),(ushort)headers.Count);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(14),26);BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(18),start);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(22),start+hk.Length);output.Write(prefix);
        for(var i=0;i<headers.Count;i++){BinaryPrimitives.WriteInt16LittleEndian(headers[i].AsSpan(34),(short)i);output.Write(headers[i]);}
        output.Write(hk);foreach(var timeline in timelines)output.Write(timeline);
        var result=output.ToArray();var verified=EditingContainer(result);
        if(verified.Objects.Count!=objects.Count || !verified.Bindings.Select(i=>i+1).SequenceEqual(bindingRefs.Select(Convert.ToInt32)))
            throw new InvalidDataException("Resident facial library failed reference verification.");
        for(var i=0;i<objects.Count;i++)if(!SameSummonValue(objects[i],verified.Objects[i]))
            throw new InvalidDataException("Resident facial library changed a motion object during packaging.");
        return PrepareSafeAnimation(result,"ResidentFacialLibrary",token,rig,repair:false);
    }
}
