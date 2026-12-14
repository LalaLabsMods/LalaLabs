using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public sealed record AudioSettings(int Channel, int Volume, bool Proximity, float Range);
public sealed class AudioAdjustmentState
{
    public AudioSettings Settings { get; set; } = new(1, 100, true, 30);
    public List<AudioAdjustmentSource> Sources { get; set; } = [];
}
public sealed record AudioAdjustmentSource(string Original, string Alias, string Baseline);

// Metadata-only edits. Encoded samples, tracks and loop points are never rewritten.
internal static class ScdAudio
{
    internal sealed record Info(AudioSettings Settings, bool Spatial);
    private static (int[] Sounds, int[] Layouts) Entries(byte[] b)
    {
        if(b.Length is <0x50 or >32*1024*1024 || !b.AsSpan(0,8).SequenceEqual("SEDBSSCF"u8) || b[12]!=0
            || BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(14))!=0x30)
            throw new InvalidDataException("This sound file format is not supported yet.");
        int I(int p)=>BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p));
        int U(int p)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p));
        var count=U(0x30);var tracks=U(0x32);var audio=U(0x34);
        if(count is <1 or >256 || tracks>4096 || audio>4096)throw new InvalidDataException("Unsupported sound entry count.");
        int Align(int n)=>(n+15)&~15;
        var layoutTable=Align(Align(Align(0x50+count*4)+tracks*4)+audio*4);
        if(I(0x40)!=layoutTable || layoutTable>b.Length-count*4)
            throw new InvalidDataException("This sound file has an unsupported spatial layout.");
        int[] Read(int at,int minimum)=>Enumerable.Range(0,count).Select(n=>
        {
            var offset=I(at+n*4);
            if(offset<layoutTable+count*4 || offset>b.Length-minimum)
                throw new InvalidDataException("Invalid sound entry offset.");
            return offset;
        }).ToArray();
        var sounds=Read(0x50,16);var layouts=Read(layoutTable,32);
        foreach(var p in layouts)
            if(U(p)<32 || U(p)>b.Length-p)throw new InvalidDataException("Invalid spatial entry length.");
        var regions=layouts.Select(p=>(Start:p,End:p+U(p))).Concat(sounds.Select(p=>(Start:p,End:p+16))).OrderBy(p=>p.Start).ToArray();
        if(regions.Zip(regions.Skip(1)).Any(pair=>pair.First.End>pair.Second.Start))
            throw new InvalidDataException("Overlapping sound metadata entries.");
        var trackTable=Align(0x50+count*4);var audioTable=Align(trackTable+tracks*4);
        if(I(0x38)!=trackTable || I(0x3c)!=audioTable)
            throw new InvalidDataException("Unsupported sound offset tables.");
        var payloads=Enumerable.Range(0,tracks).Select(n=>I(trackTable+n*4))
            .Concat(Enumerable.Range(0,audio).Select(n=>I(audioTable+n*4))).Where(p=>p!=0).ToArray();
        if(payloads.Length==0 || payloads.Any(p=>p<0||p>=b.Length)
            ||sounds.Any(p=>p+16>payloads.Min()) ||layouts.Any(p=>p+U(p)>sounds.Min()))
            throw new InvalidDataException("Sound metadata overlaps the track or encoded audio data.");
        return(sounds,layouts);
    }
    internal static Info Inspect(byte[] b)
    {
        var (sounds,layouts)=Entries(b);var s=sounds[0];var p=layouts[0];
        var volume=BitConverter.ToSingle(b,s+8);
        if(sounds.Any(at=>!float.IsFinite(BitConverter.ToSingle(b,at+8)) || BitConverter.ToSingle(b,at+8)<0 || BitConverter.ToSingle(b,at+8)>10
            || b[at+1] is <1 or >20))throw new InvalidDataException("Unsupported sound volume or channel.");
        var spatial=layouts.All(at=>b[at+2]==3 && BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at))>=128);
        var range=spatial?BitConverter.ToSingle(b,p+52):30;
        if(!float.IsFinite(range) || range<0 || range>10000)throw new InvalidDataException("Unsupported sound distance.");
        return new(new(b[s+1],(int)MathF.Round(volume*100),(b[p+4]&2)==0 && (b[p+12]&16)==0,range),spatial);
    }
    internal static byte[] Adjust(byte[] original,AudioSettings settings)
    {
        if(settings.Channel is <1 or >20 || settings.Volume is <0 or >100
            || !float.IsFinite(settings.Range) || settings.Range is <1 or >100)
            throw new InvalidDataException("Invalid audio settings.");
        var info=Inspect(original);
        if(!info.Spatial && (settings.Proximity!=info.Settings.Proximity || settings.Range!=info.Settings.Range))
            throw new InvalidDataException("Proximity controls are not supported for this sound layout.");
        var b=original.ToArray();var (sounds,layouts)=Entries(b);
        foreach(var s in sounds)
        {
            b[s+1]=(byte)settings.Channel;
            BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(s+8),settings.Volume/100f);
        }
        if(info.Spatial)foreach(var p in layouts)
        {
            b[p+4]=(byte)(settings.Proximity?b[p+4]&~2:b[p+4]|2);
            b[p+12]=(byte)(settings.Proximity?b[p+12]&~16:b[p+12]|16);
            // Retain the authored full-volume/fade ratio when resizing the range.
            var max=BitConverter.ToSingle(original,p+52);var min=BitConverter.ToSingle(original,p+56);
            if(!float.IsFinite(min)||min<0||min>max)throw new InvalidDataException("Invalid sound fade distance.");
            BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(p+52),settings.Range);
            BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(p+56),max>0?settings.Range*min/max:0);
        }
        _=Inspect(b);return b;
    }
}

public static partial class PapInspector
{
    internal static string[] AttachedAudio(byte[] source)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _=EditManualLipBody(source,single=>
        {
            var t=single[ExpressionTimelineOffset(single)..];
            foreach(var c in ExpressionChunks(t).Where(c=>c.Type=="C063"))
            {
                if(c.Length!=32)throw new InvalidDataException("Unsupported attached sound trigger.");
                var path=ExpressionString(t,c.Offset,20);
                if(!path.StartsWith("sound/",StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".scd",StringComparison.OrdinalIgnoreCase)
                    ||path.Contains("..")||path.Any(c=>c<' ' || c=='\\'))throw new InvalidDataException("Invalid attached sound path.");
                paths.Add(path);
            }
            return single;
        });return paths.ToArray();
    }
    internal static byte[] RedirectAudio(byte[] source,IReadOnlyDictionary<string,string> paths)
        =>EditManualLipBody(source,single=>
        {
            var start=ExpressionTimelineOffset(single);var t=single[start..];var chunks=ExpressionChunks(t);
            using var stream=new MemoryStream();stream.Write(t);var edits=new List<(int At,int Pointer)>();
            foreach(var c in chunks.Where(c=>c.Type=="C063"))
            {
                if(c.Length!=32)throw new InvalidDataException("Unsupported attached sound trigger.");
                var old=ExpressionString(t,c.Offset,20);
                if(!paths.TryGetValue(old,out var path)||path==old)continue;
                if(!path.StartsWith("sound/",StringComparison.OrdinalIgnoreCase)||!path.EndsWith(".scd",StringComparison.OrdinalIgnoreCase)
                    ||path.Contains("..")||path.Any(c=>c<' '||c=='\\'))throw new InvalidDataException("Invalid adjusted sound path.");
                edits.Add((c.Offset+20,checked((int)stream.Position)-c.Offset-8));
                stream.Write(Encoding.UTF8.GetBytes(path+'\0'));
            }
            if(edits.Count==0)return single;
            while(stream.Length%4!=0)stream.WriteByte(0);
            var output=stream.ToArray();BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4),output.Length);
            foreach(var (at,pointer) in edits)BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at),pointer);
            return single[..start].Concat(output).ToArray();
        });
}
