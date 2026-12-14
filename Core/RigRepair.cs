using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
public static PapFinding InspectRigRepair(byte[] bytes)
{throw new InvalidDataException("Unsupported animation.");}private sealed record Replacement(ByteSpan Span, byte[] Data);
    private static byte[] Encode(Action<BinaryWriter> action)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        action(writer); return stream.ToArray();
    }
    private static void WriteTagInt(BinaryWriter writer, int n)
    {
        var raw = (uint)(Math.Abs((long)n) * 2 + (n < 0 ? 1 : 0));
        do { var part = (byte)(raw & 127); raw >>= 7; writer.Write((byte)(part | (raw > 0 ? 128 : 0))); } while (raw > 0);
    }
public static byte[] RepairRig(byte[] original, bool preserveBinding = false, bool remapYas = false, bool correctWaist = false, bool orderTracks = false)
{throw new InvalidDataException("Unsupported animation.");}internal static bool SupportsTrackSorting(byte[] original)
{return false;}internal static bool MatchesSparseYasLayout(string model, string binding, IEnumerable<int> indices) {return false;}private static YasPap ReadSortablePap(byte[] original, bool stripSparseYas = false, bool retargetLargeRace = false)
{throw new InvalidDataException("Unsupported animation.");}public static byte[] SortTracks(byte[] original)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] StripAndSortSparseYas(byte[] original)
{throw new InvalidDataException("Unsupported animation.");}internal static bool MatchesRetargetBodyLayout(string model, string binding, IEnumerable<int> indices) {return false;}internal static byte[] RetargetBodyToMidlander(byte[] original, string sourceModel, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}private static byte[] RebuildRig(byte[] original, PapFinding finding, YasPap pap, int[] kept,
        Dictionary<int, float[][]>? replacements = null)
{throw new InvalidDataException("Unsupported animation.");}private static void VerifyRigRepair(byte[] original, byte[] result, PapFinding finding, int[] kept, Dictionary<int, float[][]>? replacements = null)
{throw new InvalidDataException("Unsupported animation.");}}
