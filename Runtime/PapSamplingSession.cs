using System.Runtime.InteropServices;
using FFXIVClientStructs.Havok.Animation;
using FFXIVClientStructs.Havok.Common.Serialize.Resource;
using FFXIVClientStructs.Havok.Common.Serialize.Util;
using LalaTrainer.Core;

namespace LalaTrainer.Runtime;

internal static unsafe partial class PapSampling
{
    // Own the validated buffers across the worker -> framework handoff. Callers
    // cannot construct an approval for different bytes or mutate the source later.
    internal sealed class SamplingInput
    {
        internal byte[] Pap { get; }
        internal byte[] Skeleton { get; }
        internal YasMotionTransfer.FaceRig Rig { get; }
        internal DiagnosticPap Diagnostic { get; }
        private SamplingInput(byte[] pap, byte[] skeleton, YasMotionTransfer.FaceRig rig, DiagnosticPap diagnostic)
        { Pap = pap; Skeleton = skeleton; Rig = rig; Diagnostic = diagnostic; }

        internal static SamplingInput Prepare(byte[] pap, byte[] skeleton, YasMotionTransfer.FaceRig rig,
            CancellationToken token, bool editing)
        {
            token.ThrowIfCancellationRequested();
            var ownedPap = pap.ToArray();
            var ownedSkeleton = skeleton.ToArray();
            var ownedRig = new YasMotionTransfer.FaceRig(rig.Hash, rig.Names.ToArray(), rig.Parents.ToArray(),
                rig.Rest.Select(p => p.ToArray()).ToArray());
            if (!editing)
            {
                var primary = PapInspector.ReadSamplingSafetyRig(ownedSkeleton);
                if (!primary.Names.SequenceEqual(ownedRig.Names) || !primary.Parents.SequenceEqual(ownedRig.Parents)
                    || !primary.Rest.SelectMany(p => p).SequenceEqual(ownedRig.Rest.SelectMany(p => p)))
                    throw new AnimationSafetyException("SamplingRigMismatch", "The selected sampling rig does not match the skeleton's primary rig.");
            }
            ownedPap = PapInspector.PrepareSafeAnimation(ownedPap, "BeforeNativeSampling", token, ownedRig);
            var diagnostic = PapInspector.InspectDiagnostic(ownedPap, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
            return new(ownedPap, ownedSkeleton, ownedRig, diagnostic);
        }
    }
    // Created, sampled and released on the framework thread. The backing buffers
    // remain pinned until Havok releases both resources; no native pointer escapes.
    internal sealed class RigSamplingSession : IDisposable
    {
        private readonly int owner = Environment.CurrentManagedThreadId;
        private GCHandle papPin, skeletonPin;
        private hkResource* papResource;
        private hkResource* skeletonResource;
        private hkaAnimationContainer* animations;
        private hkaAnimationContainer* skeletons;
        private readonly DiagnosticPap info;
        private readonly int frames, boneCount;
        private readonly int skeletonIndex;
        private readonly bool editing;
        private FrameSampler? sampler;
        private bool disposed;

        internal RigSamplingSession(SamplingInput input, int skeletonOffset,
            int frameCount, int count, CancellationToken token, bool splineBodyApproved = false, YasMotionTransfer.FaceRig? editingRig = null,
            YasMotionTransfer.FaceRig? safetyRig = null, int[]? retainedBones = null)
        {
            var pap = input.Pap; var skeleton = input.Skeleton;
            info = input.Diagnostic; frames = frameCount; boneCount = count; editing = editingRig is not null;
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(safetyRig, input.Rig) || editingRig is not null && !ReferenceEquals(editingRig, input.Rig)
                || count != input.Rig.Names.Length)
                throw new AnimationSafetyException("SamplingRigMismatch", "The sampling request does not match its validated input.");
            AnimationSafetyLog.Add(new("NativeLoadGuard", "Passed", "VerifiedSamplingInput",
                "Loading the owned animation and skeleton validated on the worker.", info.FileHash, AvailableBones: count));
            if (info.Motions.SingleOrDefault()?.Codec == "hkaSplineCompressedAnimation"
                && ((!editing && count != 167) || !splineBodyApproved))
                throw new InvalidDataException("The spline body sampling dimensions did not match preflight.");
            if (count is < 2 or > 512 || frames < 2 || skeletonOffset < 16 || skeletonOffset >= skeleton.Length - 8
                || info.HavokOffset < 26 || info.TimelineOffset <= info.HavokOffset || info.TimelineOffset > pap.Length)
                throw new InvalidDataException("Invalid persistent sampling dimensions.");
            try
            {
                var registry = hkBuiltinTypeRegistry.Instance();
                if (registry == null) throw new InvalidOperationException("The game Havok registry is unavailable.");
                var options = new hkSerializeUtil.LoadOptions
                { TypeInfoRegistry = registry->GetTypeInfoRegistry(), ClassNameRegistry = registry->GetClassNameRegistry() };
                if (options.TypeInfoRegistry == null || options.ClassNameRegistry == null)
                    throw new InvalidOperationException("The game Havok registries are unavailable.");
                papPin = GCHandle.Alloc(pap, GCHandleType.Pinned);
                skeletonPin = GCHandle.Alloc(skeleton, GCHandleType.Pinned);
                papResource = hkSerializeUtil.LoadFromBuffer((byte*)papPin.AddrOfPinnedObject() + info.HavokOffset,
                    info.TimelineOffset - info.HavokOffset, null, &options);
                if (papResource == null) throw new InvalidDataException("Havok could not load the animation.");
                skeletonResource = hkSerializeUtil.LoadFromBuffer((byte*)skeletonPin.AddrOfPinnedObject() + skeletonOffset,
                    skeleton.Length - skeletonOffset, null, &options);
                if (skeletonResource == null) throw new InvalidDataException("Havok could not load the reference skeleton.");
                animations = Container(papResource, options);
                skeletons = Container(skeletonResource, options);
                if (animations->Bindings.Length != 1 || skeletons->Skeletons.Length < 1
                    || !editing && boneCount != 167 && skeletons->Skeletons.Length != 1)
                    throw new InvalidDataException("Unexpected persistent sampling container dimensions.");
                if (editingRig is not null)
                {
                    var matches = new List<int>();
                    for (var index = 0; index < skeletons->Skeletons.Length; index++)
                    {
                        var rig = skeletons->Skeletons[index].ptr;
                        if (rig == null || rig->Bones.Length != count || rig->ParentIndices.Length != count || rig->ReferencePose.Length != count) continue;
                        var match = true;
                        for (var bone = 0; bone < count && match; bone++)
                            match = rig->Bones[bone].Name.String == editingRig.Names[bone]
                                && rig->ParentIndices[bone] == editingRig.Parents[bone]
                                && Transform(rig->ReferencePose[bone]).SequenceEqual(editingRig.Rest[bone]);
                        if (match) matches.Add(index);
                    }
                    if (matches.Count == 0) throw new InvalidDataException("The loaded skeleton does not match the verified editing rig.");
                    // Identical auxiliary copies are equivalent; never substitute a different rig by bone count alone.
                    skeletonIndex = matches[0];
                }
                sampler = new FrameSampler(animations, skeletons, info.DeclaredModel, info.Motions.Single(), frames,
                    token, boneCount, skeletonIndex: skeletonIndex, editingSpline: editing, retainedBones: retainedBones);
                var actual = sampler.Reference;
                for (var bone = 0; bone < boneCount; bone++)
                    if (actual.Names[bone] != input.Rig.Names[bone] || actual.Parents[bone] != input.Rig.Parents[bone]
                        || !actual.Rest[bone].AsSpan().SequenceEqual(input.Rig.Rest[bone]))
                        throw new AnimationSafetyException("SamplingRigMismatch", "The loaded skeleton does not match the verified sampling rig.");
            }
            catch { Dispose(); throw; }
        }

        internal SampledMotion Read(int first, int count, CancellationToken token, object?[]? destination = null)
        {
            token.ThrowIfCancellationRequested();
            VerifyThread();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (count is < 1 or > 32 || first < 0 || first > frames - count)
                throw new InvalidDataException("Invalid persistent sampling batch.");
            return sampler!.Read(first, count, token, destination);
        }

        public void Dispose()
        {
            VerifyThread();
            if (disposed) return;
            disposed = true;
            try
            {
                try { sampler?.Dispose(); }
                finally
                {
                    sampler = null;
                    try { if (skeletonResource != null) { skeletonResource->RemoveReference(); skeletonResource = null; } }
                    finally { if (papResource != null) { papResource->RemoveReference(); papResource = null; } }
                }
            }
            finally
            {
                if (skeletonPin.IsAllocated) skeletonPin.Free();
                if (papPin.IsAllocated) papPin.Free();
            }
        }
        private void VerifyThread()
        {
            if (Environment.CurrentManagedThreadId != owner)
                throw new InvalidOperationException("Native sampling resources must remain on their framework thread.");
        }
    }
}
