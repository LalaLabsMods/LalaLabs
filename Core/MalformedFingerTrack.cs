using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
internal static bool CanRepairMalformedFingerTrack(byte[] bytes, CancellationToken token = default)
{return false;}private static YasPap ReadMalformedFingerPap(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RepairMalformedFingerTrack(byte[] bytes, CancellationToken token = default)
{throw new InvalidDataException("Unsupported animation.");}}
