using System.Buffers.Binary;

namespace LalaTrainer.Core;

// Native loader widens/aligned-copies the packed 26-byte disk header into 28 bytes.
// Runtime use is gated by exact parser and caller instruction bytes in PapLoaderProof.json.
public sealed class LoadedPapHeader
{
    public int AnimationCount { get; set; }
    public ushort ModelId { get; set; }
    public string ModelCode => $"C{ModelId:D4}";
    public byte ModelType { get; set; }
    public byte Variant { get; set; }
    public uint PackedModelKey => (uint)(ModelId | ModelType << 16 | Variant << 24);
    public int InfoOffset { get; set; }
    public int HavokOffset { get; set; }
    public int TimelineOffset { get; set; }
    public static LoadedPapHeader Parse(byte[] bytes, int animationCount)
    {
        if (bytes.Length != 28 || !bytes.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 0x20001)
            throw new InvalidDataException("Loaded PAP header signature/version unavailable.");
        var result = new LoadedPapHeader
        {
            AnimationCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8)),
            ModelId = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(12)), ModelType = bytes[14], Variant = bytes[15],
            InfoOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16)),
            HavokOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(20)),
            TimelineOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24)),
        };
        if (result.AnimationCount != animationCount || animationCount < 1 || result.InfoOffset < 26
            || (long)result.InfoOffset + animationCount * 40 > result.HavokOffset || result.HavokOffset > result.TimelineOffset
            || result.TimelineOffset > 1024 * 1024 * 1024)
            throw new InvalidDataException("Loaded PAP header dimensions are inconsistent.");
        return result;
    }
    public bool Matches(DiagnosticPap disk) => disk.DeclaredModel == ModelCode && disk.ModelType == ModelType && disk.Variant == Variant
        && disk.PapAnimationCount == AnimationCount && disk.InfoOffset == InfoOffset && disk.HavokOffset == HavokOffset
        && disk.TimelineOffset == TimelineOffset;
}
