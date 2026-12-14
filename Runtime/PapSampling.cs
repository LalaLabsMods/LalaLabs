using System.Runtime.InteropServices;
using FFXIVClientStructs.Havok.Animation;
using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Animation.Playback;
using FFXIVClientStructs.Havok.Animation.Playback.Control;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using FFXIVClientStructs.Havok.Common.Serialize.Resource;
using FFXIVClientStructs.Havok.Common.Serialize.Util;
using LalaTrainer.Core;

namespace LalaTrainer.Runtime;

internal static unsafe partial class PapSampling
{
    internal const string SourceHash = "1ECCB3061DDDA0861D22E504C0A927799F05B990E2500AA0775363A092A9B977";
    private const int SourceBoneCount = 167;
    internal const int TrackCount = 153;
    internal const int FrameCount = 26;

    internal sealed record SampledMotion(YasMotionTransfer.BodyReference Reference, int[] Bones, object?[] Poses);

    public static SampledMotion Sample(byte[] pap, DiagnosticPap info, Action<string> stage, CancellationToken token)
    {
        if (ModScanner.Hash(pap) != SourceHash || info.DeclaredModel != "C0901"
            || info.Motions.SingleOrDefault() is not { Tracks: TrackCount, Blend: 0, Codec: "hkaPredictiveCompressedAnimation" } motion)
            throw new InvalidDataException("This first sampling test uses the reviewed C0901 PAP.");

        return SampleCore(pap, info, motion, FrameCount, stage, token);
    }

    public static SampledMotion SampleApproved(byte[] pap, DiagnosticPap info, int frames, CancellationToken token) =>
        SampleCore(pap, info, info.Motions.Single(), frames, null, token);

    internal static SampledMotion SampleApprovedBatch(byte[] pap, DiagnosticPap info, int frames,
        int firstFrame, int count, byte[] skeleton, CancellationToken token)
    {
        if (frames < 2 || firstFrame < 0 || count is < 1 or > 32 || firstFrame > frames - count)
            throw new InvalidDataException("Invalid body sampling batch.");
        return SampleCore(pap, info, info.Motions.Single(), frames, null, token, firstFrame, count, skeleton);
    }

    internal static SampledMotion SampleExpression(byte[] pap, DiagnosticPap info, int bindingIndex,
        byte[] skeleton, int skeletonOffset, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        pap = PapInspector.PrepareSafeAnimation(pap, "BeforeExpressionSampling", token, PapInspector.ReadFaceRig(skeleton));
        if (bindingIndex < 0 || bindingIndex >= info.Motions.Count || info.Motions[bindingIndex] is not
                { Codec: "hkaSplineCompressedAnimation", Blend: 1, Tracks: > 0 and <= 80, Duration: > 0 and <= 2 } expected
            || expected.TrackToBone.Length != expected.Tracks || expected.TrackToBone.Any(bone => bone < 0 || bone >= 80)
            || expected.TrackToBone.Distinct().Count() != expected.Tracks || skeletonOffset < 16 || skeletonOffset > skeleton.Length - 8)
            throw new InvalidDataException("Unsupported vanilla expression sampling layout.");
        var registry = hkBuiltinTypeRegistry.Instance();
        if (registry == null) throw new InvalidOperationException("The game Havok registry is unavailable.");
        var options = new hkSerializeUtil.LoadOptions
        {
            TypeInfoRegistry = registry->GetTypeInfoRegistry(), ClassNameRegistry = registry->GetClassNameRegistry(),
        };
        if (options.TypeInfoRegistry == null || options.ClassNameRegistry == null)
            throw new InvalidOperationException("The game Havok registries are unavailable.");
        fixed (byte* papData = pap, skeletonData = skeleton)
        {
            var resource = hkSerializeUtil.LoadFromBuffer(papData + info.HavokOffset, info.TimelineOffset - info.HavokOffset, null, &options);
            if (resource == null) throw new InvalidDataException("Havok could not load the vanilla expression.");
            try
            {
                var rig = hkSerializeUtil.LoadFromBuffer(skeletonData + skeletonOffset, skeleton.Length - skeletonOffset, null, &options);
                if (rig == null) throw new InvalidDataException("Havok could not load the face skeleton.");
                try
                {
                    var animations = Container(resource, options);
                    var skeletons = Container(rig, options);
                    if (animations->Bindings.Length != info.Motions.Count || skeletons->Skeletons.Length != 1)
                        throw new InvalidDataException("Unexpected vanilla expression container dimensions.");
                    return ReadFrames(animations, skeletons, info.DeclaredModel, expected, 2, token, 80, 0, 1, bindingIndex, true);
                }
                finally { rig->RemoveReference(); }
            }
            finally { resource->RemoveReference(); }
        }
    }

    // Each batch owns and releases all native objects before returning to the framework loop.
    internal static SampledMotion SampleFaceBatch(byte[] pap, DiagnosticPap info, byte[] sklb, int skeletonOffset,
        int frames, int firstFrame, int count, CancellationToken token)
        => SampleRigBatch(pap, info, sklb, skeletonOffset, frames, firstFrame, count, 80, token);

    internal static SampledMotion SampleRigBatch(byte[] pap, DiagnosticPap info, byte[] sklb, int skeletonOffset,
        int frames, int firstFrame, int count, int boneCount, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        pap = PapInspector.PrepareSafeAnimation(pap, "BeforeRigSampling", token, PapInspector.ReadPrimaryBodyRig(sklb));
        if (info.Motions.SingleOrDefault()?.Codec == "hkaSplineCompressedAnimation"
            && (boneCount != 167 || PapInspector.SplineBodyFrameCount(pap, info, token) != frames))
            throw new InvalidDataException("The spline body sampling dimensions did not match preflight.");
        if (boneCount is not (80 or 167) || frames < 2 || firstFrame < 0 || count is < 1 or > 32 || firstFrame + count > frames
            || skeletonOffset < 16 || skeletonOffset >= sklb.Length - 8)
            throw new InvalidDataException("Invalid facial sampling batch.");
        var registry = hkBuiltinTypeRegistry.Instance();
        if (registry == null) throw new InvalidOperationException("The game Havok registry is unavailable.");
        var options = new hkSerializeUtil.LoadOptions
        {
            TypeInfoRegistry = registry->GetTypeInfoRegistry(),
            ClassNameRegistry = registry->GetClassNameRegistry(),
        };
        if (options.TypeInfoRegistry == null || options.ClassNameRegistry == null)
            throw new InvalidOperationException("The game Havok registries are unavailable.");
        fixed (byte* papData = pap, skeletonData = sklb)
        {
            var resource = hkSerializeUtil.LoadFromBuffer(papData + info.HavokOffset,
                info.TimelineOffset - info.HavokOffset, null, &options);
            if (resource == null) throw new InvalidDataException("Havok could not load the facial PAP.");
            try
            {
                var skeleton = hkSerializeUtil.LoadFromBuffer(skeletonData + skeletonOffset, sklb.Length - skeletonOffset, null, &options);
                if (skeleton == null) throw new InvalidDataException("Havok could not load the facial reference.");
                try
                {
                    var animations = Container(resource, options);
                    var skeletons = Container(skeleton, options);
                    if (animations->Bindings.Length != 1 || skeletons->Skeletons.Length != 1)
                        throw new InvalidDataException("Unexpected facial container dimensions.");
                    return ReadFrames(animations, skeletons, info.DeclaredModel, info.Motions.Single(), frames, token, boneCount, firstFrame, count);
                }
                finally { skeleton->RemoveReference(); }
            }
            finally { resource->RemoveReference(); }
        }
    }

    // Read and validate embedded references on the worker, before scheduling native sampling.
    internal static byte[] ReadBodySkeleton(string sourceModel)
        => PapInspector.ReadPinnedBodySkeleton(sourceModel);

    private static SampledMotion SampleCore(byte[] pap, DiagnosticPap info, DiagnosticMotion motion, int frames,
        Action<string>? stage, CancellationToken token, int firstFrame = 0, int? count = null, byte[]? sourceSkeleton = null)
    {
        token.ThrowIfCancellationRequested();
        var sklb = sourceSkeleton ?? ReadBodySkeleton(info.DeclaredModel);
        pap = PapInspector.PrepareSafeAnimation(pap, "BeforeBodySampling", token, PapInspector.ReadPrimaryBodyRig(sklb));
        if (motion.Codec == "hkaSplineCompressedAnimation" && PapInspector.SplineBodyFrameCount(pap, info, token) != frames)
            throw new InvalidDataException("The spline body frame count did not match preflight.");

        var registry = hkBuiltinTypeRegistry.Instance();
        if (registry == null) throw new InvalidOperationException("The game Havok registry is unavailable.");
        var options = new hkSerializeUtil.LoadOptions
        {
            TypeInfoRegistry = registry->GetTypeInfoRegistry(),
            ClassNameRegistry = registry->GetClassNameRegistry(),
        };
        if (options.TypeInfoRegistry == null || options.ClassNameRegistry == null)
            throw new InvalidOperationException("The game Havok type registries are unavailable.");

        fixed (byte* papData = pap, skeletonData = sklb)
        {
            var papResource = hkSerializeUtil.LoadFromBuffer(papData + info.HavokOffset,
                info.TimelineOffset - info.HavokOffset, null, &options);
            if (papResource == null) throw new InvalidDataException("Havok could not load the original PAP.");
            try
            {
                var skeletonResource = hkSerializeUtil.LoadFromBuffer(skeletonData + 480, sklb.Length - 480, null, &options);
                if (skeletonResource == null) throw new InvalidDataException("Havok could not load the source reference.");
                try
                {
                    var animations = Container(papResource, options);
                    var skeletons = Container(skeletonResource, options);
                    if (animations->Bindings.Length != 1 || skeletons->Skeletons.Length < 1)
                        throw new InvalidDataException("Unexpected native animation or skeleton container.");
                    stage?.Invoke("Sample");
                    return ReadFrames(animations, skeletons, info.DeclaredModel, motion, frames, token,
                        firstFrame: firstFrame, batchCount: count);
                }
                finally { skeletonResource->RemoveReference(); }
            }
            finally { papResource->RemoveReference(); }
        }
    }

    private static hkaAnimationContainer* Container(hkResource* resource, hkSerializeUtil.LoadOptions options)
    {
        var root = (hkRootLevelContainer*)resource->GetContentsPointer("hkRootLevelContainer", options.TypeInfoRegistry);
        var container = root == null ? null : (hkaAnimationContainer*)root->findObjectByType("hkaAnimationContainer", null);
        return container != null ? container : throw new InvalidDataException("Havok animation container was missing.");
    }

    private static SampledMotion ReadFrames(hkaAnimationContainer* animations, hkaAnimationContainer* skeletons,
        string sourceModel, DiagnosticMotion expected, int frames, CancellationToken token,
        int boneCount = SourceBoneCount, int firstFrame = 0, int? batchCount = null, int bindingIndex = 0, bool vanillaExpression = false,
        int skeletonIndex = 0, bool editingSpline = false)
    {
        using var sampler = new FrameSampler(animations, skeletons, sourceModel, expected, frames, token,
            boneCount, bindingIndex, vanillaExpression, skeletonIndex, editingSpline);
        return sampler.Read(firstFrame, batchCount ?? frames, token);
    }

    // All pointers and their resources remain owned by the framework thread.
    // A persistent session creates this state once, rather than once per slice.
    private sealed class FrameSampler : IDisposable
    {
        private readonly int owner = Environment.CurrentManagedThreadId;
        private readonly int frames, boneCount;
        private readonly int[] bones;
        private readonly YasMotionTransfer.BodyReference reference;
        private readonly float duration;
        private hkaAnimatedSkeleton* animated;
        private hkaAnimationControl* control;
        private bool animatedConstructed, controlConstructed, attached, disposed;

        internal YasMotionTransfer.BodyReference Reference => reference;

        internal FrameSampler(hkaAnimationContainer* animations, hkaAnimationContainer* skeletons,
            string sourceModel, DiagnosticMotion expected, int frames, CancellationToken token, int boneCount,
            int bindingIndex = 0, bool vanillaExpression = false, int skeletonIndex = 0, bool editingSpline = false,
            int[]? retainedBones = null)
        {
            token.ThrowIfCancellationRequested();
            this.frames = frames; this.boneCount = boneCount;
            if (frames < 2) throw new InvalidDataException("Sampling requires at least two frames.");
            var binding = animations->Bindings[bindingIndex].ptr;
            var skeleton = skeletons->Skeletons[skeletonIndex].ptr;
            if (binding == null || binding->Animation.ptr == null || skeleton == null
                || skeleton->Bones.Length != boneCount || skeleton->ParentIndices.Length != boneCount
                || skeleton->ReferencePose.Length != boneCount || skeleton->FloatSlots.Length != 0
                || binding->TransformTrackToBoneIndices.Length != expected.Tracks || binding->FloatTrackToFloatSlotIndices.Length != 0
                || binding->BlendHint.Storage != (vanillaExpression ? 1 : 0))
                throw new InvalidDataException("The loaded binding and reference dimensions did not match the reviewed sample.");

            var animation = binding->Animation.ptr;
            var splineBody = !vanillaExpression && expected.Codec == "hkaSplineCompressedAnimation";
            if (splineBody && !editingSpline && (boneCount != 167 || !AutomaticConversion.CompressedRetargetModels.Contains(sourceModel)))
                throw new InvalidDataException("This spline source has no validated body reference.");
            if (animation->Type != (vanillaExpression || splineBody ? hkaAnimation.AnimationType.SplineCompressedAnimation : hkaAnimation.AnimationType.PredictiveCompressedAnimation)
                || animation->NumberOfTransformTracks != expected.Tracks || animation->NumberOfFloatTracks != 0
                || MathF.Abs(animation->Duration - expected.Duration) > .0001f)
                throw new InvalidDataException("The native animation did not match the inspected PAP.");

            bones = new int[expected.Tracks];
            for (var track = 0; track < bones.Length; track++)
            {
                bones[track] = binding->TransformTrackToBoneIndices[track];
                if (bones[track] < 0 || bones[track] >= boneCount || bones[track] != expected.TrackToBone[track])
                    throw new InvalidDataException("The native bone bindings did not match the inspected PAP.");
            }
            Array.Sort(bones);
            // Validate every native binding first, then retain only the requested
            // authored bones in managed frame buffers. Native decoding is unchanged.
            if (retainedBones is not null) bones = PapInspector.SelectSamplingBones(expected, retainedBones);
            var names = new string[boneCount];
            var parents = new int[boneCount];
            var rest = new float[boneCount][];
            for (var bone = 0; bone < boneCount; bone++)
            {
                names[bone] = skeleton->Bones[bone].Name.String
                    ?? throw new InvalidDataException("The native skeleton contains an unnamed bone.");
                parents[bone] = skeleton->ParentIndices[bone];
                rest[bone] = Transform(skeleton->ReferencePose[bone]);
            }
            reference = new(sourceModel, names, parents, rest);
            duration = animation->Duration;
            try
            {
                animated = (hkaAnimatedSkeleton*)NativeMemory.AlignedAlloc((nuint)sizeof(hkaAnimatedSkeleton), 16);
                if (animated == null) throw new OutOfMemoryException();
                *animated = default;
                animated->Ctor1(skeleton);
                animatedConstructed = true;
                control = (hkaAnimationControl*)NativeMemory.AlignedAlloc((nuint)sizeof(hkaAnimationControl), 16);
                if (control == null) throw new OutOfMemoryException();
                *control = default;
                control->Ctor1(binding);
                controlConstructed = true;
                control->Weight = 1;
                animated->addAnimationControl(control);
                attached = true;
            }
            catch { Dispose(); throw; }
        }

        internal SampledMotion Read(int firstFrame, int count, CancellationToken token, object?[]? destination = null)
        {
            VerifyThread();
            ObjectDisposedException.ThrowIf(disposed, this);
            token.ThrowIfCancellationRequested();
            if (firstFrame < 0 || count < 1 || firstFrame > frames - count
                || destination is not null && destination.Length != checked(frames * bones.Length))
                throw new InvalidDataException("Invalid sampling output range.");
            var poses = destination ?? new object?[checked(bones.Length * count)];
            var outputStart = destination is null ? 0 : firstFrame * bones.Length;
            var storage = stackalloc byte[boneCount * sizeof(hkQsTransformf) + 15];
            var local = (hkQsTransformf*)(((nuint)storage + 15) & ~(nuint)15);
            for (var frame = firstFrame; frame < firstFrame + count; frame++)
            {
                token.ThrowIfCancellationRequested();
                control->LocalTime = duration * frame / (frames - 1);
                animated->sampleAndCombineAnimations(local, null);
                for (var track = 0; track < bones.Length; track++)
                    poses[outputStart + (frame - firstFrame) * bones.Length + track] = Transform(local[bones[track]]);
            }
            return new(reference, bones, poses);
        }

        public void Dispose()
        {
            VerifyThread();
            if (disposed) return;
            disposed = true;
            try { if (attached) { attached = false; animated->removeAnimationControl(control); } }
            finally
            {
                try { if (controlConstructed) { controlConstructed = false; control->VirtDtor(0); } }
                finally
                {
                    if (control != null) { NativeMemory.AlignedFree(control); control = null; }
                    try { if (animatedConstructed) { animatedConstructed = false; animated->Dtor(); } }
                    finally { if (animated != null) { NativeMemory.AlignedFree(animated); animated = null; } }
                }
            }
        }

        private void VerifyThread()
        {
            if (owner != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("Native sampling state must remain on its framework thread.");
        }
    }

    private static float[] Transform(hkQsTransformf value)
    {
        var t = value.Translation;
        var r = value.Rotation;
        var s = value.Scale;
        var pose = new[] { t.X, t.Y, t.Z, t.W, r.X, r.Y, r.Z, r.W, s.X, s.Y, s.Z, s.W };
        foreach (var valuePart in pose)
            if (!float.IsFinite(valuePart)) throw new InvalidDataException("Havok returned a non-finite transform.");
        return pose;
    }
}
