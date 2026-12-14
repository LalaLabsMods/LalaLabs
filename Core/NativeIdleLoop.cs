using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private static string? NativeIdleLoopPose(string key) => ModScanner.Normalize(key) switch
    {
        "chara/human/c1101/animation/a0001/bt_common/emote/pose05_loop.pap" or
        "chara/human/c1201/animation/a0001/bt_common/emote/pose05_loop.pap" => "05",
        "chara/human/c1101/animation/a0001/bt_common/emote/pose06_loop.pap" or
        "chara/human/c1201/animation/a0001/bt_common/emote/pose06_loop.pap" => "06",
        _ => null,
    };
    internal static bool IsNativeIdleLoopTarget(string key) => NativeIdleLoopPose(key) is not null;

    // Experimental playback fallback for the report-verified NFLB Pose 5/6 layouts.
    // Keep the decoded Havok bytes intact; borrow only the native playback envelope.
    internal static byte[] UseNativeIdleLoopMetadata(byte[] repaired, byte[] native, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pose = NativeIdleLoopPose(target);
        if (pose is null || native.Length > 8 * 1024 * 1024)
            throw new InvalidDataException("Unsupported native idle-loop target.");
        var source = InspectDiagnostic(repaired, AnimationEditValueLimit);
        if (source is not { DeclaredModel: "C0101", ModelType: 0, Variant: 0, PapAnimationCount: 1 }
            || source.Motions.SingleOrDefault() is not { Codec: "hkaInterleavedUncompressedAnimation", Blend: 0, Tracks: 160 } motion
            || motion.Binding != "c0101_0:mdl:n_root" || motion.TrackToBone.Distinct().Count() != 160
            || motion.TrackToBone.Any(b => b < 0 || b >= 167) || !float.IsFinite(motion.Duration)
            || motion.Duration <= 0 || motion.Duration > 240)
            throw new InvalidDataException("The repaired idle does not match the validated fallback layout.");
        // Header-only validation: do not decode the native game's compression format.
        if (native.Length < 78 || !native.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadInt32LittleEndian(native.AsSpan(4)) != 0x20001
            || BinaryPrimitives.ReadUInt16LittleEndian(native.AsSpan(8)) != 1 || native[12] != 0 || native[13] != 0)
            throw new InvalidDataException("Invalid native idle-loop container.");
        var info = BinaryPrimitives.ReadInt32LittleEndian(native.AsSpan(14));
        var havok = BinaryPrimitives.ReadInt32LittleEndian(native.AsSpan(18));
        var timelineOffset = ExpressionTimelineOffset(native);
        if (info < 26 || info + 40L > havok || havok >= timelineOffset || timelineOffset > native.Length - 12)
            throw new InvalidDataException("Invalid native idle-loop offsets.");
        var nameBytes = native.AsSpan(info, 32);
        var nul = nameBytes.IndexOf((byte)0);
        if (nul < 1 || BinaryPrimitives.ReadInt16LittleEndian(native.AsSpan(info + 32)) != 0)
            throw new InvalidDataException("Invalid native idle-loop animation entry.");
        var name = Encoding.UTF8.GetString(nameBytes[..nul]);
        if (!name.StartsWith($"cbem_pose{pose}_", StringComparison.Ordinal))
            throw new InvalidDataException("Native idle-loop animation name does not match the selected pose.");
        var timeline = native.AsSpan(timelineOffset).ToArray();
        var chunks = ExpressionChunks(timeline);
        if (chunks.Any(c => c.Type is not ("TMDH" or "TMPP" or "TMAL" or "TMAC" or "TMTR" or "C009" or "C010"))
            || chunks.Where(c => c.Type == "C009").ToArray() is not [{ Length: 24 } body]
            || ExpressionString(timeline, body.Offset, 20) != name
            || BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(body.Offset + 10)) != 0)
            throw new InvalidDataException("Unsupported native idle-loop timeline.");
        var frames = checked((int)Math.Round(motion.Duration * 30));
        if (frames < 1 || Math.Abs(frames / 30f - motion.Duration) > .001f)
            throw new InvalidDataException("The repaired idle has unsupported timing.");
        BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(body.Offset + 12), frames);
        using var output = new MemoryStream();
        output.Write(native.AsSpan(0, havok));
        output.Write(repaired.AsSpan(source.HavokOffset, source.TimelineOffset - source.HavokOffset));
        while (output.Length % 4 != timelineOffset % 4) output.WriteByte(0);
        var newTimeline = checked((int)output.Length);
        output.Write(timeline);
        var result = output.ToArray();
        // The motion retains its C0101 mapper binding, independent of the target sex.
        repaired.AsSpan(10, 4).CopyTo(result.AsSpan(10));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22), newTimeline);
        result = RemoveAttachedFacialCues(result);
        token.ThrowIfCancellationRequested();
        var verified = InspectDiagnostic(result, AnimationEditValueLimit);
        if (verified.Motions.Single().MotionHash != motion.MotionHash
            || verified.Motions.Single().Duration != motion.Duration
            || !result.AsSpan(havok, source.TimelineOffset - source.HavokOffset)
                .SequenceEqual(repaired.AsSpan(source.HavokOffset, source.TimelineOffset - source.HavokOffset)))
            throw new InvalidDataException("Native idle-loop fallback changed the repaired motion.");
        return result;
    }
}
