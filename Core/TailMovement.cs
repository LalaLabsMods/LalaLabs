using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

// Append styles to preserve the numeric values in existing saved reviews.
public enum TailMovementStyle
{
    GentleSway, Wag, SlowSwish, HappyWag, TipFlick, RelaxedFlick, PlayfulSwish, UpDownSway,
    ExcitedSweep, BigHappyWag, PlayfulFigureEight, EagerWag, HighSwish,
}
public enum TailMotionMode { Flexible, WholeTail }
public sealed record TailMovementSettings(TailMovementStyle Style = TailMovementStyle.GentleSway, int Strength = 50, float Speed = 1,
    TailMotionMode Motion = TailMotionMode.Flexible, float Rotation = 0)
{
    public static bool RequiresMembership(TailMovementStyle style)
        => style is not (TailMovementStyle.GentleSway or TailMovementStyle.Wag or TailMovementStyle.SlowSwish);
    public void Validate()
    {
        if (!Enum.IsDefined(Style) || !Enum.IsDefined(Motion) || Strength is < 0 or > 100 || !float.IsFinite(Speed) || Speed is < .25f or > 2
            || !float.IsFinite(Rotation) || Rotation is < -20 or > 75)
            throw new InvalidDataException("Choose a valid tail movement, strength, speed and rotation (-20° to +75°).");
        if (Style == TailMovementStyle.TipFlick && Motion != TailMotionMode.Flexible)
            throw new InvalidDataException("Tip flick needs Flexible motion to move the end of the tail.");
    }
}
public sealed record TailBoneSnapshot(bool Bound, float[][] Rotations);
public sealed record TailMotionSnapshot(string Skeleton, float Duration, int Frames, Dictionary<string, TailBoneSnapshot> Bones);
public sealed record TailMovementConnection(int Option, int Animation);
public sealed class TailMovementState
{
    public TailMovementSettings Settings { get; set; } = new();
    public Dictionary<string, TailMotionSnapshot> Originals { get; set; } = [];
    public Dictionary<string, TailMovementConnection> Connections { get; set; } = [];
}

public static partial class PapInspector
{
    internal static readonly string[] TailBoneNames = ["n_sippo_a", "n_sippo_b", "n_sippo_c", "n_sippo_d", "n_sippo_e"];
    internal static int[] TailBones(YasMotionTransfer.FaceRig rig)
    {
        var bones = TailBoneNames.Select(n => Array.IndexOf(rig.Names, n)).ToArray();
        if (bones.Any(b => b < 0) || TailBoneNames.Any(n => rig.Names.Count(x => x == n) != 1)
            || bones.Skip(1).Where((b, i) => rig.Parents[b] != bones[i]).Any())
            throw new InvalidDataException("This animation's skeleton does not contain a supported tail chain.");
        return bones;
    }
    private static string TailSkeleton(YasMotionTransfer.FaceRig rig)
        => ModScanner.Hash(System.Text.Encoding.UTF8.GetBytes(string.Join('|', rig.Names.Zip(rig.Parents, (n, p) => $"{n}:{p}"))));

    internal static TailMotionSnapshot CaptureTailMotion(byte[] bytes, YasMotionTransfer.FaceRig rig,
        object?[]? samples = null, int[]? sampledBones = null)
    {
        var (poses, bones, frames, duration) = TailFrames(bytes, samples, sampledBones);
        var tail = TailBones(rig); var saved = new Dictionary<string, TailBoneSnapshot>();
        foreach (var bone in tail)
        {
            var track = Array.IndexOf(bones, bone);
            var rotations = Enumerable.Range(0, track < 0 ? 1 : frames).Select(f =>
            {
                var pose = track < 0 ? rig.Rest[bone] : (float[])poses[f * bones.Length + track]!;
                ValidateTailPose(pose);
                return pose[4..8];
            }).ToArray();
            saved[rig.Names[bone]] = new(track >= 0, rotations);
        }
        return new(TailSkeleton(rig), duration, frames, saved);
    }

    private static (object?[] Poses, int[] Bones, int Frames, float Duration) TailFrames(byte[] bytes, object?[]? samples, int[]? sampledBones)
    {
        var pap = ReadYasPap(bytes, AnimationEditValueLimit, allowPredictivePadding: samples is not null);
        var poses = samples ?? pap.Animation.GetValueOrDefault("transforms") as object?[];
        var bones = sampledBones ?? pap.Indices;
        var duration = Convert.ToSingle(pap.Animation["duration"]);
        if (pap.Blend != 0 || poses is null || bones.Length == 0 || poses.Length % bones.Length != 0
            || poses.Length / bones.Length is < 2 or > AnimationEditFrameLimit || poses.Length > AnimationEditTransformLimit
            || bones.Distinct().Count() != bones.Length || bones.Any(b => b < 0)
            || !float.IsFinite(duration) || duration <= 0 || duration > 600
            || samples is null && pap.Animation["$class"] as string != "hkaInterleavedUncompressedAnimation"
            || Convert.ToInt32(pap.Animation.GetValueOrDefault("numberOfFloatTracks") ?? 0) != 0)
            throw new InvalidDataException("This animation layout cannot safely receive tail movement yet.");
        return (poses, bones, poses.Length / bones.Length, duration);
    }
    private static void ValidateTailPose(float[] pose)
    {
        if (pose.Length != 12 || pose.Any(v => !float.IsFinite(v))
            || new Quaternion(pose[4], pose[5], pose[6], pose[7]).LengthSquared() is < .99f or > 1.01f)
            throw new InvalidDataException("The animation contains an invalid tail transform.");
    }
    private static Quaternion TailQuaternion(float[] q)
    {
        if (q.Length != 4 || q.Any(v => !float.IsFinite(v))) throw new InvalidDataException("The original tail rotations are invalid.");
        var result = new Quaternion(q[0], q[1], q[2], q[3]);
        if (result.LengthSquared() is < .99f or > 1.01f) throw new InvalidDataException("The original tail rotations are invalid.");
        return Quaternion.Normalize(result);
    }

    // Only rotations in the verified five-bone tail chain are replaced. Missing
    // tail tracks can be added and are removed again by tail-only restoration.
    internal static byte[] ApplyTailMovement(byte[] bytes, YasMotionTransfer.FaceRig rig, TailMotionSnapshot original,
        TailMovementSettings? settings, bool looping, float cycleDuration = 0, bool startup = false,
        TailMotionSnapshot? loopOriginal = null, object?[]? samples = null, int[]? sampledBones = null,
        CancellationToken token = default)
    {
        settings?.Validate(); token.ThrowIfCancellationRequested();
        var (poses, bones, frames, duration) = TailFrames(bytes, samples, sampledBones);
        // Still poses can contain only two keys. Keep their interpolation while
        // supplying enough frames for the added tail to move between those keys.
        if (settings is not null && (frames - 1) / duration < 15)
        {
            var count = (int)Math.Ceiling(duration * 30) + 1;
            if (count > AnimationEditFrameLimit || (long)count * (bones.Length + 5) > AnimationEditTransformLimit)
                throw new InvalidDataException("This sparse animation exceeds the tail editing size limit.");
            var dense = new object?[count * bones.Length];
            for (var f = 0; f < count; f++)
            {
                if ((f & 63) == 0) token.ThrowIfCancellationRequested();
                var at = f * (frames - 1d) / (count - 1); var a = (int)at; var b = Math.Min(a + 1, frames - 1); var t = (float)(at - a);
                for (var track = 0; track < bones.Length; track++)
                {
                    var x = (float[])poses[a * bones.Length + track]!; var y = (float[])poses[b * bones.Length + track]!;
                    ValidateTailPose(x); ValidateTailPose(y);
                    var pose = x.Zip(y, (u, v) => u + (v - u) * t).ToArray();
                    var q = Quaternion.Slerp(new(x[4], x[5], x[6], x[7]), new(y[4], y[5], y[6], y[7]), t);
                    pose[4] = q.X; pose[5] = q.Y; pose[6] = q.Z; pose[7] = q.W;
                    dense[f * bones.Length + track] = pose;
                }
            }
            poses = dense; frames = count;
        }
        var tail = TailBones(rig);
        if (original.Skeleton != TailSkeleton(rig) || Math.Abs(original.Duration - duration) > .001
            || original.Frames is < 2 or > AnimationEditFrameLimit || !original.Bones.Keys.ToHashSet().SetEquals(TailBoneNames)
            || original.Bones.Values.Any(b => b.Rotations.Length != (b.Bound ? original.Frames : 1)))
            throw new InvalidDataException("The original tail no longer matches this animation. Restore the animation before adjusting its tail.");
        if (loopOriginal is not null && (loopOriginal.Skeleton != original.Skeleton || !loopOriginal.Bones.Keys.ToHashSet().SetEquals(TailBoneNames)))
            throw new InvalidDataException("The startup and loop use different tail skeletons.");
        var outputBones = bones.Where(b => settings is not null || !tail.Contains(b) || original.Bones[rig.Names[b]].Bound)
            .Concat(tail.Where(b => settings is not null || original.Bones[rig.Names[b]].Bound)).Distinct().Order().ToArray();
        if (outputBones.Length == 0 || (long)outputBones.Length * frames > AnimationEditTransformLimit) throw new InvalidDataException("This animation exceeds the tail editing size limit or would have no tracks.");
        var motion = new Dictionary<int, float[][]>();
        var period = settings?.Style switch
        {
            TailMovementStyle.Wag => 1.4, TailMovementStyle.SlowSwish => 5.5,
            TailMovementStyle.HappyWag => 1, TailMovementStyle.TipFlick => 3.2,
            TailMovementStyle.RelaxedFlick => 5, TailMovementStyle.PlayfulSwish => 3,
            TailMovementStyle.UpDownSway => 4.2,
            TailMovementStyle.ExcitedSweep => 1.8, TailMovementStyle.BigHappyWag => 1.25,
            TailMovementStyle.PlayfulFigureEight => 3.6, TailMovementStyle.EagerWag => 4,
            TailMovementStyle.HighSwish => 3.8, _ => 3.5,
        };
        var span = cycleDuration > 0 ? cycleDuration : duration;
        if (!float.IsFinite(span) || span <= 0 || span > 600) throw new InvalidDataException("Invalid connected animation duration.");
        var cycles = Math.Max(1, Math.Round(span / period * (settings?.Speed ?? 1)));
        var omega = looping || startup ? Math.Tau * cycles / span : Math.Tau * (settings?.Speed ?? 1) / period;
        double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        foreach (var bone in outputBones)
        {
            var track = Array.IndexOf(bones, bone); var segment = Array.IndexOf(tail, bone);
            motion[bone] = new float[frames][];
            for (var frame = 0; frame < frames; frame++)
            {
                if ((frame & 63) == 0) token.ThrowIfCancellationRequested();
                var pose = (float[])(track < 0 ? rig.Rest[bone] : (float[])poses[frame * bones.Length + track]!).Clone();
                ValidateTailPose(pose);
                if (segment >= 0)
                {
                    var saved = original.Bones[rig.Names[bone]]; var time = duration * frame / (frames - 1d);
                    if (looping && frame == frames - 1) time = 0; // identical rotations at the loop seam, including float rounding
                    var sourceFrame = frame * (saved.Rotations.Length - 1d) / (frames - 1);
                    var first = (int)sourceFrame; var last = Math.Min(first + 1, saved.Rotations.Length - 1);
                    var authored = Quaternion.Slerp(TailQuaternion(saved.Rotations[first]), TailQuaternion(saved.Rotations[last]), (float)(sourceFrame - first));
                    var q = settings is null || startup ? authored : TailQuaternion(saved.Rotations[0]);
                    if (settings is not null)
                    {
                        if (startup && loopOriginal is not null)
                            q = Quaternion.Slerp(q, TailQuaternion(loopOriginal.Bones[rig.Names[bone]].Rotations[0]), (float)Smooth((time - duration + .35) / .35));
                        var fade = startup ? Smooth(time / Math.Min(.7, duration * .3))
                            : looping ? 1 : Smooth(time / Math.Min(.4, duration * .25)) * Smooth((duration - time) / Math.Min(.4, duration * .25));
                        if (!startup && !looping) q = Quaternion.Slerp(authored, q, (float)fade);
                        // Pivot the entire chain at its attachment. Child-local rotations,
                        // translations and scales stay intact; ease with finite/startup clips.
                        if (segment == 0 && settings.Rotation != 0)
                            q = Quaternion.Normalize(q * Quaternion.CreateFromAxisAngle(Vector3.UnitZ,
                                settings.Rotation * MathF.PI / 180 * (float)fade));
                        var phase = omega * (startup ? time - duration : time) - segment * .28;
                        double Pulse(double p, double start, double length)
                        {
                            var unit = p / Math.Tau; unit -= Math.Floor(unit);
                            var t = (unit - start) / length;
                            return t is <= 0 or >= 1 ? 0 : Math.Pow(Math.Sin(Math.Tau * t), 3);
                        }
                        double Burst(double p)
                        {
                            var unit = p / Math.Tau; unit -= Math.Floor(unit);
                            var t = (unit - .08) / .68;
                            return t is <= 0 or >= 1 ? 0 : Math.Pow(Math.Sin(Math.PI * t), 2) * Math.Sin(4 * Math.Tau * t);
                        }
                        var wave = settings.Style switch
                        {
                            TailMovementStyle.SlowSwish => Math.Sin(phase) * .85 + Math.Sin(2 * phase) * .15,
                            TailMovementStyle.HappyWag => Math.Sin(phase) + .12 * Math.Sin(3 * phase),
                            TailMovementStyle.TipFlick => Pulse(phase, .22, .36),
                            TailMovementStyle.RelaxedFlick => Pulse(phase, .12, .56),
                            // A periodic phase warp gives the outgoing/returning
                            // sweeps different speeds without a loop discontinuity.
                            TailMovementStyle.PlayfulSwish => Math.Sin(phase + .55 * Math.Sin(phase)),
                            TailMovementStyle.BigHappyWag => Math.Sin(phase) + .1 * Math.Sin(3 * phase),
                            TailMovementStyle.EagerWag => Burst(phase),
                            _ => Math.Sin(phase),
                        };
                        var shortLoop = looping || startup ? Math.Min(1, span / period * settings.Speed) : 1;
                        var amplitude = segment == 0 ? 18 : 9 - segment * .7;
                        if (settings.Style == TailMovementStyle.HappyWag) amplitude *= 1.15;
                        if (settings.Style == TailMovementStyle.PlayfulSwish) amplitude *= 1.2;
                        if (settings.Style == TailMovementStyle.TipFlick) amplitude = segment < 2 ? 0 : (segment - 1) * 9;
                        // Broad styles swing mainly from the base; smaller tip
                        // bends avoid folding a long flexible tail into itself.
                        if (settings.Style is TailMovementStyle.ExcitedSweep or TailMovementStyle.BigHappyWag
                            or TailMovementStyle.PlayfulFigureEight or TailMovementStyle.EagerWag or TailMovementStyle.HighSwish)
                            amplitude = segment == 0 ? settings.Style == TailMovementStyle.BigHappyWag ? 38 : 32 : 5 - segment * .65;
                        if (settings.Motion == TailMotionMode.WholeTail && segment > 0) amplitude = 0;
                        var gain = Math.PI / 180 * settings.Strength / 50d * fade * shortLoop;
                        var angle = wave * amplitude * gain;
                        var axis = settings.Style == TailMovementStyle.UpDownSway ? Vector3.UnitZ : Vector3.UnitY;
                        var delta = Quaternion.CreateFromAxisAngle(axis, (float)angle);
                        if (settings.Style == TailMovementStyle.HappyWag)
                            delta *= Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(Math.Sin(2 * phase) * amplitude * .18 * gain));
                        var vertical = settings.Style switch
                        {
                            TailMovementStyle.ExcitedSweep => .18 + .16 * Math.Cos(2 * phase),
                            TailMovementStyle.BigHappyWag => .22 * Math.Sin(2 * phase),
                            TailMovementStyle.PlayfulFigureEight => .55 * Math.Sin(2 * phase),
                            TailMovementStyle.HighSwish => .45,
                            _ => 0,
                        };
                        if (vertical != 0)
                            delta *= Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(vertical * amplitude * gain));
                        q = Quaternion.Normalize(q * delta);
                    }
                    pose[4] = q.X; pose[5] = q.Y; pose[6] = q.Z; pose[7] = q.W;
                }
                motion[bone][frame] = pose;
            }
        }
        return WriteSampledPap(bytes, InspectDiagnostic(bytes, AnimationEditValueLimit, allowPredictivePadding: samples is not null),
            outputBones, motion, frames, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10)),
            InspectDiagnostic(bytes, AnimationEditValueLimit, allowPredictivePadding: samples is not null).Motions.Single().Binding,
            verificationValueLimit: AnimationEditValueLimit);
    }
}
