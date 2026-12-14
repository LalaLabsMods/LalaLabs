using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal sealed record MotionTrack(int Track, int Bone, string? Name, float[] Minimum, float[] Maximum,
        float MaximumRotationDegrees, float[][] RepresentativeTransforms);
    internal sealed record MotionAnalysis(int Motion, int FramesAnalysed, MotionTrack[] Tracks);

    internal static MotionAnalysis AnalyseSamples(int motion, object?[] poses, int[] bones, string[] names, CancellationToken token)
    {
        if (bones.Length == 0 || poses.Length % bones.Length != 0) throw new InvalidDataException("Invalid sampled dimensions.");
        var frames = poses.Length / bones.Length;
        if (frames == 0) throw new InvalidDataException("No animation frames available.");
        var result = new List<MotionTrack>();
        for (var track = 0; track < bones.Length; track++)
        {
            token.ThrowIfCancellationRequested();
            var first = (float[])poses[track]!;
            if (first.Length != 12 || first.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Invalid transform.");
            var min = (float[])first.Clone();
            var max = (float[])first.Clone();
            var angle = 0f;
            var initial = new Quaternion(first[4], first[5], first[6], first[7]);
            for (var frame = 0; frame < frames; frame++)
            {
                if (frame % 64 == 0) token.ThrowIfCancellationRequested();
                var pose = (float[])poses[frame * bones.Length + track]!;
                if (pose.Length != 12 || pose.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Invalid transform.");
                for (var axis = 0; axis < 12; axis++) { min[axis] = Math.Min(min[axis], pose[axis]); max[axis] = Math.Max(max[axis], pose[axis]); }
                var q = new Quaternion(pose[4], pose[5], pose[6], pose[7]);
                if (q.LengthSquared() > .0001f && initial.LengthSquared() > .0001f)
                    angle = Math.Max(angle, 2 * MathF.Acos(Math.Clamp(Math.Abs(Quaternion.Dot(Quaternion.Normalize(initial), Quaternion.Normalize(q))), 0, 1)) * 180 / MathF.PI);
            }
            var samples = Enumerable.Range(0, Math.Min(9, frames)).Select(i => frames == 1 ? 0 : i * (frames - 1) / (Math.Min(9, frames) - 1))
                .Select(frame => (float[])poses[frame * bones.Length + track]!).ToArray();
            result.Add(new(track, bones[track], bones[track] >= 0 && bones[track] < names.Length ? names[bones[track]] : null, min, max, angle, samples));
        }
        return new(motion, frames, result.ToArray());
    }

    internal static MotionAnalysis[] AnalyseUncompressed(byte[] bytes, string[] names, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length < 26) throw new InvalidDataException("Invalid PAP header.");
        var begin = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18));
        var end = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22));
        if (begin < 26 || end < begin || end > bytes.Length) throw new InvalidDataException("Invalid PAP offsets.");
        var objects = new TagReader(bytes.AsSpan(begin, end - begin).ToArray(), skipByteArrays: true, valueLimit: 8_000_000).Read();
        var result = new List<MotionAnalysis>();
        var index = 0;
        foreach (var binding in objects.Where(value => value.GetValueOrDefault("$class") as string == "hkaAnimationBinding"))
        {
            token.ThrowIfCancellationRequested();
            var reference = Convert.ToInt32(binding["animation"]);
            if (reference < 1 || reference > objects.Count) throw new InvalidDataException("Invalid motion reference.");
            var motion = objects[reference - 1];
            if (motion.GetValueOrDefault("$class") as string == "hkaInterleavedUncompressedAnimation")
            {
                var bones = ((object?[])binding["transformTrackToBoneIndices"]!).Select(Convert.ToInt32).ToArray();
                result.Add(AnalyseSamples(index, (object?[])motion["transforms"]!, bones, names, token));
            }
            index++;
        }
        return result.ToArray();
    }
}
