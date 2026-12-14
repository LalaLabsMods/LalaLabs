using System.Numerics;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class BoneFilterConversion
{
    private static IReadOnlyDictionary<string,Quaternion> IncludePositionBones(IReadOnlyDictionary<string,Quaternion> rotations,IReadOnlyDictionary<string,Vector3>? positions)
        =>positions is null?rotations:rotations.Concat(positions.Keys.Where(k=>!rotations.ContainsKey(k)).Select(k=>new KeyValuePair<string,Quaternion>(k,Quaternion.Identity))).ToDictionary();
    internal BoneFilterConversion WithLivePoseReferences(LivePoseSkeletonReferences references) => new(references.Read,sample,motionLoop);
    internal LivePoseSkeletonReferences CaptureLivePoseReferences(IReadOnlyDictionary<string,string> paths) => new(paths,readGameFile);

    internal Dictionary<string,YasMotionTransfer.FaceRig> LivePoseRigs(Review review,ReviewTest test,CancellationToken token)
    {
        var result=new Dictionary<string,YasMotionTransfer.FaceRig>();
        using var writer=new AutomaticConversion(review.Session,token);
        foreach(var animation in test.PlaybackAnimations)
        foreach(var key in animation.TargetKeys)
        {
            var files=ModScanner.Files(review.Session,test.Option);
            var clip=Read(writer.ReadPreparedAsset(files[key]!.GetValue<string>()),key,animation.PapTrials,token);
            if(clip.Info.Motions.SelectMany(m=>m.TrackToBone).Any(b=>b<0||b>=clip.Rig.Names.Length))
                throw new UserNoticeException("The resolved skeleton does not cover this animation's bone bindings. No LivePose changes were prepared.");
            result[clip.Info.FileHash]=clip.Rig;
        }
        return result;
    }

    internal Conversion BakeLivePose(Review current, ReviewTest test, IReadOnlyDictionary<string, Quaternion> rotations, CancellationToken token,
        LivePoseSkeletonMapping? skeletonMapping = null, ReviewTest? connected = null,
        IReadOnlyDictionary<string,Vector3>? positions = null)
    {
        token.ThrowIfCancellationRequested();
        rotations=IncludePositionBones(rotations,positions);
        if (current.Session.GenderSettings is { LinkVersions: true, Male: true, Female: true } && test.Animations.Any(a => a.LinkedGender == true))
            throw new UserNoticeException("Unlink male and female versions before using LivePose.");
        if (connected is not null && (connected.PlaybackAnimations.Length != 1
            || !LivePoseConnections.Find(current, test).Any(c => c.Option == connected.Option.Id
                && connected.PlaybackAnimations[0].Id == c.Animation)))
            throw new UserNoticeException("This animation is not a compatible connected startup or loop.");
        if(test.PlaybackAnimations.Any(a=>a.TargetKeys.Any(PapInspector.IsMovementTarget)))
            throw new InvalidDataException("LivePose is unavailable for movement animations. Use Bone Filters instead.");
        if (rotations.Keys.Any(LivePoseCapture.IsFace) || test.PlaybackAnimations.Any(a => !ExpressionConversion.IsBody(a)))
            throw new InvalidDataException("LivePose modification supports non-facial animation bones only.");
        var review = ExpressStore.Copy(current);
        var result = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var editingTest in connected is null ? new[] { test } : new[] { test, connected })
        {
        var option = review.Session.Options.Single(o => o.Id == editingTest.Option.Id);
        foreach (var animation in option.Animations.Where(a => editingTest.PlaybackAnimations.Any(old => old.Id == a.Id)))
        {
            PlaybackRedirects.VerifyFiles(current.Session, editingTest.Option, [editingTest.Animations.Single(a => a.Id == animation.Id)], token);
            var files = ModScanner.Files(review.Session, option);
            var replacements = new Dictionary<string, byte[]>();
            var compactOutputs = new HashSet<string>(StringComparer.Ordinal);
            var tailEdited = false;
            foreach (var key in animation.TargetKeys)
            {
                token.ThrowIfCancellationRequested();
                var bytes = result.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                var clip = Read(bytes, key, animation.PapTrials,token);
                if (clip.Face) throw new InvalidDataException("Facial animation changes are excluded.");
                string[] mappedNames = [];
                var selected = skeletonMapping is null ? rotations.Where(pair => clip.Rig.Names.Contains(pair.Key)).ToDictionary()
                    : skeletonMapping.Translate(clip.Info.FileHash,clip.Rig,rotations,out mappedNames);
                var selectedPositions=positions is null?new Dictionary<string,Vector3>():skeletonMapping is null
                    ?positions.Where(p=>clip.Rig.Names.Contains(p.Key)).ToDictionary()
                    :skeletonMapping.Translate(clip.Info.FileHash,clip.Rig,positions,out _);
                if (connected is not null && (skeletonMapping is null ? selected.Count : mappedNames.Length) != rotations.Count)
                    throw new UserNoticeException("A captured bone cannot be mapped safely to both the startup and loop. No changes were applied.");
                if (selected.Count == 0) { replacements[key] = bytes; continue; }
                tailEdited |= selected.Keys.Any(PapInspector.TailBoneNames.Contains);
                found.UnionWith(skeletonMapping is null ? selected.Keys : mappedNames);
                (object?[] Poses, int[] Bones)? samples = clip.Info.Motions[0].Codec != "hkaInterleavedUncompressedAnimation"
                    ? sample?.Invoke(clip.Bytes, clip.Info, clip.Skeleton, false, token)
                        ?? throw new InvalidDataException("Compressed animation sampling is unavailable.") : null;
                replacements[key] = MergeEditedClip(clip,PapInspector.ApplyRotationOffsets(clip.Bytes, clip.Rig, selected, samples?.Poses, samples?.Bones,selectedPositions),token);
                if (clip.CompactBodyReference) compactOutputs.Add(ModScanner.Hash(replacements[key]));
            }
            result.Writer.PrepareAssets(option, animation, review.History.Single(h => h.OptionId == option.Id), replacements, "LivePoseRotation", preserveBody: true);
            RetainCompactBodyReference(animation, compactOutputs);
            // The captured output includes the currently selected filters. Do not let a later
            // automatic filter reapply silently replace this explicitly edited final version.
            animation.BoneFilter = null;
            if (tailEdited) animation.TailMovement = null;
            animation.LinkedGender = false;
            animation.Feedback = AnimationFeedback.NotTested;
            animation.Status = positions is {Count:>0}?"LivePose adjustments ready to test":"LivePose rotations ready to test";
        }
        }
        if (!found.SetEquals(rotations.Keys)) throw new InvalidDataException("Some captured bones cannot be mapped to this animation.");
        return result;
        }
        catch {result.Writer.Dispose();throw;}
    }
}
