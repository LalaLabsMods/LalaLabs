using System.Buffers.Binary;
using System.Text;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class VfxEffectAdapter
{
    internal sealed record Node(string Tag,int At,int Size)
    {internal int Total=>8+((Size+3)&~3);}
    internal static int Int(byte[] b,int at)=>BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
    internal static List<Node> Nodes(byte[] b,int start,int end)
    {
        var list=new List<Node>();
        for(var at=start;at<end;)
        {
            if(at>end-8 || list.Count>16384)throw new InvalidDataException("Invalid VFX node table.");
            var size=Int(b,at+4);if(size<0 || size>end-at-8)throw new InvalidDataException("Invalid VFX field size.");
            var name=b.AsSpan(at,4).ToArray();Array.Reverse(name);
            var n=new Node(Encoding.ASCII.GetString(name).Trim('\0'),at,size);
            if(at+n.Total>end)throw new InvalidDataException("Invalid VFX padding.");
            list.Add(n);at+=n.Total;
        }
        return list;
    }
    internal static List<Node> Children(byte[] b,Node n)=>Nodes(b,n.At+8,n.At+8+n.Size);
    private static byte[] Slice(byte[] b,Node n)=>b.AsSpan(n.At,n.Total).ToArray();
    private static byte[] Wrap(string tag,byte[] bytes)
    {
        using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
        var name=Encoding.ASCII.GetBytes(tag.PadRight(4,'\0'));Array.Reverse(name);w.Write(name);w.Write(bytes.Length);w.Write(bytes);
        while(stream.Length%4!=0)w.Write((byte)0);return stream.ToArray();
    }
    internal static void Validate(byte[] bytes)
    {
        if(bytes.Length is <8 or >32*1024*1024 || !bytes.AsSpan(0,4).SequenceEqual("XFVA"u8) || Int(bytes,4)!=bytes.Length-8)
            throw new UserNoticeException("This effect has an unsupported VFX file layout.");
        _=Nodes(bytes,8,bytes.Length);
    }
    internal static byte[] StripAudio(byte[] original)
    {
        Validate(original);byte[]? result=null;
        foreach(var emitter in Nodes(original,8,original.Length).Where(n=>n.Tag=="Emit"))
        foreach(var field in Children(original,emitter).Where(n=>n.Tag is "SdNm" or "SdNo"))
        {
            if(field.Tag=="SdNo" && field.Size!=4)throw new UserNoticeException("This effect has an unsupported sound reference.");
            if(original.AsSpan(field.At+8,field.Size).IndexOfAnyExcept((byte)0)<0)continue;
            result??=original.ToArray();
            // Native emitters with an empty sound name do not request audio.
            // Retain the original field tags, sizes, padding and visual data.
            result.AsSpan(field.At+8,field.Size).Clear();
        }
        var muted=result??original;
        if(VfxLibraryStore.References(muted).Any(p=>p.EndsWith(".scd",StringComparison.OrdinalIgnoreCase)))
            throw new UserNoticeException("This effect has sound links that cannot be removed safely yet.");
        return muted;
    }
    // Exact KILL payload from the working reference: 10-frame fade,
    // enabled operation flag and the -1 lifetime sentinel must be retained.
    private static byte[] KillClip()
    {
        var payload=new byte[164];BinaryPrimitives.WriteInt32LittleEndian(payload,0x4b494c4c);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4),10);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8),1);
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(20),-1f);
        return Wrap("Clip",payload);
    }
    private static byte[] KillItem(int frame,int clip)
    {
        using var data=new MemoryStream();
        foreach(var (name,value) in new[]{("bEna",1),("StTm",frame),("EdTm",frame+1),("BdNo",-1),("EfNo",-1),("EmNo",-1),("Plfm",0),("ClNo",clip)})
            data.Write(Wrap(name,BitConverter.GetBytes(value)));
        return data.ToArray();
    }
    private static byte[] AddKill(byte[] bytes,Node? timeline,int atFrame)
    {
        var fields=timeline is null ? [] : Children(bytes,timeline);var items=fields.LastOrDefault(n=>n.Tag=="Item");
        var count=items is null ? 0:Children(bytes,items).Count(n=>n.Tag=="bEna");var clips=fields.Count(n=>n.Tag=="Clip");
        using var data=new MemoryStream();
        if(timeline is null)
            foreach(var (tag,value) in new[]{("LpSt",0),("LpEd",0),("BnNo",-1),("TICn",1),("CpCn",1)})data.Write(Wrap(tag,BitConverter.GetBytes(value)));
        else
        {
            if(fields.Count(n=>n.Tag=="TICn")!=1 || fields.Count(n=>n.Tag=="CpCn")!=1)throw new UserNoticeException("This effect's lifecycle cannot be adapted safely yet.");
            foreach(var field in fields)
            {
                var part=Slice(bytes,field);
                if(field.Tag=="TICn")BinaryPrimitives.WriteInt32LittleEndian(part.AsSpan(8),count+1);
                if(field.Tag=="CpCn")BinaryPrimitives.WriteInt32LittleEndian(part.AsSpan(8),clips+1);
                data.Write(part);
            }
        }
        var prior=items is null ? [] : bytes.AsSpan(items.At+8,items.Size).ToArray();
        data.Write(Wrap("Item",prior.Concat(KillItem(atFrame,clips)).ToArray()));data.Write(KillClip());
        return Wrap("TmLn",data.ToArray());
    }
    internal static byte[] Prepare(byte[] original,int endFrame,bool remapAttachments=true)
    {
        original=StripAudio(original);if(endFrame!=-1 && endFrame is <1 or >18000)throw new UserNoticeException("Unsupported VFX attachment duration.");
        var top=Nodes(original,8,original.Length);var timelines=top.Where(n=>n.Tag=="TmLn").ToArray();
        if(timelines.Length is <1 or >256 || !top.Any(n=>n.Tag=="Schd"))throw new UserNoticeException("This effect has no supported playback scheduler.");
        var shutdown=new Dictionary<int,byte[]>();var active=new HashSet<int>();var schedulers=new Dictionary<int,byte[]>();
        var newDeath=timelines.Length;
        var sharedDeath=new Dictionary<int,int>();var extraDeaths=new List<byte[]>();
        // Some effects deliberately reuse their ordinary timeline for shutdown.
        // Give shutdown its own copy before adding KILL, so startup stays intact.
        foreach(var scheduler in top.Where(n=>n.Tag=="Schd"))
        {
            var fields=Children(original,scheduler);var normal=fields.LastOrDefault(n=>n.Tag=="Item");
            if(normal is not null)foreach(var row in Children(original,normal).Where(n=>n.Tag=="TlNo"))
            {var index=Int(original,row.At+8);if(index>=0 && index<timelines.Length)active.Add(index);}
        }
        foreach(var scheduler in top.Where(n=>n.Tag=="Schd"))
        {
            var fields=Children(original,scheduler);var trigger=fields.LastOrDefault(n=>n.Tag=="Trgr");
            if(trigger is null)throw new UserNoticeException("This effect has no supported shutdown trigger table.");
            var rows=Children(original,trigger).Where(n=>n.Tag=="TlNo").ToArray();
            if(rows.Length<12)throw new UserNoticeException("This effect has an unsupported shutdown trigger table.");
            // Cumulative trigger tables start with the ordinary scheduled
            // items. The first of the twelve trigger rows is shutdown, as
            // verified against the working reference and standalone TEST3.
            var death=Int(original,rows[^12].At+8);
            if(death>=timelines.Length || death< -1)throw new InvalidDataException("Invalid shutdown timeline.");
            var deathRoute=death;
            if(death>=0 && active.Contains(death))
            {
                if(!sharedDeath.TryGetValue(death,out deathRoute))
                {sharedDeath[death]=deathRoute=newDeath+1+extraDeaths.Count;extraDeaths.Add(AddKill(original,timelines[death],0));}
            }
            else if(death>=0)shutdown[death]=AddKill(original,timelines[death],0);
            else deathRoute=newDeath;
            var normal=fields.LastOrDefault(n=>n.Tag=="Item");
            if(normal is not null)foreach(var row in Children(original,normal).Where(n=>n.Tag=="TlNo"))
            {var index=Int(original,row.At+8);if(index>=0 && index<timelines.Length)active.Add(index);}
            var part=Slice(original,scheduler);
            // Patch the first trigger even in the earliest cumulative table.
            // The following eleven triggers have independent purposes.
            var itemCount=fields.Single(n=>n.Tag=="ItCn");var ordinary=Int(original,itemCount.At+8);
            foreach(var node in fields.Where(n=>n.Tag=="Trgr"))
            {
                var refs=Children(original,node).Where(n=>n.Tag=="TlNo").ToArray();
                if(refs.Length>ordinary && deathRoute!=death)
                    BinaryPrimitives.WriteInt32LittleEndian(part.AsSpan(refs[ordinary].At-scheduler.At+8),deathRoute);
            }
            schedulers[scheduler.At]=part;
        }
        if(active.Count==0)throw new UserNoticeException("This effect has no supported start timeline.");
        using var output=new MemoryStream();output.Write(original.AsSpan(0,8));
        foreach(var n in top)
        {
            byte[] part;
            if(schedulers.TryGetValue(n.At,out var sch))part=sch;
            else if(n.Tag=="TmLn")
            {var index=Array.FindIndex(timelines,t=>t.At==n.At);part=shutdown.GetValueOrDefault(index)??(endFrame>0 && active.Contains(index)?AddKill(original,n,endFrame):Slice(original,n));}
            else
            {
                part=Slice(original,n);
                if(n.Tag=="TlCn")BinaryPrimitives.WriteInt32LittleEndian(part.AsSpan(8),timelines.Length+1+extraDeaths.Count);
                if(n.Tag=="Bind" && remapAttachments)part=RemapBinder(part);
                if(n.Tag=="Efct")
                {
                    var fields=Nodes(part,8,part.Length);var kind=fields.SingleOrDefault(f=>f.Tag=="EfVT");
                    if(kind is not null && Int(part,kind.At+8) is 6 or 7 or 9)
                        foreach(var field in fields.Where(f=>f.Tag is "bAGm" or "bAOV"))part.AsSpan(field.At+8,field.Size).Clear();
                }
            }
            output.Write(part);
        }
        output.Write(AddKill(original,null,0));foreach(var death in extraDeaths)output.Write(death);
        var result=output.ToArray();BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4),result.Length-8);
        // Camera-only effectors are unrelated to the attached visual and can
        // otherwise shake/blur the whole scene. Keep table indices stable and
        // disconnect their references rather than deleting table entries.
        var camera=top.Where(n=>n.Tag=="Efct").Select((n,i)=>(Node:n,Index:i))
            .Where(p=>Children(original,p.Node).Any(f=>f.Tag=="EfVT" && f.Size==4 && Int(original,f.At+8)is 6 or 7 or 9))
            .Select(p=>p.Index).ToHashSet();
        void Disconnect(int start,int end,int depth)
        {
            if(depth>12)return;
            foreach(var field in Nodes(result,start,end))
            {
                if(field.Tag=="EfNo" && field.Size==4 && camera.Contains(Int(result,field.At+8)))BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(field.At+8),-1);
                else if(field.Size>=8){try{Disconnect(field.At+8,field.At+8+field.Size,depth+1);}catch(InvalidDataException){}}
            }
        }
        if(camera.Count>0)Disconnect(8,result.Length,0);
        Validate(result);return result;
    }
    private static byte[] RemapBinder(byte[] source)
    {
        var b=source.ToArray();
        foreach(var prop in Nodes(b,8,b.Length).Where(n=>n.Tag is "PrpS" or "Prp1" or "Prp2" or "PrpG"))
        foreach(var n in Children(b,prop))
        {
            if(n.Tag=="BPT" && n.Size==4 && Int(b,n.At+8)==1)BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(n.At+8),0);
            if(n.Tag=="BPID" && n.Size==4 && Int(b,n.At+8) is 3 or 4 or 5 or 77 or 78)BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(n.At+8),29);
        }
        return b;
    }
    internal static byte[] RemapAttachments(byte[] source)
    {
        Validate(source);using var stream=new MemoryStream();stream.Write(source.AsSpan(0,8));
        foreach(var n in Nodes(source,8,source.Length))stream.Write(n.Tag=="Bind"?RemapBinder(Slice(source,n)):Slice(source,n));
        var result=stream.ToArray();BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4),result.Length-8);return result;
    }
    internal static byte[] RemapPaths(byte[] bytes,IReadOnlyDictionary<string,string> paths)
    {
        Validate(bytes);
        if(paths.Count==0 || !VfxLibraryStore.References(bytes).Any(paths.ContainsKey))return bytes.ToArray();
        byte[] PreserveTag(Node node,byte[] payload)
        {
            var result=new byte[8+((payload.Length+3)&~3)];
            // Three-character AVFX tags use leading NUL padding in their
            // decoded name. Re-encoding a trimmed name with trailing padding
            // creates a different native field (e.g. RGB colour curves).
            bytes.AsSpan(node.At,4).CopyTo(result);
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4),payload.Length);
            payload.CopyTo(result,8);return result;
        }
        byte[] Rewrite(int start,int end,int depth)
        {
            if(depth>12)throw new InvalidDataException("VFX nesting exceeds the supported limit.");
            using var stream=new MemoryStream();
            foreach(var n in Nodes(bytes,start,end))
            {
                var text=Encoding.ASCII.GetString(bytes,n.At+8,n.Size).TrimEnd('\0');
                if(paths.TryGetValue(text,out var path))stream.Write(PreserveTag(n,Encoding.ASCII.GetBytes(path+'\0')));
                else if(n.Size>=8)
                {
                    byte[]? child=null;
                    try{child=Rewrite(n.At+8,n.At+8+n.Size,depth+1);}catch(InvalidDataException){}
                    stream.Write(child is null || child.AsSpan().SequenceEqual(bytes.AsSpan(n.At+8,n.Size)) ? Slice(bytes,n):PreserveTag(n,child));
                }
                else stream.Write(Slice(bytes,n));
            }
            return stream.ToArray();
        }
        var result=bytes[..8].Concat(Rewrite(8,bytes.Length,0)).ToArray();BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4),result.Length-8);Validate(result);return result;
    }
}
