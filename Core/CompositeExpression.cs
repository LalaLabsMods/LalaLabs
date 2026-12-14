using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public sealed record CustomExpression(uint Id, string Name, uint Icon, string? Eyes, string? Mouth)
{
    public string Library => "llx"+ModScanner.Hash(Encoding.UTF8.GetBytes($"{Id}:{Eyes}:{Mouth}"))[..18].ToLowerInvariant();
    public void Validate()
    {
        if(Id<0x80000000 || string.IsNullOrWhiteSpace(Name) || Name.Length>80 || Name.Any(char.IsControl)
            || new[]{Eyes,Mouth}.Any(s=>s is not null && (s.Length is <1 or >60 || s.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_'))))
            throw new InvalidDataException("This saved expression has invalid details.");
    }
}

public static partial class PapInspector
{
    // Copy vanilla compressed tracks without resampling. Each half owns a disjoint
    // set of bones; neutral uses additive identity, never the skeleton's rest pose.
    internal static byte[] ComposeExpression(byte[] template,byte[]? eyes,byte[]? mouth,
        YasMotionTransfer.FaceRig rig,string name,CancellationToken token=default)
    {
        if(name.Length>=32||!name.StartsWith("cfxf_",StringComparison.Ordinal)||name.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_'))
            throw new InvalidDataException("Invalid custom expression identity.");
        PrepareSafeAnimation(template,"ExpressionStudioTemplate",token,rig,repair:false);
        var baseContainer=EditingContainer(template);
        var primary=baseContainer.Objects[baseContainer.Bindings.Single()];
        var animation=baseContainer.Objects[Convert.ToInt32(primary["animation"])-1];
        var bones=((object?[])primary["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
        var clips=new List<Dictionary<string,object?>>();
        var clipBones=new List<int[]>();
        foreach(var bytes in new[]{eyes,mouth})
        {
            token.ThrowIfCancellationRequested();
            var c=EditingContainer(bytes??template);var binding=c.Objects[c.Bindings.Single()];var clip=c.Objects[Convert.ToInt32(binding["animation"])-1];
            var mapped=((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
            if(binding["originalSkeletonName"] as string!=primary["originalSkeletonName"] as string
                ||Convert.ToInt32(binding["blendHint"])!=1
                ||mapped.Distinct().Count()!=mapped.Length||mapped.Any(b=>!bones.Contains(b))
                ||Convert.ToInt32(clip["numBlocks"])!=1||Convert.ToInt32(clip["numFrames"])!=2)
                throw new UserNoticeException("This facial pose cannot be combined yet. Choose another expression.");
            foreach(var key in new[]{"duration","numFrames","numBlocks","maxFramesPerBlock","blockDuration","blockInverseDuration","frameDuration"})
                if(!Equals(animation[key],clip[key]))throw new UserNoticeException("These facial poses have different timings. Choose another expression.");
            clips.Add(clip);
            clipBones.Add(mapped);
        }
        var masks=new List<byte[]>();var tracks=new List<byte[]>();
        foreach(var bone in bones)
        {
            token.ThrowIfCancellationRequested();
            var n=rig.Names[bone];var lower=IsMouthBone(n)||n.Contains("hoho",StringComparison.Ordinal)||n.Contains("cheek",StringComparison.OrdinalIgnoreCase);
            var index=lower?1:0;
            var neutral=(lower?mouth:eyes) is null||!clipBones[index].Contains(bone);
            if(neutral)
            {
                // Native facial identity: no translation, rotation or scale payload.
                // Do not emit an explicit float quaternion for an unchanged track.
                masks.Add([0x45,0,0,0]);tracks.Add([]);continue;
            }
            var part=RewriteSummonSpline(clips[index],clipBones[index],[bone],rig,false,new HashSet<int>(),default,token,
                validateQuaternionFloats:true);
            masks.Add(part.Data[..4]);tracks.Add(part.Data[4..part.FloatOffsets[0]]);
        }
        using var data=new MemoryStream();foreach(var mask in masks)data.Write(mask);foreach(var track in tracks)data.Write(track);
        var floatOffset=(int)data.Length;while(data.Length%16!=0)data.WriteByte(0);
        var outputClip=new Dictionary<string,object?>(animation){["data"]=data.ToArray(),["blockOffsets"]=new object?[]{0},["floatBlockOffsets"]=new object?[]{floatOffset}};
        var objects=baseContainer.Objects.Select(o=>new Dictionary<string,object?>(o)).ToArray();objects[Convert.ToInt32(primary["animation"])-1]=outputClip;
        var hk=SerializeSummonObjects(baseContainer,objects,[],token);
        var info=InspectDiagnostic(template);var timeline=template[info.TimelineOffset..];
        var cues=ExpressionChunks(timeline).Where(c=>c.Type=="C009"&&c.Length==24).ToArray();
        if(cues.Length!=1)throw new InvalidDataException("The custom expression template has an unsupported timeline.");
        using var renamed=new MemoryStream();renamed.Write(timeline);var at=(int)renamed.Position;renamed.Write(Encoding.ASCII.GetBytes(name+"\0"));
        while(renamed.Length%4!=timeline.Length%4)renamed.WriteByte(0);
        timeline=renamed.ToArray();BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(4),timeline.Length);
        BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(cues[0].Offset+20),at-cues[0].Offset-8);
        var result=template[..info.HavokOffset].Concat(hk).Concat(timeline).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22),info.HavokOffset+hk.Length);
        result.AsSpan(info.InfoOffset,32).Clear();Encoding.ASCII.GetBytes(name).CopyTo(result.AsSpan(info.InfoOffset));
        var verified=EditingContainer(result);var v=verified.Objects[Convert.ToInt32(verified.Objects[verified.Bindings.Single()]["animation"])-1];
        for(var i=0;i<bones.Length;i++)
        {
            var part=RewriteSummonSpline(v,bones,[bones[i]],rig,false,new HashSet<int>(),default,token,validateQuaternionFloats:true);
            if(!part.Data.AsSpan(0,4).SequenceEqual(masks[i])||!part.Data.AsSpan(4,part.FloatOffsets[0]-4).SequenceEqual(tracks[i]))
                throw new InvalidDataException("The custom expression changed a selected facial track.");
        }
        return PrepareSafeAnimation(result,"ExpressionStudioOutput",token,rig,repair:false);
    }
}
