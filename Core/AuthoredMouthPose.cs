using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

// Keys are recipe identities; keep them stable while the trial poses are reviewed.
internal sealed record AuthoredMouthPose(string Key,string Name,string Tags,string Primary,float Strength=1,
    string? Secondary=null,float Blend=0,float Width=1,float Open=0,float Tongue=0,float TongueSide=0,
    float TongueCurl=0,float Puff=0,float Skew=0,float TongueWidth=.78f)
{
    internal static AuthoredMouthPose? Find(string key)=>All.FirstOrDefault(p=>p.Key==key);
    internal static readonly AuthoredMouthPose[] All=
    [
        new("trial_soft_open","Soft Open","Custom|Open mouth","surprised",.4f,Width:1.05f,Open:.015f),
        new("trial_round_o","Rounded O","Custom|Open mouth|Surprised","surprised",.8f,Width:.65f,Open:.04f),
        new("trial_wide_ah","Wide Ah","Custom|Open mouth","ho",.9f,Width:1.18f,Open:.08f),
        new("trial_big_yell","Big Yell","Custom|Open mouth|Yelling","surprised",1.1f,Secondary:"ho",Blend:.4f,Width:1.12f,Open:.16f),
        new("trial_angry_shout","Angry Shout","Custom|Angry|Open mouth|Yelling","ho",1.15f,Secondary:"hu",Blend:.2f,Width:1.08f,Open:.1f),
        new("trial_toothy_growl","Toothy Growl","Custom|Angry|Growling","hu",1.1f,Secondary:"grin",Blend:.25f,Width:1.12f,Open:.035f),
        new("trial_open_growl","Open Growl","Custom|Angry|Open mouth|Growling","hu",1,Secondary:"ho",Blend:.45f,Width:1.16f,Open:.08f),
        new("trial_little_blep","Little Blep","Custom|Tongue out|Blep|Playful","surprised",.23f,Width:.95f,Open:.015f,Tongue:.08f,TongueCurl:5,TongueWidth:.68f),
        new("trial_tongue_out","Tongue Out","Custom|Tongue out|Open mouth|Playful","surprised",.55f,Open:.04f,Tongue:.32f,TongueCurl:-7),
        new("trial_cheeky_tongue","Cheeky Tongue","Custom|Tongue out|Smile|Playful","grin",.65f,Secondary:"surprised",Blend:.25f,Open:.035f,Tongue:.22f,TongueCurl:10),
        new("trial_sideways_tongue","Sideways Tongue","Custom|Tongue out|Playful","surprised",.35f,Open:.035f,Tongue:.2f,TongueSide:.22f,TongueCurl:8,Skew:.2f,TongueWidth:.72f),
        new("trial_small_gasp","Small Gasp","Custom|Open mouth|Surprised","surprised",.32f,Width:.72f,Open:.025f),
        new("trial_toothy_smile","Toothy Smile","Custom|Happy|Smile|Open mouth","grin",.85f,Secondary:"ho",Blend:.2f,Width:1.2f,Open:.04f),
        new("trial_puffed_pout","Puffed Pout","Custom|Closed mouth|Pout","kiss",.75f,Width:.9f,Puff:.14f),
        new("trial_crooked_smirk","Crooked Smirk","Custom|Smile|Playful","bossy",.8f,Secondary:"grin",Blend:.2f,Width:1.08f,Skew:.65f),
        new("trial_round_yell_large","Round Yell · Large","Custom|Open mouth|Yelling","surprised",.95f,Width:1.25f,Open:.3f),
        new("trial_round_yell_huge","Round Yell · Huge","Custom|Open mouth|Yelling","surprised",1,Width:1.5f,Open:.5f),
        new("trial_round_yell_comic","Round Yell · Comic","Custom|Open mouth|Yelling","surprised",1,Width:1.8f,Open:.8f),
    ];
}

public static partial class PapInspector
{
    internal static byte[] AuthorMouthPose(byte[] template,byte[] first,byte[]? second,
        YasMotionTransfer.FaceRig rig,AuthoredMouthPose profile,CancellationToken token)
    {
        var container=EditingContainer(template);var binding=container.Objects[container.Bindings.Single()];
        var bones=((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
        var a=ReadAuthoredStatic(first,rig,token);var b=second is null?a:ReadAuthoredStatic(second,rig,token);
        var poses=rig.Names.Select(_=>AuthoredIdentity()).ToArray();
        foreach(var bone in bones)
        {
            token.ThrowIfCancellationRequested();var name=rig.Names[bone];
            if(!IsStudioMouthBone(name))continue;
            var t=Vector3.Lerp(AuthoredTranslation(a[bone]),AuthoredTranslation(b[bone]),profile.Blend);
            var q=Quaternion.Slerp(AuthoredRotation(a[bone]),AuthoredRotation(b[bone]),profile.Blend);
            var s=Vector3.Lerp(AuthoredScale(a[bone]),AuthoredScale(b[bone]),profile.Blend);
            var sided=name.EndsWith("_l",StringComparison.Ordinal)?1:name.EndsWith("_r",StringComparison.Ordinal)?-1:0;
            var strength=profile.Strength*(1+sided*profile.Skew);
            poses[bone]=AuthoredValues(t*strength,Quaternion.Slerp(Quaternion.Identity,q,strength),Vector3.Lerp(Vector3.One,s,strength));
        }
        var face=Array.IndexOf(rig.Names,"j_f_face");var left=Array.IndexOf(rig.Names,"j_f_uslip_l");
        var right=Array.IndexOf(rig.Names,"j_f_uslip_r");var tongue=Array.IndexOf(rig.Names,"j_f_bero_01");
        var tip=Array.IndexOf(rig.Names,"j_f_bero_03");
        if(new[]{face,left,right,tongue,tip}.Any(i=>i<0)||!bones.Contains(tongue)||!bones.Contains(tip))
            throw new InvalidDataException("The trial mouth is missing required facial controls.");
        var restWorld=AuthoredWorld(rig,rig.Rest);var faceRotation=AuthoredRotation(restWorld[face]);
        var faceInverse=Quaternion.Conjugate(faceRotation);
        Vector3 InFace(Vector3 world)=>Vector3.Transform(world-AuthoredTranslation(restWorld[face]),faceInverse);
        var width=Vector3.Distance(AuthoredTranslation(restWorld[left]),AuthoredTranslation(restWorld[right]));
        if(!float.IsFinite(width)||width is <.005f or >.05f)throw new InvalidDataException("Unexpected trial mouth proportions.");
        void Move(int bone,Vector3 faceDelta)
        {
            var parent=rig.Parents[bone];
            var local=Vector3.Transform(Vector3.Transform(faceDelta,faceRotation),Quaternion.Conjugate(AuthoredRotation(restWorld[parent])));
            local/=AuthoredScale(restWorld[parent]);
            poses[bone][0]+=local.X;poses[bone][1]+=local.Y;poses[bone][2]+=local.Z;
        }
        foreach(var bone in bones)
        {
            var name=rig.Names[bone];if(!IsStudioMouthBone(name))continue;
            var primaryLip=name.Contains("lip",StringComparison.Ordinal)&&!name.Contains("_02",StringComparison.Ordinal);
            var lower=name.StartsWith("j_f_dlip",StringComparison.Ordinal)||name.StartsWith("j_f_dmlip",StringComparison.Ordinal)
                ||name.StartsWith("j_f_dslip",StringComparison.Ordinal)||name=="j_f_hagukidn";
            if(primaryLip||name is "j_f_hagukiup" or "j_f_hagukidn")
            {
                var neutral=InFace(AuthoredTranslation(restWorld[bone]));
                Move(bone,new(0,(lower?-1:1)*profile.Open*width*.5f,primaryLip?neutral.Z*(profile.Width-1):0));
            }
            if(name.Contains("hoho",StringComparison.Ordinal)&&profile.Puff!=0)
            {
                var neutral=InFace(AuthoredTranslation(restWorld[bone]));
                Move(bone,new(profile.Puff*width*.35f,0,MathF.Sign(neutral.Z)*profile.Puff*width));
            }
        }
        if(profile.Tongue>0)
        {
            // Position the tongue relative to this face's lips, not a fixed rig/export coordinate.
            var world=AuthoredWorld(rig,rig.Rest.Select((rest,i)=>AuthoredApply(rest,poses[i])).ToArray());
            var lowerLeft=Array.IndexOf(rig.Names,"j_f_dslip_l");var lowerRight=Array.IndexOf(rig.Names,"j_f_dslip_r");
            var leftCorner=(InFace(AuthoredTranslation(world[left]))+InFace(AuthoredTranslation(world[lowerLeft])))*.5f;
            var rightCorner=(InFace(AuthoredTranslation(world[right]))+InFace(AuthoredTranslation(world[lowerRight])))*.5f;
            var lipSpan=MathF.Abs(rightCorner.Z-leftCorner.Z);
            if(!float.IsFinite(lipSpan)||lipSpan<width*.02f)throw new InvalidDataException("The trial mouth is too narrow for a tongue pose.");
            // Keep a full, rounded tongue with a modest per-pose reduction. Lip control
            // spacing is not a mesh-width measurement and must not determine tongue scale.
            // Narrow only at the root, preserving length and thickness across the chain.
            var tongueSide=Vector3.Transform(Vector3.UnitZ,AuthoredRotation(world[tongue]));
            var faceSide=Vector3.Transform(Vector3.UnitZ,faceRotation);
            if(MathF.Abs(Vector3.Dot(tongueSide,faceSide))<.95f)
                throw new InvalidDataException("The trial tongue has unsupported width axes.");
            if(!float.IsFinite(profile.TongueWidth)||profile.TongueWidth is <.6f or >.9f)
                throw new InvalidDataException("The trial tongue width is outside its supported range.");
            poses[tongue][10]=profile.TongueWidth;
            world=AuthoredWorld(rig,rig.Rest.Select((rest,i)=>AuthoredApply(rest,poses[i])).ToArray());
            var tipPoint=InFace(AuthoredTranslation(world[tip]));
            var upper=Array.IndexOf(rig.Names,"j_f_ulip_01_l");var lower=Array.IndexOf(rig.Names,"j_f_dlip_01_l");
            var lip=(InFace(AuthoredTranslation(world[upper]))+InFace(AuthoredTranslation(world[lower])))*.5f;
            var sideOffset=Math.Clamp(profile.TongueSide*width,-lipSpan*.1f,lipSpan*.1f);
            var target=new Vector3(lip.X+(profile.Tongue-.18f)*width,lip.Y-.04f*width,(leftCorner.Z+rightCorner.Z)*.5f+sideOffset);
            Move(tongue,target-tipPoint);
            var mid=Array.IndexOf(rig.Names,"j_f_bero_02");
            var axis=Vector3.Transform(Vector3.Transform(Vector3.UnitZ,faceRotation),Quaternion.Conjugate(AuthoredRotation(restWorld[rig.Parents[mid]])));
            var curl=Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),profile.TongueCurl*MathF.PI/180);
            var q=Quaternion.Normalize(curl*AuthoredRotation(poses[mid]));
            poses[mid][4]=q.X;poses[mid][5]=q.Y;poses[mid][6]=q.Z;poses[mid][7]=q.W;
        }
        foreach(var bone in bones)
        {
            var p=poses[bone];var scale=AuthoredScale(p);
            if(p.Any(v=>!float.IsFinite(v))||AuthoredTranslation(p).Length()>.08f
                ||scale.X is <.4f or >1.8f||scale.Y is <.4f or >1.8f
                ||scale.Z<.4f||scale.Z>1.8f)
                throw new InvalidDataException("The trial mouth exceeds its facial pose bounds.");
        }
        return WriteAuthoredStatic(template,rig,poses,token);
    }
    private static byte[] WriteAuthoredStatic(byte[] template,YasMotionTransfer.FaceRig rig,float[][] poses,CancellationToken token)
    {
        var container=EditingContainer(template);var binding=container.Objects[container.Bindings.Single()];
        var animationIndex=Convert.ToInt32(binding["animation"])-1;var animation=container.Objects[animationIndex];
        var bones=((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
        using var data=new MemoryStream();var payloads=new List<byte[]>();
        foreach(var bone in bones)
        {
            var p=poses[bone];var identity=p.SequenceEqual(AuthoredIdentity());
            data.Write(identity?new byte[]{0x45,0,0,0}:new byte[]{0x45,7,15,7});
            if(identity){payloads.Add([]);continue;}
            using var payload=new MemoryStream();using var writer=new BinaryWriter(payload);
            writer.Write(p[0]);writer.Write(p[1]);writer.Write(p[2]);
            WriteAuthoredQuaternion(writer,AuthoredRotation(p));
            while(payload.Length%4!=0)writer.Write((byte)0);
            writer.Write(p[8]);writer.Write(p[9]);writer.Write(p[10]);payloads.Add(payload.ToArray());
        }
        foreach(var payload in payloads)data.Write(payload);
        var floatOffset=(int)data.Length;while(data.Length%16!=0)data.WriteByte(0);
        var objects=container.Objects.Select(o=>new Dictionary<string,object?>(o)).ToArray();
        objects[animationIndex]=new(animation){["data"]=data.ToArray(),["blockOffsets"]=new object?[]{0},["floatBlockOffsets"]=new object?[]{floatOffset}};
        var hk=SerializeSummonObjects(container,objects,[],token);var info=InspectDiagnostic(template);
        var result=template[..info.HavokOffset].Concat(hk).Concat(template[info.TimelineOffset..]).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22),info.HavokOffset+hk.Length);
        var decoded=ReadAuthoredStatic(result,rig,token);
        foreach(var bone in bones)
            if(Vector3.Distance(AuthoredTranslation(decoded[bone]),AuthoredTranslation(poses[bone]))>1e-7f
                ||Vector3.Distance(AuthoredScale(decoded[bone]),AuthoredScale(poses[bone]))>1e-7f
                ||MathF.Abs(Quaternion.Dot(AuthoredRotation(decoded[bone]),AuthoredRotation(poses[bone])))<.99999f)
                throw new InvalidDataException("The authored facial pose failed static pose verification.");
        return PrepareSafeAnimation(result,"AuthoredFacialPose",token,rig,repair:false);
    }
    private static bool IsStudioMouthBone(string name)=>IsMouthBone(name)||name.Contains("hoho",StringComparison.Ordinal)||name.Contains("cheek",StringComparison.OrdinalIgnoreCase);
    private static float[] AuthoredIdentity()=>[0,0,0,0,0,0,0,1,1,1,1,0];
    private static Vector3 AuthoredTranslation(float[] p)=>new(p[0],p[1],p[2]);
    private static Quaternion AuthoredRotation(float[] p)=>Quaternion.Normalize(new(p[4],p[5],p[6],p[7]));
    private static Vector3 AuthoredScale(float[] p)=>new(p[8],p[9],p[10]);
    private static float[] AuthoredValues(Vector3 t,Quaternion q,Vector3 s)=>[t.X,t.Y,t.Z,0,q.X,q.Y,q.Z,q.W,s.X,s.Y,s.Z,0];
    private static float[] AuthoredApply(float[] rest,float[] delta)=>AuthoredValues(AuthoredTranslation(rest)+AuthoredTranslation(delta),
        Quaternion.Normalize(AuthoredRotation(rest)*AuthoredRotation(delta)),AuthoredScale(rest)*AuthoredScale(delta));
    private static float[][] AuthoredWorld(YasMotionTransfer.FaceRig rig,float[][] local)
    {
        var world=new float[local.Length][];
        for(var i=0;i<local.Length;i++)
        {
            var parent=rig.Parents[i];if(parent<0){world[i]=local[i];continue;}
            world[i]=AuthoredValues(AuthoredTranslation(world[parent])+Vector3.Transform(AuthoredTranslation(local[i])*AuthoredScale(world[parent]),AuthoredRotation(world[parent])),
                Quaternion.Normalize(AuthoredRotation(world[parent])*AuthoredRotation(local[i])),AuthoredScale(world[parent])*AuthoredScale(local[i]));
        }
        return world;
    }
    private static float[][] ReadAuthoredStatic(byte[] bytes,YasMotionTransfer.FaceRig rig,CancellationToken token)
    {
        var c=EditingContainer(bytes);var binding=c.Objects[c.Bindings.Single()];var animation=c.Objects[Convert.ToInt32(binding["animation"])-1];
        if(Convert.ToInt32(binding["blendHint"])!=1||Convert.ToInt32(animation["numFrames"])!=2||Convert.ToInt32(animation["numBlocks"])!=1)
            throw new InvalidDataException("Trial mouths require static additive facial poses.");
        var bones=((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
        var result=rig.Names.Select(_=>AuthoredIdentity()).ToArray();
        foreach(var bone in bones)
        {
            token.ThrowIfCancellationRequested();
            var part=RewriteSummonSpline(animation,bones,[bone],rig,false,new HashSet<int>(),default,token);
            var bytesTrack=part.Data;var mask=bytesTrack[..4];var at=4;var p=result[bone];
            if((mask[1]&0xf0)!=0||(mask[2]&0xf0)!=0||(mask[3]&0xf0)!=0)
                throw new InvalidDataException("Trial mouth source has animated channels.");
            float Read(){if(at>part.FloatOffsets[0]-4)throw new InvalidDataException("Truncated facial pose");var value=BinaryPrimitives.ReadSingleLittleEndian(bytesTrack.AsSpan(at));at+=4;if(!float.IsFinite(value))throw new InvalidDataException("Invalid facial pose");return value;}
            for(var axis=0;axis<3;axis++)if((mask[1]&(1<<axis))!=0)p[axis]=Read();
            if(mask[2]!=0)
            {
                if(((mask[0]>>2)&15)!=1||at>part.FloatOffsets[0]-5)throw new InvalidDataException("Unsupported trial mouth rotation");
                ulong packed=0;for(var i=0;i<5;i++)packed|=(ulong)bytesTrack[at++]<<(i*8);
                var omitted=(int)((packed>>36)&3);var written=0;var sum=0d;
                for(var axis=0;axis<4;axis++)if(axis!=omitted)
                {var value=(float)(((int)((packed>>(written++*12))&4095)-2047)*Math.Sqrt(2)/4094d);p[axis+4]=value;sum+=(double)value*value;}
                if(sum>1.002)throw new InvalidDataException("Invalid trial mouth quaternion");
                p[omitted+4]=(float)Math.Sqrt(Math.Max(0,1-sum))*(((packed>>38)&1)==0?1:-1);at=(at+3)&~3;
            }
            for(var axis=0;axis<3;axis++)if((mask[3]&(1<<axis))!=0)p[axis+8]=Read();
            if(at!=part.FloatOffsets[0])throw new InvalidDataException("Unexpected trial mouth payload");
        }
        return result;
    }
    private static void WriteAuthoredQuaternion(BinaryWriter writer,Quaternion rotation)
    {
        var q=Quaternion.Normalize(rotation);var values=new[]{q.X,q.Y,q.Z,q.W};
        var omitted=Enumerable.Range(0,4).MaxBy(i=>MathF.Abs(values[i]));
        ulong packed=(ulong)omitted<<36;if(values[omitted]<0)packed|=1UL<<38;
        var written=0;
        for(var i=0;i<4;i++)if(i!=omitted)
        {
            var quantized=(int)Math.Round(values[i]*4094/Math.Sqrt(2))+2047;
            if(quantized is <0 or >4095)throw new InvalidDataException("Trial mouth rotation cannot be encoded");
            packed|=(ulong)quantized<<(written++*12);
        }
        for(var i=0;i<5;i++)writer.Write((byte)(packed>>(i*8)));
    }
}
