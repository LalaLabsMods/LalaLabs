using LalaTrainer.Core;

namespace LalaLabs;

// Scoped to one preparation job: source clips repeated across options/genders are
// sampled once, without keeping song-sized buffers alive for the plugin lifetime.
internal sealed class FacePreparationCache
{
    private const long MaximumBytes = 96L * 1024 * 1024;
    private readonly Dictionary<(string Content, string Skeleton, Delegate Sampler),
        (object?[] Poses, int[] Bones, long Cost)> samples = [];
    private readonly Queue<(string Content, string Skeleton, Delegate Sampler)> sampleOrder = new();
    private readonly Dictionary<(string Hash, bool Padding), DiagnosticPap> diagnostics = [];
    private long storedBytes;
    internal void Clear() { samples.Clear(); sampleOrder.Clear(); diagnostics.Clear(); storedBytes = 0; }

    internal DiagnosticPap Inspect(byte[] bytes, bool padding)
    {
        var key = (ModScanner.Hash(bytes), padding);
        if (!diagnostics.TryGetValue(key, out var info))
            diagnostics[key] = info = PapInspector.InspectDiagnostic(bytes, padding ? 8_000_000 : 4_000_000, allowPredictivePadding: padding);
        return info;
    }

    internal (object?[] Poses, int[] Bones) Sample(byte[] bytes, DiagnosticPap info, byte[] skeleton,
        Func<byte[], DiagnosticPap, byte[], CancellationToken, (object?[] Poses, int[] Bones)> sample, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = (ModScanner.Hash(bytes), ModScanner.Hash(skeleton), (Delegate)sample);
        if (samples.TryGetValue(key, out var cached)) return (cached.Poses, cached.Bones);
        var result = sample(bytes, info, skeleton, token);
        var cost = (long)result.Poses.Length * 80 + result.Bones.Length * sizeof(int);
        if (cost <= MaximumBytes)
        {
            while (storedBytes + cost > MaximumBytes && sampleOrder.TryDequeue(out var oldest))
                if (samples.Remove(oldest, out var removed)) storedBytes -= removed.Cost;
            samples[key] = (result.Poses, result.Bones, cost);
            sampleOrder.Enqueue(key);
            storedBytes += cost;
        }
        return result;
    }
}
