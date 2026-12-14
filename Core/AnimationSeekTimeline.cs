using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static string? AnimationSeekTimelineReason(byte[] bytes)
    {
        try
        {
            if (bytes.Length < 66 || BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8)) != 1)
                return "Seeking requires a single animation clip.";
            var info = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
            if (info < 26 || info > bytes.Length - 40 || (long)info + 40 > BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18))) throw new InvalidDataException();
            var offset = ExpressionTimelineOffset(bytes);
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4));
            if (size < 12 || size > bytes.Length - offset) throw new InvalidDataException();
            var timeline = bytes.AsSpan(offset, size).ToArray();
            if (!timeline.AsSpan(0, 4).SequenceEqual("TMLB"u8)) throw new InvalidDataException();
            if (BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) == 0 && timeline.AsSpan(12).IndexOfAnyExcept((byte)0) < 0) return null;
            // Seeking changes the verified body control only. Validate the
            // timeline envelope, but do not require all its events to be body
            // events: faces, effects and sounds keep their independent clocks.
            var count = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8));
            if (count is < 1 or > 4096) throw new InvalidDataException();
            var at = 12;
            for (var index = 0; index < count; index++)
            {
                if (at > size - 8) throw new InvalidDataException();
                var length = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(at + 4));
                if (length < 8 || length > size - at) throw new InvalidDataException();
                at += length;
            }
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or IndexOutOfRangeException)
        { return "This animation's timeline could not be verified for seeking."; }
    }
}
