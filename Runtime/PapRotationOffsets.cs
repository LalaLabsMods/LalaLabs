using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static byte[] ApplyRotationOffsets(byte[] bytes, YasMotionTransfer.FaceRig rig,
        IReadOnlyDictionary<string, Quaternion> offsets, object?[]? sampled = null, int[]? sampledBones = null,
        IReadOnlyDictionary<string,Vector3>? positions = null)
    {
        positions ??= new Dictionary<string,Vector3>();
        if(positions.Count>0)offsets=offsets.Concat(positions.Keys.Where(k=>!offsets.ContainsKey(k)).Select(k=>new KeyValuePair<string,Quaternion>(k,Quaternion.Identity))).ToDictionary();
        if (offsets.Count == 0 || offsets.Any(p => !rig.Names.Contains(p.Key) || !float.IsFinite(p.Value.LengthSquared())
                || Math.Abs(p.Value.LengthSquared() - 1) > .001f))
            throw new InvalidDataException("The captured rotations do not match the animation skeleton.");
        if(positions.Any(p=>!offsets.ContainsKey(p.Key)||!float.IsFinite(p.Value.X)||!float.IsFinite(p.Value.Y)||!float.IsFinite(p.Value.Z)))
            throw new InvalidDataException("The captured positions do not match the animation skeleton.");
        var pap = ReadYasPap(bytes, AnimationEditValueLimit, allowPredictivePadding: sampled is not null);
        var poses = sampled ?? pap.Animation.GetValueOrDefault("transforms") as object?[];
        var bones = sampledBones ?? pap.Indices;
        if (pap.Blend != 0 || poses is null || bones.Length == 0 || poses.Length == 0 || poses.Length % bones.Length != 0
            || bones.Distinct().Count() != bones.Length || bones.Any(b => b < 0)
            || sampled is null && pap.Animation.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
            || Convert.ToInt32(pap.Animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0)
            throw new InvalidDataException("This animation layout cannot currently accept rotation adjustments.");
        var frames = poses.Length / bones.Length;
        var tracks = bones.Select((bone, track) => (bone, track)).Concat(offsets.Keys.Select(name => Array.IndexOf(rig.Names, name))
            .Where(b => !bones.Contains(b)).Select(b => (bone: b, track: -1))).OrderBy(p => p.bone).ToArray();
        if (frames > AnimationEditFrameLimit || (long)tracks.Length * frames > AnimationEditTransformLimit)
            throw new InvalidDataException("This animation exceeds the rotation adjustment size limit.");
        var motion = new Dictionary<int, float[][]>();
        foreach (var (bone, track) in tracks)
        {
            var changed = bone < rig.Names.Length && offsets.TryGetValue(rig.Names[bone], out _);
            var delta = changed ? offsets[rig.Names[bone]] : Quaternion.Identity;
            motion[bone] = Enumerable.Range(0, frames).Select(frame =>
            {
                var source = track < 0 ? rig.Rest[bone] : poses[frame * bones.Length + track] as float[];
                if (source is not { Length: 12 } || source.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Invalid animation transform.");
                var pose = (float[])source.Clone();
                if (changed && delta != Quaternion.Identity && delta != new Quaternion(0,0,0,-1))
                {
                    var q = new Quaternion(pose[4], pose[5], pose[6], pose[7]);
                    if (q.LengthSquared() < .0001f) throw new InvalidDataException("Invalid animation rotation.");
                    q = Quaternion.Normalize(q * delta);
                    pose[4] = q.X; pose[5] = q.Y; pose[6] = q.Z; pose[7] = q.W;
                }
                return pose;
            }).ToArray();
        }
        if(positions.Count>0)
        {
            if(rig.Parents.Length!=rig.Names.Length||rig.Rest.Length!=rig.Names.Length
                ||rig.Parents.Where((p,i)=>p < -1||p>=i).Any())throw new InvalidDataException("Invalid animation hierarchy for position adjustments.");
            var modelRotations=new Quaternion[rig.Names.Length];var modelScales=new Vector3[rig.Names.Length];
            // LivePose adds position in model space. Convert through the animated
            // parent basis on each frame, including any captured parent rotation.
            // Parent position changes propagate normally; do not cancel them on children.
            for(int frame=0;frame<frames;frame++)
            for(int bone=0;bone<rig.Names.Length;bone++)
            {
                var pose=motion.TryGetValue(bone,out var values)?values[frame]:rig.Rest[bone];
                if(pose.Length!=12||pose.Any(v=>!float.IsFinite(v)))throw new InvalidDataException("Invalid animation reference transform.");
                var local=new Quaternion(pose[4],pose[5],pose[6],pose[7]);
                if(!float.IsFinite(local.LengthSquared())||local.LengthSquared()<.0001f)throw new InvalidDataException("Invalid animation parent rotation.");
                local=Quaternion.Normalize(local);var parent=rig.Parents[bone];var scale=new Vector3(pose[8],pose[9],pose[10]);
                modelRotations[bone]=parent<0?local:Quaternion.Normalize(modelRotations[parent]*local);
                modelScales[bone]=parent<0?scale:modelScales[parent]*scale;
                if(!positions.TryGetValue(rig.Names[bone],out var delta))continue;
                if(parent>=0)
                {
                    var parentScale=modelScales[parent];
                    if(!float.IsFinite(parentScale.X)||!float.IsFinite(parentScale.Y)||!float.IsFinite(parentScale.Z)
                        ||Math.Abs(parentScale.X)<.000001f||Math.Abs(parentScale.Y)<.000001f||Math.Abs(parentScale.Z)<.000001f)
                        throw new InvalidDataException("Position changes cannot be applied through a zero-scale parent.");
                    delta=Vector3.Transform(delta,Quaternion.Conjugate(modelRotations[parent]))/parentScale;
                }
                pose[0]+=delta.X;pose[1]+=delta.Y;pose[2]+=delta.Z;
                if(!float.IsFinite(pose[0])||!float.IsFinite(pose[1])||!float.IsFinite(pose[2]))throw new InvalidDataException("Position adjustment exceeds the animation range.");
            }
        }
        return WriteSampledPap(bytes, InspectDiagnostic(bytes, AnimationEditValueLimit, allowPredictivePadding: sampled is not null),
            tracks.Select(p => p.bone).ToArray(), motion, frames, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)), pap.BindingName,
            verificationValueLimit: AnimationEditValueLimit);
    }
}
