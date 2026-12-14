using System.Collections.Concurrent;
using System.Diagnostics;
using LalaTrainer.Core;
using LalaTrainer.Runtime;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly ConcurrentDictionary<PapSampling.RigSamplingSession, byte> samplingSessions = new();

    private PapSampling.SampledMotion SamplePersistentRig(byte[] bytes, DiagnosticPap info, byte[] skeleton,
        int frames, YasMotionTransfer.FaceRig rig, CancellationToken token, bool lipSync = false, bool showProgress = false, bool editing = false,
        int[]? retainedBones = null)
    {
        var preflightStarted = Stopwatch.GetTimestamp();
        var input = PapSampling.SamplingInput.Prepare(bytes, skeleton, rig, token, editing);
        bytes = input.Pap; skeleton = input.Skeleton; rig = input.Rig; info = input.Diagnostic;
        var shutdown = lifetime.Token;
        var splineBody = info.Motions.Single().Codec == "hkaSplineCompressedAnimation";
        // Deep compressed validation stays on this worker, never in the
        // framework-thread constructor which owns the native resources.
        if (splineBody && ((!editing && rig.Names.Length != 167) || PapInspector.SplineBodyFrameCount(bytes, info, token,
            editing ? rig.Names.Length : null) != frames))
            throw new InvalidDataException("Spline body preflight did not match the sampling request.");
        log.Debug("LalaLabs sampling worker preflight took {Elapsed:F1} ms", Stopwatch.GetElapsedTime(preflightStarted).TotalMilliseconds);
        var offset = skeleton.AsSpan().IndexOf(new byte[] { 0x1e, 0x0d, 0xb0, 0xca, 0xce, 0xfa, 0x11, 0xd0 });
        var samplingBones = PapInspector.SelectSamplingBones(info.Motions.Single(), retainedBones);
        var poseCount = checked(frames * samplingBones.Length);
        if (lipSync && frames > PapInspector.LipSyncFrameLimit || (long)frames * info.Motions.Single().Tracks > (lipSync ? PapInspector.LipSyncTransformLimit : 2_000_000))
            throw new InvalidDataException("This animation exceeds the sampling size limit.");
        var poses = new object?[poseCount];
        var budget = new SamplingBudget();
        PapSampling.RigSamplingSession? session = null;
        PapSampling.SampledMotion? reference = null;
        var sliceCount = 0;
        double sliceMilliseconds = 0, longestSliceMilliseconds = 0;
        try
        {
            var loaded = framework.RunOnTick(() =>
            {
                token.ThrowIfCancellationRequested();
                var began = Stopwatch.GetTimestamp();
                var created = new PapSampling.RigSamplingSession(input, offset, frames, rig.Names.Length, token, splineBody,
                    editing ? rig : null, rig, samplingBones);
                samplingSessions.TryAdd(created, 0);
                return (Session: created, Elapsed: Stopwatch.GetElapsedTime(began));
            }, cancellationToken: token).GetAwaiter().GetResult();
            session = loaded.Session;
            log.Debug("LalaLabs native sampling load took {Elapsed:F1} ms on the framework thread", loaded.Elapsed.TotalMilliseconds);
            for (var first = 0; first < frames;)
            {
                token.ThrowIfCancellationRequested();
                if (lipSync) ReportSampling(first, frames);
                else if (diagnosticGenerating || showProgress)
                {
                    Volatile.Write(ref samplingProgress, $"Reading animation frames · {(float)first / frames:P0}");
                    Volatile.Write(ref samplingFraction, (float)first / frames);
                }
                var start = first;
                var count = budget.NextCount(frames - start);
                var slice = framework.RunOnTick(() =>
                {
                    var began = Stopwatch.GetTimestamp();
                    var motion = session.Read(start, count, token, poses);
                    return (Motion: motion, Elapsed: Stopwatch.GetElapsedTime(began));
                }, delay: TimeSpan.FromMilliseconds(16), cancellationToken: token)
                    .WaitAsync(TimeSpan.FromSeconds(15), token).GetAwaiter().GetResult();
                budget.Observe(count, slice.Elapsed);
                sliceCount++;
                sliceMilliseconds += slice.Elapsed.TotalMilliseconds;
                longestSliceMilliseconds = Math.Max(longestSliceMilliseconds, slice.Elapsed.TotalMilliseconds);
                var batch = slice.Motion;
                // The session owns and verifies its binding/reference once. Slices
                // write directly into the final buffer and keep the same metadata.
                reference ??= batch;
                first += count;
            }
            if (lipSync) ReportSampling(frames, frames);
            log.Debug("LalaLabs sampled {Frames} frames in {Slices} callbacks: {Total:F1} ms total, {Longest:F1} ms longest callback",
                frames, sliceCount, sliceMilliseconds, longestSliceMilliseconds);
            return reference!;
        }
        finally
        {
            if (session is not null && samplingSessions.ContainsKey(session))
            {
                // Native cleanup still runs on its owner thread. During unload the
                // owner drains the registry; the worker must not wait on that thread.
                var cleanup = framework.RunOnTick(() =>
                {
                    if (samplingSessions.TryRemove(session, out _)) session.Dispose();
                });
                OwnerThreadCleanup.Wait(cleanup, shutdown);
            }
        }
    }

    private void DisposeSamplingSessions()
    {
        void Release()
        {
            foreach (var session in samplingSessions.Keys)
            {
                if (samplingSessions.TryRemove(session, out _)) session.Dispose();
            }
        }
        if (samplingSessions.IsEmpty) return;
        if (framework.IsInFrameworkUpdateThread) Release();
        else framework.RunOnTick(Release).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
    }
}
