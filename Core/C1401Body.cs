using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
internal static YasMotionTransfer.BodyReference C1401BodyReference() {throw new InvalidDataException("Unsupported animation.");}internal static bool IsC1401Predictive(DiagnosticPap info) {return false;}internal static bool CanRetargetC1401Predictive(byte[] bytes)
{return false;}internal static CompactElezenClip PrepareC1401Predictive(byte[] original, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}private static bool MatchesC1401AuthoredOffsets(JsonObject evidence)
{return false;}internal static byte[] ReadC1401SamplingSkeleton(CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RetargetC1401Samples(byte[] original, int[] bones, object?[] poses, int frames, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}}
