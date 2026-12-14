using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static bool IsLegacyMouthClip(byte[] source)
    {
        var info = InspectDiagnostic(source, allowPredictivePadding:true);
        if (info.ModelType != 0 || info.Variant != 0 || info.PapAnimationCount != 1
            || info.Motions.SingleOrDefault() is not { Codec:"hkaPredictiveCompressedAnimation", Blend:0, Duration: >=10 and <=LipSyncDurationLimit }) return false;
        var wrapper = source.ToArray(); wrapper[12] = 3;
        var container = ReadSummonContainer(wrapper);
        if (container.Objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation")
            .GetValueOrDefault("numBones") is not 22) return false;
        var frames = PredictiveSummonFrameCount(wrapper, InspectDiagnostic(wrapper,allowPredictivePadding:true),22);
        return frames <= LipSyncFrameLimit && (long)frames * 80 <= LipSyncTransformLimit;
    }

    internal static byte[] ExtractLegacyMouth(byte[] source)
    {
        if (!IsLegacyMouthClip(source)) throw new InvalidDataException("This lip sync does not use a verified legacy 22-bone layout.");
        var wrapper = source.ToArray(); wrapper[12] = 3;
        return wrapper;
    }

    internal static string[] ResidentLipClips(byte[] bytes)
    {
        var info = InspectDiagnostic(bytes, allowPredictivePadding: true);
        if (info.ModelType != 0 || info.Variant != 0 || info.PapAnimationCount is < 2 or > 128
            || info.Motions.Count != info.PapAnimationCount || info.InfoOffset < 26
            || (long)info.InfoOffset + info.PapAnimationCount * 40 > info.HavokOffset) return [];
        return info.Motions.Where(m => m.Blend == 0 && m.Codec is "hkaPredictiveCompressedAnimation" or "hkaInterleavedUncompressedAnimation"
            && m.Tracks is > 0 and <= 80 && m.Duration is >= 10 and <= LipSyncDurationLimit)
            .Select(m => Encoding.ASCII.GetString(bytes, info.InfoOffset + m.Index * 40, 32).TrimEnd('\0'))
            .Where(name => name.StartsWith("cfxl_", StringComparison.Ordinal) && name.Length < 32
                && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')).Distinct().ToArray();
    }

    internal static string[] ScheduledLipClips(byte[] bytes)
    {
        var start = ExpressionTimelineOffset(bytes);
        return ScheduledLipTimelineClips(bytes[start..]);
    }

    // Inspect schedules without isolating or decoding a main dance motion.
    // Idles can contain several full body clips and still have no lip sync.
    internal static string[] ScheduledBodyLipClips(byte[] bytes)
    {
        var position=ExpressionTimelineOffset(bytes);var result=new HashSet<string>(StringComparer.Ordinal);
        var count=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
        for(var clip=0;clip<count;clip++)
        {
            while(clip>0&&position<bytes.Length&&bytes[position]==0)position++;
            if(position>bytes.Length-12||!bytes.AsSpan(position,4).SequenceEqual("TMLB"u8))
                throw new InvalidDataException("The animation's facial timeline is truncated or invalid.");
            var length=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(position+4));
            if(length<12||length>bytes.Length-position)throw new InvalidDataException("The animation's facial timeline length is invalid.");
            foreach(var motion in ScheduledLipTimelineClips(bytes.AsSpan(position,length).ToArray()))result.Add(motion);
            position+=length;
        }
        return result.ToArray();
    }

    private static string[] ScheduledLipTimelineClips(byte[] timeline)
    {
        if(timeline.Length>=12&&timeline.AsSpan(0,4).SequenceEqual("TMLB"u8)
            &&BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(4))==12
            &&BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8))==0)return [];
        var chunks = ExpressionChunks(timeline);
        var tracks = chunks.Where(c => c.Type == "TMTR" && c.Length == 24).ToArray();
        var active = tracks.SelectMany(c => ExpressionIds(timeline, c.Offset, 12)).ToHashSet();
        return chunks.Where(c => c.Type == "C010" && c.Length == 40
                && (tracks.Length == 0 || active.Contains(BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset + 8)))))
            .Select(c => ExpressionString(timeline, c.Offset, 32)).OfType<string>()
            .Where(s => s.StartsWith("cfxl_", StringComparison.Ordinal)).Distinct().ToArray();
    }

    // An owned single-clip wrapper is sampled instead of loading the mod's entire
    // mixed resident library into Havok. Type 3 is a private decoder wrapper only.
    internal static byte[] ExtractResidentLip(byte[] source, string clip, string library, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ResidentLipClips(source).Contains(clip)) throw new InvalidDataException("No supported resident mouth clip was found.");
        var info = InspectDiagnostic(source, allowPredictivePadding: true);
        var index = Enumerable.Range(0, info.PapAnimationCount).Single(i => Encoding.ASCII.GetString(source, info.InfoOffset + i * 40, 32).TrimEnd('\0') == clip);
        if(info.Motions[index].Codec=="hkaInterleavedUncompressedAnimation")
            return ExtractUncompressedResidentMouth(source,index,clip,library,token);
        var temporary = source.ToArray(); temporary[12] = 3;
        var isolated = IsolateSummonPredictiveClips(temporary, 80, token).Single(c => c.Index == index).Source;
        var isolatedContainer = ReadSummonContainer(isolated);
        if (isolatedContainer.Objects.Single(o => o.GetValueOrDefault("$class") as string == "hkaPredictiveCompressedAnimation")
            .GetValueOrDefault("numBones") is not 22)
            throw new InvalidDataException("This resident mouth clip does not use the supported legacy 22-bone layout.");
        // PAP header indices are local to this new one-animation library.
        BinaryPrimitives.WriteInt16LittleEndian(isolated.AsSpan(60), 0);
        isolated[12] = 0;
        var routed = RouteLipTrack(isolated, library, facial: true, originalMotion: clip);
        routed[12] = 3;
        return routed;
    }

    internal static byte[] RetargetResidentMouth(byte[] isolated, YasMotionTransfer.FaceRig legacy, YasMotionTransfer.FaceRig target,
        string binding, object?[] poses, int[] bones, float opening, float follow, CancellationToken token)
    {
        if (!float.IsFinite(opening) || !float.IsFinite(follow) || opening is < 0 or > 1 || follow is < 0 or > 1)
            throw new InvalidDataException("Mouth tuning values must be between 0% and 100%.");
        var info = InspectDiagnostic(isolated, AnimationEditValueLimit, allowPredictivePadding: true);
        if(bones.Length==0)throw new InvalidDataException("The resident mouth has no bound source bones.");
        var frames = info.Motions.Single().Codec=="hkaInterleavedUncompressedAnimation"
            ? ReadResidentMouthFrames(isolated,legacy,token).Poses.Length/bones.Length
            : PredictiveSummonFrameCount(isolated, info, legacy.Names.Length);
        string[] expected = ["j_kao", "j_ago", "j_f_dmab_l", "j_f_dmab_r", "j_f_eye_l", "j_f_eye_r", "j_f_hana",
            "j_f_hoho_l", "j_f_hoho_r", "j_f_lip_l", "j_f_lip_r", "j_f_mayu_l", "j_f_mayu_r", "j_f_memoto",
            "j_f_miken_l", "j_f_miken_r", "j_f_ulip_a", "j_f_umab_l", "j_f_umab_r", "j_f_dlip_a", "j_f_ulip_b", "j_f_dlip_b"];
        if (!legacy.Names.SequenceEqual(expected) || target.Names.Length != 80 || bones.Distinct().Count() != bones.Length
            || !bones.Order().SequenceEqual(info.Motions.Single().TrackToBone.Select(b => (int)b).Order())
            || poses.Length != (long)frames * bones.Length || frames > LipSyncFrameLimit || (long)frames * 80 > LipSyncTransformLimit)
            throw new InvalidDataException("The legacy mouth samples do not match the supported face layout.");
        var mapped = YasMotionTransfer.TransferLegacyMouth(legacy,target,poses,bones,frames,opening,follow,token);
        if (mapped.Count == 0) throw new InvalidDataException("No supported legacy mouth tracks were found.");
        var human = isolated.ToArray(); human[12] = 0;
        return WriteSampledPap(human, InspectDiagnostic(human, AnimationEditValueLimit, allowPredictivePadding:true), mapped.Keys.Order().ToArray(), mapped, frames,
            LalafellFaceModel(binding), binding, AnimationEditValueLimit);
    }
}
