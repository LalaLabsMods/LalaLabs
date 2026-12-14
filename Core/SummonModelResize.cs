using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

// Deliberately limited to the ordinary single-LOD v6 weapon layout verified with Scathach.
// Unknown geometry is rejected instead of resizing only part of a summon.
internal static class SummonModelResize
{
    internal static byte[] Resize(byte[] original, YasMotionTransfer.FaceRig rig, CancellationToken token = default, float sizeFactor = .5f)
    {
        SummonAdjustmentLimits.Validate(sizeFactor, default);
        var bytes = original.ToArray();
        void Need(int p, int n) { if (p < 0 || n < 0 || p > bytes.Length - n) throw new InvalidDataException("Truncated summon model."); }
        int U16(int p) { Need(p, 2); return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p)); }
        int I32(int p) { Need(p, 4); return BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(p)); }
        void Scale(int p)
        {
            Need(p, 4); var value = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(p));
            if (!float.IsFinite(value)) throw new InvalidDataException("Invalid summon model coordinates.");
            var scaled = value * sizeFactor;
            if (!float.IsFinite(scaled)) throw new InvalidDataException("Invalid summon model coordinates.");
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(p), scaled);
        }
        if (bytes.Length is < 256 or > 64 * 1024 * 1024 || I32(0) != 0x01000006 || bytes[64] != 1 || bytes[66] != 0)
            throw new InvalidDataException("Sizing requires a supported single-LOD v6 summon model.");
        var declarations = U16(12); var stringHeader = checked(68 + declarations * 136);
        if (declarations is < 1 or > 1024) throw new InvalidDataException("Unsupported summon mesh count.");
        var strings = stringHeader + 8; var stringSize = I32(stringHeader + 4); Need(strings, stringSize);
        var header = checked(strings + stringSize); Need(header, 56);
        var meshCount = U16(header + 4); var boneCount = U16(header + 12); var tables = U16(header + 14);
        if (meshCount != declarations || boneCount < 1 || tables < 1 || bytes[header + 22] != 1
            || bytes[header + 26] != 0 || (bytes[header + 27] & 16) != 0 || U16(header + 38) != 0
            || bytes[header + 43] != 0 || U16(header + 48) != 0 || U16(header + 50) != 0 || U16(header + 52) != 0)
            throw new InvalidDataException("This summon model has unsupported auxiliary geometry.");
        var elements = header + 56;
        var lod = checked(elements + U16(header + 24) * 32); Need(lod, 180);
        // Reject secondary mesh categories and LODs rather than silently missing their vertices.
        if (U16(lod) != 0 || U16(lod + 2) != meshCount || U16(lod + 62) != 0 || U16(lod + 122) != 0
            || Enumerable.Range(0, 4).Any(i => U16(lod + 14 + i * 4) != 0))
            throw new InvalidDataException("Sizing does not yet support this summon LOD layout.");
        var meshes = lod + 180; Need(meshes, meshCount * 36);
        var bones = checked(meshes + meshCount * 36 + U16(header + 6) * 4 + U16(header + 8) * 16 + U16(header + 10) * 4);
        Need(bones, boneCount * 4);
        for (var i = 0; i < boneCount; i++)
        {
            var nameOffset = I32(bones + i * 4);
            if (nameOffset < 0 || nameOffset >= stringSize) throw new InvalidDataException("Invalid model bone name.");
            var length = bytes.AsSpan(strings + nameOffset, stringSize - nameOffset).IndexOf((byte)0);
            if (length < 1 || !rig.Names.Contains(Encoding.UTF8.GetString(bytes, strings + nameOffset, length)))
                throw new InvalidDataException("The summon model bones do not match its skeleton.");
        }
        var table = bones + boneCount * 4;
        var tableEnd = checked(table + tables * 4 + U16(header + 44) * 2); Need(table, tableEnd - table);
        for (var i = 0; i < tables; i++)
        {
            var rec = table + i * 4; var start = checked(rec + U16(rec) * 4); var count = U16(rec + 2);
            if (start < table + tables * 4 || start > tableEnd - count * 2 || count < 1)
                throw new InvalidDataException("Invalid summon bone table.");
            for (var j = 0; j < count; j++) if (U16(start + j * 2) >= boneCount) throw new InvalidDataException("Invalid model bone index.");
        }
        var cursor = checked(tableEnd + U16(header + 16) * 16 + U16(header + 18) * 12 + U16(header + 20) * 4);
        var mapSize = I32(cursor); if (mapSize < 0 || mapSize % 2 != 0) throw new InvalidDataException("Invalid summon bone map.");
        cursor = checked(cursor + 4 + mapSize); Need(cursor, 1);
        var bounds = checked(cursor + 1 + bytes[cursor]);
        var vertexStart = I32(16); var vertexSize = I32(40); Need(vertexStart, vertexSize);
        if (bounds + (boneCount + 4) * 32 != vertexStart || I32(lod + 44) != vertexSize || I32(lod + 52) != vertexStart)
            throw new InvalidDataException("The summon vertex and bounds layout is not supported.");
        var changed = new HashSet<int>();
        for (var mesh = 0; mesh < meshCount; mesh++)
        {
            token.ThrowIfCancellationRequested();
            var m = meshes + mesh * 36; var streamCount = bytes[m + 35];
            var tableId = U16(m + 14); if (tableId >= tables) throw new InvalidDataException("Invalid mesh bone table.");
            var positions = new List<int>();
            for (var e = 0; e < 17; e++)
            {
                var v = 68 + mesh * 136 + e * 8; var stream = bytes[v]; if (stream == 255) break;
                if (bytes[v + 3] != 0) continue;
                if (stream >= streamCount || stream >= 3 || bytes[v + 2] != 2 || bytes[v + 4] != 0)
                    throw new InvalidDataException("Sizing requires float3 summon vertex positions.");
                var stride = bytes[m + 32 + stream]; var offset = bytes[v + 1];
                if (stride < offset + 12) throw new InvalidDataException("Invalid summon vertex stride.");
                var start = checked(vertexStart + I32(m + 20 + stream * 4) + offset);
                for (var i = 0; i < U16(m); i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    var p = checked(start + i * stride);
                    if (p < vertexStart || p > vertexStart + vertexSize - 12) throw new InvalidDataException("Invalid summon vertex offset.");
                    positions.Add(p);
                }
            }
            if (positions.Count != U16(m)) throw new InvalidDataException("Ambiguous summon vertex positions.");
            foreach (var p in positions) if (changed.Add(p)) for (var axis = 0; axis < 3; axis++) Scale(p + axis * 4);
        }
        // Resize element attachment offsets and all culling/bone bounds, preserving rotations and homogeneous W.
        for (var i = 0; i < U16(header + 24); i++) for (var axis = 0; axis < 3; axis++) Scale(elements + i * 32 + 8 + axis * 4);
        for (var i = 0; i < (boneCount + 4) * 2; i++) for (var axis = 0; axis < 3; axis++) Scale(bounds + i * 16 + axis * 4);
        Scale(header); token.ThrowIfCancellationRequested();
        return bytes;
    }
}
