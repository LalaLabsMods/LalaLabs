using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal const string ReviewedNonFiniteBodyHash = "8845EF8E4DF4F5E45CAEB0706387408C1433303B85600C15ABE73166DFE21472";
internal static byte[] RepairReviewedNonFiniteBody(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static bool CanRepairCollapsedBodyLeaves(byte[] bytes, CancellationToken token)
{return false;}internal static byte[] RepairCollapsedBodyLeaves(byte[] bytes, CancellationToken token)
{throw new InvalidDataException("Unsupported animation.");}internal static byte[] RepairIsolatedNonFiniteBody(byte[] bytes, CancellationToken token, bool collapsedLeaves = false, bool validateOnly = false)
{throw new InvalidDataException("Unsupported animation.");}}
