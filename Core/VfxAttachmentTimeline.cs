using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public sealed class AddedVfxState
{
    public string LibraryId {get;set;}="";
    public string Name {get;set;}="";
    public string Path {get;set;}="";
    public bool Active {get;set;}
    public int FormatVersion {get;set;}
    public List<string> PreviousPaths {get;set;}=[];
}

public static partial class PapInspector
{
    internal static byte[] AttachLibraryVfx(byte[] source,AddedVfxState state)
        => EditManualLipBody(source,single=>
        {
            foreach(var path in state.PreviousPaths.Distinct().Where(p=>p!=state.Path))
                single=AttachLibraryVfxSingle(single,new(){Path=path});
            return AttachLibraryVfxSingle(single,state);
        });

    private static byte[] AttachLibraryVfxSingle(byte[] source,AddedVfxState state)
    {
        if(!state.Path.StartsWith("vfx/lalalabs/attach_",StringComparison.Ordinal) || !state.Path.EndsWith(".avfx",StringComparison.Ordinal)
            || state.Path.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('/' or '_' or '.')))
            throw new InvalidDataException("Invalid added VFX path.");
        var start=ExpressionTimelineOffset(source);var t=source[start..];var chunks=ExpressionChunks(t);
        var existing=chunks.Where(c=>c.Type=="C012" && c.Length==72 && ExpressionString(t,c.Offset,20)==state.Path).ToArray();
        if(existing.Length>1)throw new InvalidDataException("The added VFX has ambiguous timeline entries.");
        if(existing is [var cue])
        {
            var id=BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(cue.Offset+8));
            var tracks=chunks.Where(c=>c.Type=="TMTR" && c.Length==24 && BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset+8))==id-1).ToArray();
            if(tracks.Length!=1)
                throw new InvalidDataException("The added VFX track changed. Restore the animation before replacing it.");
            var entries=ExpressionIds(t,tracks[0].Offset,12);
            if(entries.Length>1 || entries.Length==1 && entries[0]!=id)
                throw new InvalidDataException("The added VFX track changed. Restore the animation before replacing it.");
            var duration=state.Active?VfxBodyEnd(t,chunks):0;
            if(BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(cue.Offset+12))==duration && entries.Length==(state.Active?1:0))return source;
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(cue.Offset+12),duration);
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(tracks[0].Offset+16),state.Active?1:0);
            return source[..start].Concat(t).ToArray();
        }
        if(!state.Active)return source;
        if(chunks[0].Type!="TMDH" || chunks.Count(c=>c.Type=="TMAL")!=1 || chunks.Count(c=>c.Type=="TMAC")!=1)
            throw new UserNoticeException("This animation's VFX actor layout is not supported yet.");
        var header=chunks.Single(c=>c.Type=="TMAL");var actor=chunks.Single(c=>c.Type=="TMAC");
        if(header.Length!=16 || actor.Length!=28)throw new InvalidDataException("Unsupported VFX actor layout.");
        var trackIds=ExpressionIds(t,actor.Offset,20);var actors=ExpressionIds(t,header.Offset,8);
        if(actors.Length!=1 || actors[0]!=BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(actor.Offset+8)))
            throw new InvalidDataException("The VFX actor is ambiguous.");
        var ids=chunks.Where(c=>c.Type is "TMAC" or "TMTR" || c.Type.StartsWith('C'))
            .Select(c=>BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset+8))).ToArray();
        if(ids.Length==0 || ids.Distinct().Count()!=ids.Length || ids.Max()>short.MaxValue-2)
            throw new InvalidDataException("Unsupported VFX identifiers.");
        var track=(short)(ids.Max()+1);var entry=(short)(track+1);var insert=header.Offset+header.Length;
        const int added=96;
        using var stream=new MemoryStream();using var w=new BinaryWriter(stream,Encoding.UTF8,true);
        stream.Write(t.AsSpan(0,insert));var trackAt=(int)stream.Position;
        w.Write("TMTR"u8);w.Write(24);w.Write(track);w.Write((short)0);w.Write(0);w.Write(1);w.Write(0);
        var cueAt=(int)stream.Position;
        w.Write("C012"u8);w.Write(72);w.Write(entry);w.Write((short)0);w.Write(VfxBodyEnd(t,chunks));w.Write(0);w.Write(0);
        w.Write(new byte[]{1,0,255,255,2,0,255,255});
        for(var i=0;i<4;i++){w.Write(0);w.Write(i==3?4:3);}w.Write(3);w.Write(0);
        stream.Write(t.AsSpan(insert));
        var listAt=(int)stream.Position;foreach(var id in trackIds)w.Write(id);w.Write(track);
        var entryList=(int)stream.Position;w.Write(entry);
        var nameAt=(int)stream.Position;w.Write(Encoding.ASCII.GetBytes(state.Path+'\0'));
        while(stream.Length%4!=0)w.Write((byte)0);
        var vectorAt=(int)stream.Position;
        for(var i=0;i<13;i++)w.Write(i<3 || i>=9 ? 1f:0f);
        while(stream.Length%4!=t.Length%4)w.Write((byte)0);
        var result=stream.ToArray();
        void Int(int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at),value);
        Int(4,result.Length);Int(8,chunks.Count+2);Int(header.Offset+8,BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(header.Offset+8))+added);
        foreach(var c in chunks.Where(c=>c.Type=="TMPP" && c.Offset<insert))
        {var pointer=BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(c.Offset+8));if(pointer>0 && c.Offset+8+pointer>=insert)Int(c.Offset+8,pointer+added);}
        var movedActor=actor.Offset+added;Int(movedActor+20,listAt-movedActor-8);Int(movedActor+24,trackIds.Length+1);
        Int(trackAt+12,entryList-trackAt-8);Int(cueAt+20,nameAt-cueAt-8);
        var vector=vectorAt;for(var field=32;field<=56;field+=8){Int(cueAt+field,vector-cueAt-8);vector+=field==56?16:12;}
        if(ExpressionString(result,cueAt,20)!=state.Path || !ExpressionIds(result,movedActor,20).SequenceEqual(trackIds.Append(track)))
            throw new InvalidDataException("VFX attachment read-back failed.");
        var output=source[..start].Concat(result).ToArray();PrepareSafeAnimation(output,"AttachVfx",repair:false);return output;
    }
    internal static int VfxAttachmentFrames(byte[] source)
    {
        var single=ManualLipBodySource(source);var t=single[ExpressionTimelineOffset(single)..];
        return VfxBodyEnd(t,ExpressionChunks(t));
    }
    private static int VfxBodyEnd(byte[] t,List<ExpressionChunk> chunks)
    {
        var body=chunks.Where(c=>c.Type=="C009" && c.Length==24).ToArray();
        if(body.Length!=1)throw new UserNoticeException("The main animation timing is ambiguous.");
        var duration=BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(body[0].Offset+12));
        if(duration==-1)return -1; // indefinite poses stop through the shutdown trigger
        var end=checked(duration+Math.Max(0,(int)BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(body[0].Offset+10))));
        if(duration<1 || end>18000)throw new UserNoticeException("Attach VFX currently supports animations up to ten minutes long.");
        return end;
    }
}
