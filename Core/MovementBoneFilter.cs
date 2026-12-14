using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static bool IsMovementTarget(string key)
    {
        key = ModScanner.Normalize(key);
        return System.Text.RegularExpressions.Regex.IsMatch(key,
            @"^chara/human/c\d{4}/animation/a\d{4}/bt_common/resident/(move_[ab]|walk_loop|run_loop)\.pap$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    internal static byte[] FilterMovementBones(byte[] source, YasMotionTransfer.FaceRig rig,
        IReadOnlySet<string> selected, BoneFilterMode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(mode) || selected.Any(n=>!rig.Names.Contains(n)))
            throw new InvalidDataException("The movement bone filter does not match its receiving skeleton.");
        PrepareSafeAnimation(source,"MovementFilterPreflight",token,rig,repair:false);
        var container = EditingContainer(source);
        if (container.Bindings.Length is <1 or >128)
            throw new InvalidDataException("Movement bone filtering supports at most 128 clips.");
        foreach (var field in new[]{"skeletons","skins","attachments"})
            if (container.Objects[1].GetValueOrDefault(field) is object?[] { Length:>0 })
                throw new InvalidDataException("This movement PAP contains unsupported external references.");
        var objects = container.Objects.Select(o=>new Dictionary<string,object?>(o)).ToList();
        var changed = new HashSet<int>();
        var visitedMotions = new HashSet<int>();
        long transforms = 0;
        foreach (var index in container.Bindings)
        {
            token.ThrowIfCancellationRequested();
            var binding = objects[index];
            var motionIndex = Convert.ToInt32(binding.GetValueOrDefault("animation"))-1;
            if (motionIndex < 0 || motionIndex >= objects.Count || !visitedMotions.Add(motionIndex))
                throw new InvalidDataException("Movement clips share ambiguous animation objects.");
            var motion = objects[motionIndex];
            var blend = Convert.ToInt32(binding.GetValueOrDefault("blendHint"));
            var codec=motion.GetValueOrDefault("$class") as string;
            var spline=codec=="hkaSplineCompressedAnimation";
            // Managed round-trip checks did not establish native playback safety.
            // A real movement edit crashed; keep this path closed until independently
            // validated against the game's decoder, including odd track counts.
            if (spline)
                throw new InvalidDataException("Compressed movement bone filters are temporarily disabled after a playback crash. Reset existing movement filters before testing this animation.");
            if (blend is not (0 or 1) || codec is not ("hkaInterleavedUncompressedAnimation" or "hkaSplineCompressedAnimation"))
                throw new InvalidDataException($"Movement bone filtering does not support {codec} clips yet. Uncompressed and validated spline clips are supported.");
            if (Convert.ToInt32(motion.GetValueOrDefault("numberOfFloatTracks")) != 0
                || motion.GetValueOrDefault("floats") is object?[] { Length:>0 }
                || motion.GetValueOrDefault("annotationTracks") is object?[] { Length:>0 }
                || Convert.ToInt32(motion.GetValueOrDefault("extractedMotion")) != 0
                || binding.GetValueOrDefault("floatTrackToFloatSlotIndices") is object?[] { Length:>0 }
                || binding.GetValueOrDefault("partitionIndices") is object?[] { Length:>0 })
                throw new InvalidDataException("This movement clip contains unsupported float, annotation or extracted-motion data.");
            var tracks = Convert.ToInt32(motion.GetValueOrDefault("numberOfTransformTracks"));
            var map = binding.GetValueOrDefault("transformTrackToBoneIndices") as object?[] ?? [];
            var bones = map.Length == 0 ? Enumerable.Range(0,tracks).ToArray() : map.Select(Convert.ToInt32).ToArray();
            var poses = spline ? [] : motion.GetValueOrDefault("transforms") as object?[]
                ?? throw new InvalidDataException("Movement transforms are missing.");
            if (spline)
            {
                ValidateBodySplineSchema(container.Reader);
                var duration=Convert.ToSingle(motion.GetValueOrDefault("duration"));
                var storedFrames=Convert.ToInt32(motion.GetValueOrDefault("numFrames"));
                var blocks=Convert.ToInt32(motion.GetValueOrDefault("numBlocks"));
                var perBlock=Convert.ToInt32(motion.GetValueOrDefault("maxFramesPerBlock"));
                var frameTime=Convert.ToSingle(motion.GetValueOrDefault("frameDuration"));
                var blockTime=Convert.ToSingle(motion.GetValueOrDefault("blockDuration"));
                var inverse=Convert.ToSingle(motion.GetValueOrDefault("blockInverseDuration"));
                if(!float.IsFinite(duration) || duration<=0 || duration>240 || storedFrames is <2 or >7201
                    || perBlock is <2 or >256 || blocks<1 || blocks>storedFrames || (long)blocks*perBlock<storedFrames
                    || !float.IsFinite(frameTime) || frameTime<=0 || MathF.Abs(frameTime*(storedFrames-1)-duration)>MathF.Max(.002f,duration*.001f)
                    || !float.IsFinite(blockTime) || blockTime<=0 || !float.IsFinite(inverse) || inverse<=0
                    || MathF.Abs(blockTime*inverse-1)>.002f || Convert.ToInt32(motion.GetValueOrDefault("endian"))!=0)
                    throw new InvalidDataException("This movement spline has unsupported frame timing or byte order.");
            }
            if (!spline && tracks == 0 && poses.Length == 0) continue;
            if (tracks < 1 || bones.Length != tracks || bones.Distinct().Count() != tracks
                || bones.Any(b=>b<0 || b>=rig.Names.Length) || !spline && (poses.Length == 0 || poses.Length % tracks != 0))
                throw new InvalidDataException("This movement clip has invalid track bindings or frames.");
            var frames = spline ? Convert.ToInt32(motion.GetValueOrDefault("numFrames")) : poses.Length/tracks;
            if (frames > AnimationEditFrameLimit) throw new InvalidDataException("Movement clip exceeds the frame limit.");
            bool Selected(int bone)=>selected.Contains(rig.Names[bone]);
            var retained = bones.Select((bone,track)=>(bone,track)).Where(p=>mode==BoneFilterMode.HoldNeutral || !Selected(p.bone)).ToList();
            // Ordinary clips hold the rig rest pose; additive clips hold zero
            // contribution. Never inject rest-pose offsets into additive layers.
            if (mode == BoneFilterMode.HoldNeutral && blend==0)
                retained.AddRange(Enumerable.Range(0,rig.Names.Length).Where(b=>Selected(b)&&!bones.Contains(b)).Select(b=>(b,-1)));
            if (retained.Count == 0) throw new InvalidDataException("Keep at least one animated bone in each movement clip.");
            transforms += (long)retained.Count*frames;
            if (transforms > AnimationEditTransformLimit) throw new InvalidDataException("Combined movement transforms exceed the editing limit.");
            if (spline)
            {
                var neutral=mode==BoneFilterMode.HoldNeutral ? bones.Where(Selected).ToHashSet() : new HashSet<int>();
                var rewritten=RewriteSummonSpline(motion,bones,retained.Select(p=>p.bone).ToArray(),rig,false,new HashSet<int>(),default,token,
                    validateQuaternionFloats:true,neutralBones:neutral,additiveNeutral:blend==1);
                if(selected.Count==0)continue;
                motion["data"]=rewritten.Data;
                motion["blockOffsets"]=rewritten.BlockOffsets.Select(v=>(object?)v).ToArray();
                motion["floatBlockOffsets"]=rewritten.FloatOffsets.Select(v=>(object?)v).ToArray();
                motion["maskAndQuantizationSize"]=retained.Count*4;
            }
            else
            {
                if (selected.Count == 0) continue;
                var output = new object?[checked(retained.Count*frames)];
                for(var frame=0;frame<frames;frame++)
                {
                    if ((frame&127)==0) token.ThrowIfCancellationRequested();
                    for(var track=0;track<retained.Count;track++)
                    {
                        var item=retained[track];
                        output[frame*retained.Count+track] = mode==BoneFilterMode.HoldNeutral && Selected(item.bone)
                            ? blend==0 ? rig.Rest[item.bone].ToArray() : new float[]{0,0,0,0,0,0,0,1,1,1,1,0}
                            : poses[frame*tracks+item.track];
                    }
                }
                motion["transforms"]=output;
            }
            binding["transformTrackToBoneIndices"]=retained.Select(p=>(object?)p.bone).ToArray();
            motion["numberOfTransformTracks"]=retained.Count;
            if(spline)_=RewriteSummonSpline(motion,retained.Select(p=>p.bone).ToArray(),retained.Select(p=>p.bone).ToArray(),
                rig,false,new HashSet<int>(),default,token,validateQuaternionFloats:true);
            changed.Add(index); changed.Add(motionIndex);
        }
        if (selected.Count==0) return source;
        var hk=SerializeSummonObjects(container,objects,[],token);
        var result=new byte[checked(container.Havok+hk.Length+source.Length-container.Timeline)];
        source.AsSpan(0,container.Havok).CopyTo(result); hk.CopyTo(result,container.Havok);
        source.AsSpan(container.Timeline).CopyTo(result.AsSpan(container.Havok+hk.Length));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22),container.Havok+hk.Length);
        if (result.Length > AnimationEditByteLimit) throw new InvalidDataException("Filtered movement exceeds the file limit.");
        var verified=EditingContainer(result);
        if (!container.Bindings.SequenceEqual(verified.Bindings) || container.Objects.Count!=verified.Objects.Count
            || !source.AsSpan(0,22).SequenceEqual(result.AsSpan(0,22))
            || !source.AsSpan(26,container.Havok-26).SequenceEqual(result.AsSpan(26,verified.Havok-26))
            || !source.AsSpan(container.Timeline).SequenceEqual(result.AsSpan(verified.Timeline)))
            throw new InvalidDataException("Movement editing changed clip order, PAP metadata or timelines.");
        for(var i=0;i<objects.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            if (!SameSummonValue(objects[i],verified.Objects[i]) || !changed.Contains(i)&&!SameSummonValue(container.Objects[i],verified.Objects[i]))
                throw new InvalidDataException("Movement editing failed object read-back verification.");
        }
        return PrepareSafeAnimation(result,"MovementFilterOutput",token,rig,repair:false);
    }
}
