using System.Buffers.Binary;
using System.Text;

namespace LalaLabs;

internal static class VfxParticleScale
{
    private sealed record Node(string Name, int Offset, int Length);
    internal const float MaximumHeight = 2;
    internal sealed record Support(bool Size, bool Position, string? SizeReason, string? PositionReason,
        bool Height = false, string? HeightReason = null);

    internal static Support Inspect(byte[] original)
    {
        try { Validate(original); }
        catch (InvalidDataException) { return new(false, false, "This effect format is not supported yet.", "This effect format is not supported yet."); }
        bool size = false, position = false;
        string? sizeReason = null, positionReason = null;
        try { size = SizeKeys(original).Count > 0 || ModelKeys(original).Count > 0; if (!size) sizeReason = "No supported particle sizes were found."; }
        catch (InvalidDataException) { sizeReason = "This effect's size animation is not supported yet."; }
        try { position = PositionKeys(original).Count > 0; if (!position) positionReason = "No position offsets were found to adjust."; }
        catch (InvalidDataException) { positionReason = "This effect's position animation is not supported yet."; }
        var height = false;
        string? heightReason = null;
        try { height = HeightKeys(original).Count > 0; }
        catch (InvalidDataException ex) { heightReason = ex.Message; }
        return new(size, position, sizeReason, positionReason, height, heightReason);
    }

    internal static byte[] Adjust(byte[] original, bool size, bool position, float sizeFactor = .5f, float positionFactor = .5f,
        float heightOffset = 0)
    {
        if (!float.IsFinite(sizeFactor) || sizeFactor < .1f || sizeFactor > 1.2f
            || !float.IsFinite(positionFactor) || positionFactor < 0 || positionFactor > 1.2f
            || !float.IsFinite(heightOffset) || Math.Abs(heightOffset) > MaximumHeight)
            throw new ArgumentOutOfRangeException(nameof(sizeFactor), "VFX adjustment amounts are outside their supported range.");
        Validate(original);
        var offsets = size ? SizeKeys(original) : new List<int>();
        var useModel = size && offsets.Count == 0;
        var positionOffsets = position ? PositionKeys(original) : new List<int>();
        var heightOffsets = heightOffset != 0 ? HeightKeys(original) : new List<int>();
        var result = (byte[])original.Clone();
        // Effects with implicit particle scale can instead bake their dimensions into a mesh.
        // Use this fallback only when no explicit particle-size keys would also scale it.
        if (useModel)
            foreach (var offset in ModelKeys(original))
            {
                var value = (Half)((float)BinaryPrimitives.ReadHalfLittleEndian(original.AsSpan(offset)) * sizeFactor);
                if (!Half.IsFinite(value)) throw new InvalidDataException("The adjusted VFX model coordinates exceed the supported range.");
                BinaryPrimitives.WriteHalfLittleEndian(result.AsSpan(offset),
                    value);
            }
        foreach (var offset in offsets)
            BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(offset), BinaryPrimitives.ReadSingleLittleEndian(original.AsSpan(offset)) * sizeFactor);
        foreach (var offset in positionOffsets)
            BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(offset), BinaryPrimitives.ReadSingleLittleEndian(original.AsSpan(offset)) * positionFactor);
        // Shift the attachment once, after spread correction. Never shift each
        // emitter/particle as well: inherited transforms would compound it.
        foreach (var offset in heightOffsets)
        {
            var value = BinaryPrimitives.ReadSingleLittleEndian(result.AsSpan(offset)) + heightOffset;
            if (!float.IsFinite(value) || Math.Abs(value) > 10000)
                throw new InvalidDataException("The adjusted VFX height exceeds the supported range.");
            BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(offset), value);
        }
        return result;
    }

    private static List<int> HeightKeys(byte[] original)
    {
        var binders = Nodes(original, 8, original.Length).Where(node => node.Name == "Bind").ToArray();
        if (binders is not [var binder])
            throw new InvalidDataException("Height requires a single supported point attachment.");
        var fields = Children(original, binder);
        var types = fields.Where(node => node.Name == "BnVr").ToArray();
        if (types is not [var type] || type.Length != 4 || BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(type.Offset + 8)) != 0)
            throw new InvalidDataException("This effect's attachment type does not support height adjustment yet.");
        var properties = fields.Where(node => node.Name == "PrpS").ToArray();
        if (properties is not [var property])
            throw new InvalidDataException("No unambiguous starting attachment was found.");
        var positions = Children(original, property).Where(node => node.Name == "Pos").ToArray();
        if (positions is not [var position])
            throw new InvalidDataException("No supported attachment position was found.");
        var axes = Children(original, position);
        var connections = axes.Where(node => node.Name == "ACT").ToArray();
        if (connections.Length > 1 || connections.Any(node => node.Length != 4
            || BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(node.Offset + 8)) != 0))
            throw new InvalidDataException("Linked position axes do not support independent height adjustment yet.");
        var vertical = axes.Where(node => node.Name == "Y").ToArray();
        if (vertical is not [var y])
            throw new InvalidDataException("No independent vertical attachment curve was found.");
        var keys = CurveKeys(original, y);
        if (keys.Count == 0) throw new InvalidDataException("The vertical attachment curve has no editable keys.");
        return keys;
    }

    internal static byte[] HalfSize(byte[] original, bool halveOffsets = false)
    {
        Validate(original);
        if (SizeKeys(original).Count == 0 && ModelKeys(original).Count == 0) throw new InvalidDataException("No supported particle sizes were found in this effect.");
        return Adjust(original, true, halveOffsets);
    }

    private static void Validate(byte[] original)
    {
        if (original.Length is < 8 or > 32 * 1024 * 1024 || !original.AsSpan(0, 4).SequenceEqual("XFVA"u8)
            || BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(4)) != original.Length - 8)
            throw new InvalidDataException("Unsupported VFX document header.");
    }

    private static List<int> SizeKeys(byte[] original)
    {
        var offsets = new List<int>();
        foreach (var particle in Nodes(original, 8, original.Length).Where(node => node.Name == "Ptcl"))
        {
            var scales = Children(original, particle).Where(node => node.Name == "Scl").ToArray();
            if (scales.Length > 1) throw new InvalidDataException("Duplicate particle-size curves.");
            foreach (var scale in scales)
            foreach (var axis in Children(original, scale).Where(node => node.Name is "X" or "Y" or "Z" or "XR" or "YR" or "ZR"))
            {
                // Scale every key so growth/fade animations retain their timing and profile.
                // Emitter scale is deliberately left alone: also halving a parent scale
                // would compound the reduction for particles that inherit it.
                offsets.AddRange(CurveKeys(original, axis));
            }
        }
        return offsets;
    }

    private static List<int> ModelKeys(byte[] original)
    {
        var root = Nodes(original, 8, original.Length);
        var particles = root.Where(node => node.Name == "Ptcl").ToArray();
        var models = root.Where(node => node.Name == "Modl").ToArray();
        // Initially support the unambiguous static-model layout: one model particle,
        // one embedded model, and point emitters. Skinning and model emitters need
        // their own handling rather than silently changing shared emission geometry.
        if (particles.Length != 1 || models.Length != 1) return [];
        bool IntIs(List<Node> fields, string name, int value) => fields.Where(node => node.Name == name).ToArray() is [var field]
            && field.Length == 4 && BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(field.Offset + 8)) == value;
        var particle = Children(original, particles[0]);
        if (!IntIs(particle, "PrVT", 5) || !IntIs(particle, "bSCt", 0)
            || root.Where(node => node.Name == "Emit").Any(node => !IntIs(Children(original, node), "EVT", 0))) return [];
        var data = particle.Where(node => node.Name == "Data").ToArray();
        if (data.Length != 1) return [];
        var indices = Children(original, data[0]).Where(node => node.Name == "MdNo").ToArray();
        if (indices is not [var index] || index.Length != 1 || original[index.Offset + 8] != 0) return [];
        var fields = Children(original, models[0]);
        if (fields.Any(node => node.Name is not ("VDrw" or "VIdx"))) return [];
        var vertices = fields.Where(node => node.Name == "VDrw").ToArray();
        var triangles = fields.Where(node => node.Name == "VIdx").ToArray();
        if (vertices is not [var vertex] || vertex.Length == 0 || vertex.Length % 36 != 0
            || triangles is not [var triangle] || triangle.Length == 0 || triangle.Length % 6 != 0)
            throw new InvalidDataException("Unsupported embedded VFX mesh layout.");
        for (var at = triangle.Offset + 8; at < triangle.Offset + 8 + triangle.Length; at += 2)
            if (BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(at)) >= vertex.Length / 36)
                throw new InvalidDataException("Invalid embedded VFX mesh index.");
        var offsets = new List<int>();
        // VDrw uses 36-byte vertices: half4 position, packed normal/tangent/color,
        // then four half2 UVs. Only XYZ changes; W and all surface data stay intact.
        for (var at = vertex.Offset + 8; at < vertex.Offset + 8 + vertex.Length; at += 36)
        for (var axis = 0; axis < 3; axis++)
        {
            var offset = at + axis * 2;
            var value = (float)BinaryPrimitives.ReadHalfLittleEndian(original.AsSpan(offset));
            if (!float.IsFinite(value) || Math.Abs(value) > 10000)
                throw new InvalidDataException("Invalid embedded VFX mesh position.");
            offsets.Add(offset);
        }
        return offsets;
    }

    private static List<int> PositionKeys(byte[] original)
    {
        var offsets = new List<int>();
        // Scale every local translation in the chain, including the binder's added offset.
        // Keeping an elevated binder offset while shrinking downward emitter offsets raises
        // the entire pattern. The binding target itself (bone/socket selection) stays unchanged.
        var owners = Nodes(original, 8, original.Length).Where(node => node.Name is "Emit" or "Ptcl")
            .Concat(Nodes(original, 8, original.Length).Where(node => node.Name == "Bind")
                .SelectMany(binder => Children(original, binder))
                .Where(node => node.Name is "PrpS" or "Prp1" or "Prp2" or "PrpG"));
        foreach (var owner in owners)
        {
            var positions = Children(original, owner).Where(node => node.Name == "Pos").ToArray();
            if (positions.Length > 1) throw new InvalidDataException("Duplicate VFX position curves.");
            foreach (var position in positions)
            foreach (var axis in Children(original, position).Where(node => node.Name is "X" or "Y" or "Z" or "XR" or "YR" or "ZR"))
            {
                offsets.AddRange(CurveKeys(original, axis));
            }
        }
        // Cylinder-model emitters generate positions throughout a volume, rather than
        // keeping that spread in Pos. Contract its length/radius under Position only.
        foreach (var emitter in Nodes(original, 8, original.Length).Where(node => node.Name == "Emit"))
        {
            var fields = Children(original, emitter);
            var types = fields.Where(node => node.Name == "EVT").ToArray();
            if (types is not [var type] || type.Length != 4
                || BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(type.Offset + 8)) != 4) continue;
            var data = fields.Where(node => node.Name == "Data").ToArray();
            if (data is not [var volume]) throw new InvalidDataException("Unsupported cylinder emitter layout.");
            var dimensions = Children(original, volume).Where(node => node.Name is "Len" or "Rad").ToArray();
            if (dimensions.GroupBy(node => node.Name).Any(group => group.Count() != 1))
                throw new InvalidDataException("Duplicate cylinder emitter dimensions.");
            foreach (var dimension in dimensions) offsets.AddRange(CurveKeys(original, dimension));
        }
        return offsets;
    }

    private static List<int> CurveKeys(byte[] original, Node curve)
    {
        var fields = Children(original, curve);
        var counts = fields.Where(node => node.Name == "KeyC").ToArray();
        var keys = fields.Where(node => node.Name == "Keys").ToArray();
        if (counts is not [var countNode] || countNode.Length != 4 || keys is not [var keyNode])
            throw new InvalidDataException("Unsupported VFX curve layout.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(countNode.Offset + 8));
        if (count is < 0 or > 4096 || keyNode.Length != count * 16)
            throw new InvalidDataException("Invalid VFX curve key count.");
        var offsets = new List<int>();
        for (var index = 0; index < count; index++)
        {
            var key = keyNode.Offset + 8 + index * 16;
            if (BinaryPrimitives.ReadInt16LittleEndian(original.AsSpan(key + 2)) is < 0 or > 2)
                throw new InvalidDataException("Unsupported VFX curve interpolation.");
            for (var component = 4; component <= 12; component += 4)
            {
                var value = BinaryPrimitives.ReadSingleLittleEndian(original.AsSpan(key + component));
                if (!float.IsFinite(value) || component == 12 && Math.Abs(value) > 10000)
                    throw new InvalidDataException("The VFX curve is outside the supported range.");
            }
            // Key layout: short time/type, float in/out weights, float value.
            // Weights, timing, interpolation, pre/post behavior and random mode stay intact.
            offsets.Add(key + 12);
        }
        return offsets;
    }

    private static List<Node> Children(byte[] bytes, Node node) => Nodes(bytes, node.Offset + 8, node.Offset + 8 + node.Length);

    private static List<Node> Nodes(byte[] bytes, int start, int end)
    {
        var nodes = new List<Node>();
        for (var position = start; position < end;)
        {
            if (position > end - 8 || nodes.Count >= 4096) throw new InvalidDataException("Invalid VFX node list.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(position + 4));
            if (size < 0 || size > end - position - 8) throw new InvalidDataException("Invalid VFX node size.");
            var padded = 8 + checked((size + 3) & ~3);
            if (padded > end - position) throw new InvalidDataException("Truncated VFX node padding.");
            var tag = bytes.AsSpan(position, 4).ToArray();
            Array.Reverse(tag);
            nodes.Add(new(Encoding.ASCII.GetString(tag).Trim('\0'), position, size));
            position += padded;
        }
        return nodes;
    }
}
