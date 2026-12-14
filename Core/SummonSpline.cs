using System.Buffers.Binary;
using System.Numerics;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private sealed record SummonSplineData(byte[] Data, int[] BlockOffsets, int[] FloatOffsets);

    // Affine translation edits preserve quantized coefficients, knots and all
    // quaternion/scale bytes. No resampling or lossy recompression is required.
    private static SummonSplineData RewriteSummonSpline(Dictionary<string, object?> animation, int[] sourceBones,
        int[] outputBones, YasMotionTransfer.FaceRig rig, bool sizing, IReadOnlySet<int> shifted,
        Vector3 offset, CancellationToken token, Action<int, int, byte[], float[]>? inspect = null, float sizeFactor = .5f,
        bool validateQuaternionFloats = false, IReadOnlySet<int>? neutralBones = null, bool additiveNeutral = false)
    {
        int Int(string key) => Convert.ToInt32(animation.GetValueOrDefault(key) ?? -1);
        int[] Array(string key) => (animation.GetValueOrDefault(key) as object?[] ?? []).Select(Convert.ToInt32).ToArray();
        var data = animation.GetValueOrDefault("data") as byte[] ?? throw new InvalidDataException("Missing summon spline data.");
        var blocks = Array("blockOffsets"); var floats = Array("floatBlockOffsets");
        if (Int("type") != 3 || Int("numFrames") is < 2 or > 7201 || Int("numBlocks") != blocks.Length
            || blocks.Length is < 1 or > 128 || floats.Length != blocks.Length || blocks[0] != 0
            || Int("maskAndQuantizationSize") != sourceBones.Length * 4
            || Array("transformOffsets").Length != 0 || Array("floatOffsets").Length != 0
            || blocks.Where((value, i) => value < 0 || value >= data.Length || i > 0 && value <= blocks[i - 1]).Any())
            throw new InvalidDataException("Unsupported summon spline block layout.");
        using var result = new MemoryStream(); var offsets = new List<int>(); var floatOffsets = new List<int>();
        for (var block = 0; block < blocks.Length; block++)
        {
            token.ThrowIfCancellationRequested();
            var start = blocks[block]; var end = block + 1 < blocks.Length ? blocks[block + 1] : data.Length;
            var position = start;
            void Need(int count) { if (count < 0 || position > end - count) throw new InvalidDataException("Truncated summon spline block."); }
            void Align(int alignment) { var count = (alignment - (position - start) % alignment) % alignment; Need(count); position += count; }
            float ReadFloat() { Need(4); var value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(position)); position += 4;
                if (!float.IsFinite(value)) throw new InvalidDataException("Invalid summon spline scalar."); return value; }
            int Curve()
            {
                Need(3); var last = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position)); var degree = data[position + 2]; position += 3;
                var count = last + degree + 2;
                if (degree > 5 || last > 4096 || last < degree) throw new InvalidDataException("Unsupported summon spline curve.");
                Need(count);
                for (var i = 1; i < count; i++) if (data[position + i] < data[position + i - 1]) throw new InvalidDataException("Invalid summon spline knots.");
                position += count; return last + 1;
            }
            var ranges = new float[6];
            byte[] Vector(ref byte mask, int quantization, bool translation, float factor, Vector3 delta)
            {
                if ((mask & 0x88) != 0 || quantization > 1) throw new InvalidDataException("Unsupported summon spline vector encoding.");
                var originalMask = mask;
                var curveStart = position; var dynamic = (mask & 0x70) != 0;
                var count = dynamic ? Curve() : 0;
                var curveEnd = position; Align(4);
                ranges = Enumerable.Repeat(translation ? 0f : 1f, 6).ToArray();
                using var output = new MemoryStream(); using var writer = new BinaryWriter(output);
                output.Write(data.AsSpan(curveStart, curveEnd - curveStart));
                while (output.Length % 4 != 0) writer.Write((byte)0);
                for (var axis = 0; axis < 3; axis++)
                {
                    var add = translation ? (axis == 0 ? delta.X : axis == 1 ? delta.Y : delta.Z) : 0;
                    if ((originalMask & (0x10 << axis)) != 0)
                    {
                        var min = ReadFloat(); var max = ReadFloat();
                        if (max < min) throw new InvalidDataException("Invalid summon spline range.");
                        ranges[axis] = min; ranges[axis + 3] = max;
                        writer.Write(min * factor + add); writer.Write(max * factor + add);
                    }
                    else if ((originalMask & (1 << axis)) != 0)
                    {
                        var scalar = ReadFloat(); ranges[axis] = ranges[axis + 3] = scalar;
                        writer.Write(scalar * factor + add);
                    }
                    else if (add != 0) { mask |= (byte)(1 << axis); writer.Write(add); }
                }
                var bytes = checked(count * System.Numerics.BitOperations.PopCount((uint)((originalMask & 0x70) >> 4)) * (quantization == 0 ? 1 : 2));
                Need(bytes); output.Write(data.AsSpan(position, bytes)); position += bytes; Align(4);
                while (output.Length % 4 != 0) writer.Write((byte)0);
                return output.ToArray();
            }
            Need(sourceBones.Length * 4);
            var masks = new byte[sourceBones.Length][];
            for (var t = 0; t < sourceBones.Length; t++) { masks[t] = data.AsSpan(position, 4).ToArray(); position += 4; }
            var tracks = new List<byte[]>();
            for (var t = 0; t < sourceBones.Length; t++)
            {
                var trackStart = position;
                var mask = masks[t];
                var translation = Vector(ref mask[1], mask[0] & 3, true, sizing ? sizeFactor : 1, shifted.Contains(sourceBones[t]) ? offset : Vector3.Zero);
                inspect?.Invoke(block, t, mask.ToArray(), ranges.ToArray());
                var restStart = position;
                var rotationQuant = (mask[0] >> 2) & 15;
                if (mask[2] != 0)
                {
                    var count = (mask[2] & 0xf0) != 0 ? Curve() : 1;
                    var width = rotationQuant switch { 0 => 4, 1 => 5, 2 => 6, 3 => 16, _ => throw new InvalidDataException("Unsupported summon spline quaternion encoding.") };
                    Align(rotationQuant == 1 ? 1 : rotationQuant == 2 ? 2 : 4);
                    Need(checked(count * width));
                    if (validateQuaternionFloats && rotationQuant == 3)
                        for (var quaternion = 0; quaternion < count; quaternion++)
                        {
                            var lengthSquared = 0f;
                            for (var component = 0; component < 4; component++)
                            {
                                var value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(position + quaternion * 16 + component * 4));
                                if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite spline quaternion.");
                                lengthSquared += value * value;
                            }
                            if (!float.IsFinite(lengthSquared) || MathF.Abs(lengthSquared - 1) > .05f)
                                throw new InvalidDataException("Non-normalised spline quaternion.");
                        }
                    position += count * width; Align(4);
                }
                var scaleMask = mask[3];
                _ = Vector(ref scaleMask, (mask[0] >> 6) & 3, false, 1, Vector3.Zero);
                using var track = new MemoryStream(); track.Write(translation); track.Write(data.AsSpan(restStart, position - restStart));
                tracks.Add(!sizing && !shifted.Contains(sourceBones[t])
                    ? data.AsSpan(trackStart,position-trackStart).ToArray() : track.ToArray());
            }
            if (floats[block] != position - start || data.AsSpan(position, end - position).ToArray().Any(b => b != 0))
                throw new InvalidDataException("Unsupported trailing summon spline data.");
            var outputMasks = new List<byte[]>();
            var outputTracks = new List<byte[]>();
            foreach (var bone in outputBones)
            {
                var sourceTrack = System.Array.IndexOf(sourceBones,bone);
                if (sourceTrack >= 0 && neutralBones?.Contains(bone) != true)
                {
                    outputMasks.Add(masks[sourceTrack]); outputTracks.Add(tracks[sourceTrack]); continue;
                }
                var pose = additiveNeutral ? new float[]{0,0,0,0,0,0,0,1,1,1,1,0} : rig.Rest[bone];
                outputMasks.Add([12, 7, 15, 7]); // static float quaternion; static translation and scale
                outputTracks.Add(Encode(w =>
                {
                    var delta = shifted.Contains(bone) ? offset : Vector3.Zero;
                    for (var c = 0; c < 3; c++) w.Write(pose[c] * (sizing ? sizeFactor : 1) + (c == 0 ? delta.X : c == 1 ? delta.Y : delta.Z));
                    for (var c = 4; c < 8; c++) w.Write(pose[c]);
                    for (var c = 8; c < 11; c++) w.Write(pose[c]);
                }));
            }
            while (result.Length % 16 != 0) result.WriteByte(0);
            offsets.Add(checked((int)result.Length));
            foreach (var mask in outputMasks) result.Write(mask);
            foreach (var track in outputTracks) result.Write(track);
            floatOffsets.Add(checked((int)result.Length - offsets[^1]));
            while (result.Length % 16 != 0) result.WriteByte(0);
        }
        return new(result.ToArray(), offsets.ToArray(), floatOffsets.ToArray());
    }
}
