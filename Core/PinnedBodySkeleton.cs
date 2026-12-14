namespace LalaTrainer.Core;

public static partial class PapInspector
{
    // Shared by conversion and diagnostics; never substitute a vanilla base rig
    // for a compressed animation whose approved source reference has extensions.
    internal static byte[] ReadPinnedBodySkeleton(string sourceModel)
    {
        var hash = sourceModel switch
        {
            "C0201" => "5A27E301D4BDB4E338C2DA3AF9E47A6A61350686B44FDD0321D834FADC53D7DF",
            "C0901" => "60CBE501644C59C2161252EA63D1A58778F9E2832B40DB0F729713763AACCEC6",
            "C1001" => "070522EF618CD9AAA20F0A422E0912F730FDE7B8138DE6CAEE83B6DC31086C11",
            "C1501" => "C1EE3A35A463BBEF2B0FF3A3744A00F3D22161E2222CAEB77391939863733367",
            "C1601" => "852972FCEC8AC0F7DADF8E481BA94DB9E0A21F30E4811D0C5F2465A799A85C27",
            _ => throw new InvalidDataException("This source skeleton is unavailable for compressed conversion."),
        };
        using var source = typeof(PapInspector).Assembly.GetManifestResourceStream($"LalaTrainer.IVCS2-{sourceModel.ToLowerInvariant()}.sklb")
            ?? throw new InvalidDataException("The source skeleton reference is unavailable.");
        using var buffer = new MemoryStream(); source.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (ModScanner.Hash(bytes) != hash) throw new InvalidDataException("The source skeleton hash did not match.");
        return bytes;
    }
}
