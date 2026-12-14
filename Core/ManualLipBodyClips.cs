using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static void ValidateManualLipConnection(byte[] body,byte[] face,string library)
    {
        var single=ManualLipBodySource(body);
        var scheduled=ScheduledLipClips(single);
        if(!BodyLipLibraryMatches(single,library) || scheduled.Length==0 || face.Length<26
            || !face.AsSpan(0,4).SequenceEqual("pap "u8))
            throw new InvalidDataException("The generated lip sync is not connected to its facial library.");
        var count=BinaryPrimitives.ReadUInt16LittleEndian(face.AsSpan(8));
        var info=BinaryPrimitives.ReadInt32LittleEndian(face.AsSpan(14));
        var hk=BinaryPrimitives.ReadInt32LittleEndian(face.AsSpan(18));
        if(count is <1 or >2048 || info<26 || (long)info+40L*count>hk || hk>face.Length)
            throw new InvalidDataException("The generated facial library has an invalid clip table.");
        var names=Enumerable.Range(0,count).Select(i=>Encoding.ASCII.GetString(face,info+i*40,32).TrimEnd('\0')).ToHashSet(StringComparer.Ordinal);
        if(scheduled.Any(name=>!names.Contains(name)))
            throw new InvalidDataException("The dance requests a lip-sync clip missing from its generated facial library.");
    }

    internal static int ManualLipBodyClipIndex(byte[] source)
    {
        var info=InspectDiagnostic(source,AnimationEditValueLimit,allowPredictivePadding:true);
        if(info.ModelType!=0 || info.Variant!=0 || info.Motions.Count!=info.PapAnimationCount)
            throw new UserNoticeException("The main dance clip could not be identified safely.");
        if(info.PapAnimationCount==1) return 0;
        PrepareSafeAnimation(source,"ManualLipCombinedBody",repair:false);
        var candidates=info.Motions.Where(m=>m.Blend==0 && m.Tracks>=90 && m.Duration>=10).ToArray();
        if(info.PapAnimationCount!=2 || candidates.Length!=1)
            throw new UserNoticeException("Create Lip Sync needs one identifiable main dance clip.");
        var main=candidates[0];
        if(BinaryPrimitives.ReadInt16LittleEndian(source.AsSpan(info.InfoOffset+main.Index*40+34))!=main.Index
            || info.Motions.Where(m=>m.Index!=main.Index).Any(m=>m.Blend!=0 || m.Tracks>16 || m.Duration>=main.Duration)
            || info.Motions.Any(m=>Encoding.ASCII.GetString(source,info.InfoOffset+m.Index*40,32).StartsWith("cfx",StringComparison.Ordinal)))
            throw new UserNoticeException("The other animation clips cannot be kept separate from lip sync safely yet.");
        return main.Index;
    }

    // This managed-only wrapper gives the timeline editor one real binding and
    // clip. It is never loaded into Havok, and its motion is never written back.
    internal static byte[] ManualLipBodySource(byte[] source)
    {
        // Keep the ordinary single-clip path free of another full motion parse.
        if(source.Length>=26 && source.AsSpan(0,4).SequenceEqual("pap "u8)
            && BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8))==1) return source;
        var index=ManualLipBodyClipIndex(source);
        var c=EditingContainer(source);
        var binding=c.Objects[c.Bindings[index]];
        var animation=c.Objects[Convert.ToInt32(binding["animation"])-1];
        var local=new Dictionary<string,object?>(c.Objects[1]){["bindings"]=new object?[]{3},["animations"]=new object?[]{4}};
        var hk=SerializeSummonObjects(c,[c.Objects[0],local,new Dictionary<string,object?>(binding){["animation"]=4},animation],[],default);
        var timeline=SummonTimelineSlice(c,index);
        var result=new byte[66+hk.Length+timeline.Length];
        source.AsSpan(0,26).CopyTo(result);source.AsSpan(c.Info+40*index,40).CopyTo(result.AsSpan(26));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8),1);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(60),0);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(14),26);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(18),66);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22),66+hk.Length);
        hk.CopyTo(result,66);timeline.CopyTo(result,66+hk.Length);
        return result;
    }

    internal static byte[] EditManualLipBody(byte[] source,Func<byte[],byte[]> edit)
    {
        var single=ManualLipBodySource(source);
        if(ReferenceEquals(single,source)) return edit(source);
        var selected=ManualLipBodyClipIndex(source);
        var edited=edit(single);
        var singleEnd=ExpressionTimelineOffset(single);
        if(!single.AsSpan(0,singleEnd).SequenceEqual(edited.AsSpan(0,singleEnd)))
            throw new InvalidDataException("Lip-sync attachment changed the isolated body motion.");
        var start=ExpressionTimelineOffset(source);var position=start;
        using var output=new MemoryStream();output.Write(source.AsSpan(0,start));
        for(var index=0;index<BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8));index++)
        {
            while(index>0 && position<source.Length && source[position]==0){output.WriteByte(0);position++;}
            if(position>source.Length-12 || !source.AsSpan(position,4).SequenceEqual("TMLB"u8))throw new InvalidDataException("Invalid body timeline.");
            var size=BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(position+4));
            if(size<12 || size>source.Length-position)throw new InvalidDataException("Invalid body timeline size.");
            if(index==selected)output.Write(edited.AsSpan(singleEnd));else output.Write(source.AsSpan(position,size));
            position+=size;
        }
        output.Write(source.AsSpan(position));
        var result=output.ToArray();
        PrepareSafeAnimation(result,"ManualLipCombinedAttachment",repair:false);
        return result;
    }
}
