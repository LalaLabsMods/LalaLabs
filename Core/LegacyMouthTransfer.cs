using System.Numerics;

namespace LalaTrainer.Core;

public static partial class YasMotionTransfer
{
    internal static Dictionary<int,float[][]> TransferLegacyMouth(FaceRig source, FaceRig target,
        object?[] samples, int[] bones, int frames, float opening, float follow, CancellationToken token)
        => TransferLegacyFaceControls(source,target,samples,bones,frames,opening,follow,token,false);

    internal static Dictionary<int,float[][]> TransferLegacyWorry(FaceRig source, FaceRig target,
        object?[] samples, int[] bones, int frames, CancellationToken token)
        => TransferLegacyFaceControls(source,target,samples,bones,frames,1,0,token,true);

    private static Dictionary<int,float[][]> TransferLegacyFaceControls(FaceRig source, FaceRig target,
        object?[] samples, int[] bones, int frames, float opening, float follow, CancellationToken token, bool expression)
    {
        var first = source.Rest.Select(Read).ToArray();
        // A static expression must be measured from the skeleton rest pose;
        // treating its first expressive frame as neutral would erase the face.
        if(!expression) for (var track=0;track<bones.Length;track++) first[bones[track]]=Read((float[])samples[track]!);
        // Skeleton references define the mouth's axes. The authored head pose
        // can include a dance/export rotation even on its first frame; using it
        // here turns jaw opening into a sideways twist on the receiving face.
        var axes = Quaternion.Normalize(Quaternion.Conjugate(Read(target.Rest[0]).R)*Read(source.Rest[0]).R);
        // Work in a stationary head frame: head animation must not be baked into lips.
        first[0]=new(Vector3.Zero,Quaternion.Identity,first[0].S);
        var baseline=World(first,source.Parents);
        var targetLocal=target.Rest.Select(Read).ToArray();
        var neutral=World(targetLocal,target.Parents);
        var sourceHeight=Read(source.Rest[0]).T.Length();
        var targetHeight=targetLocal[0].T.Length();
        var ratio=Math.Clamp(sourceHeight>.00001f && targetHeight>.00001f ? targetHeight/sourceHeight : .5f,.1f,2f);
        var pairs=new (int Source,string[] Targets)[] {
            (1,["j_f_ago"]),(9,["j_f_uslip_l","j_f_dslip_l"]),(10,["j_f_uslip_r","j_f_dslip_r"]),
            (16,["j_f_ulip_01_l","j_f_ulip_01_r"]),(19,["j_f_dlip_01_l","j_f_dlip_01_r"]),
            (20,["j_f_umlip_01_l","j_f_umlip_01_r"]),(21,["j_f_dmlip_01_l","j_f_dmlip_01_r"]) };
        if(expression) pairs=pairs.Concat(new (int Source,string[] Targets)[]{
            (2,["j_f_mabdn_01_l"]),(3,["j_f_mabdn_01_r"]),
            (11,["j_f_mayu_l"]),(12,["j_f_mayu_r"]),
            (14,["j_f_miken_01_l"]),(15,["j_f_miken_01_r"]),
            (17,["j_f_mabup_01_l"]),(18,["j_f_mabup_01_r"]) }).ToArray();
        var anchors=new Dictionary<int,(int Source,Vector3 Point,Qs Neutral)>();
        foreach(var pair in pairs.Where(p=>bones.Contains(p.Source)))
        foreach(var name in pair.Targets)
        {
            var targetBone=Array.IndexOf(target.Names,name);
            if(targetBone<0 || !expression && !PapInspector.IsMouthBone(name)) throw new InvalidDataException("A required facial control is missing.");
            var head=Relative(neutral[0],neutral[targetBone]);
            var sourcePoint=Vector3.Transform(head.T/ratio,Quaternion.Conjugate(axes));
            var anchor=Relative(baseline[pair.Source],new(sourcePoint,Quaternion.Identity,Vector3.One)).T;
            anchors.Add(targetBone,(pair.Source,anchor,head));
        }
        var motion=anchors.Keys.ToDictionary(b=>b,_=>new float[frames][]);
        for(var frame=0;frame<frames;frame++)
        {
            token.ThrowIfCancellationRequested();
            var local=(Qs[])first.Clone();
            for(var track=0;track<bones.Length;track++)
            {
                var bone=bones[track];var pose=Read((float[])samples[frame*bones.Length+track]!);
                // Simplified worry retains facial rotations but discards old
                // face proportions, exporter offsets and authored scale.
                local[bone]=expression ? first[bone] with { R=pose.R } : pose;
            }
            local[0]=first[0];
            var posed=World(local,source.Parents);
            var output=new Qs[target.Names.Length];
            for(var bone=0;bone<output.Length;bone++)
            {
                var current=targetLocal[bone];
                if(anchors.TryGetValue(bone,out var anchor))
                {
                    // Move an actual modern mouth landmark through the old joint's
                    // transform. Rotation around a remote legacy pivot therefore
                    // becomes lip translation, rather than a twist in place.
                    var point=Compose(posed[anchor.Source],new(anchor.Point,Quaternion.Identity,Vector3.One)).T;
                    var headPoint=Vector3.Transform(point,axes)*ratio;
                    var change=Quaternion.Normalize(posed[anchor.Source].R*Quaternion.Conjugate(baseline[anchor.Source].R));
                    var rotated=Quaternion.Normalize(axes*change*Quaternion.Conjugate(axes)*anchor.Neutral.R);
                    var desired=Compose(neutral[0],new(Vector3.Lerp(anchor.Neutral.T,headPoint,opening),
                        Quaternion.Normalize(Quaternion.Slerp(anchor.Neutral.R,rotated,opening)),anchor.Neutral.S));
                    current=Relative(output[target.Parents[bone]],desired) with { S=targetLocal[bone].S };
                    var values=new[]{current.T.X,current.T.Y,current.T.Z,0,current.R.X,current.R.Y,current.R.Z,current.R.W,current.S.X,current.S.Y,current.S.Z,0};
                    if(values.Any(v=>!float.IsFinite(v))) throw new InvalidDataException("Legacy mouth transfer produced invalid motion.");
                    motion[bone][frame]=values;
                }
                output[bone]=target.Parents[bone]<0 ? current : Compose(output[target.Parents[bone]],current);
            }
        }
        if(follow>0) FollowLowerLips(target,targetLocal,neutral,motion,frames,follow);
        return motion;
    }
}
