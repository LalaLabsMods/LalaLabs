using System.Numerics;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class BoneFilterConversion
{
    internal sealed record ModEditResult(int Option,int Animation,string Label,int Applied,int Requested,string? Skipped,bool Partial=false);
    internal sealed record ModBakeReport(ModEditResult[] Results)
    {
        internal LivePosePreviewStore.EditedAnimation[] Edited => Results.Where(r=>r.Applied>0)
            .Select(r=>new LivePosePreviewStore.EditedAnimation(r.Option,r.Animation)).ToArray();
        internal string Summary => $"Updated {Results.Count(r=>r.Applied>0&&!r.Partial)} · Partial {Results.Count(r=>r.Partial)} · Skipped {Results.Count(r=>r.Applied==0)}";
    }
    internal sealed record ModBake(Conversion Conversion,ModEditResult[] Results)
    {
        internal ModBakeReport Report => new(Results);
        internal LivePosePreviewStore.EditedAnimation[] Edited => Report.Edited;
        internal string Summary => Report.Summary;
    }

    internal ModBake BakeLivePoseMod(Review current,ReviewTest primary,IReadOnlyDictionary<string,Quaternion> rotations,
        JsonObject loaded,CancellationToken token,LivePoseSkeletonMapping? primaryMapping=null,
        IReadOnlyDictionary<string,Vector3>? positions=null)
    {
        // The selected animation must still succeed in full. Other rows are
        // inspected independently; skipped rows never stage files or change state.
        rotations=IncludePositionBones(rotations,positions);
        var result=BakeLivePose(current,primary,rotations,token,primaryMapping,positions:positions);
        var outcomes=new List<ModEditResult>();
        try
        {
            foreach(var(option,animation)in current.Rows)
            {
                token.ThrowIfCancellationRequested();
                if(option.Id==primary.Option.Id&&primary.PlaybackAnimations.Any(a=>a.Id==animation.Id))
                { outcomes.Add(new(option.Id,animation.Id,option.Label,rotations.Count,rotations.Count,null));continue; }
                string? skip=animation.SafetyBlocked||animation.BlockReason is not null ? "Blocked from preparation or playback"
                    : current.Session.GenderSettings is { LinkVersions: true, Male: true, Female: true } && animation.LinkedGender == true ? "Unlink male and female versions before using LivePose"
                    : !ReviewTest.HasPlaybackMapping(animation) ? "Not prepared or disabled"
                    : animation.IsLipSync || !ExpressionConversion.IsBody(animation) ? "Facial animations and lip sync are excluded"
                    : animation.TargetKeys.Any(PapInspector.IsMovementTarget) ? "Movement clips require Bone Filters"
                    : null;
                if(skip is not null){outcomes.Add(new(option.Id,animation.Id,option.Label,0,rotations.Count,skip));continue;}
                // File/metadata changes are not an unsupported-format outcome.
                // Abort the whole transaction if the originals became stale.
                PlaybackRedirects.VerifyFiles(current.Session,option,[animation],token);
                var replacements=new Dictionary<string,byte[]>();
                var compact=new HashSet<string>(StringComparer.Ordinal);
                var applied=new HashSet<string>(StringComparer.Ordinal);
                var allMapped=true;
                var tailEdited=false;
                try
                {
                    var test=new ReviewTest(option,[animation]);
                    var rigs=LivePoseRigs(current,test,token);
                    var mapping=LivePoseSkeletonMapping.Build(loaded,rigs);
                    var files=ModScanner.Files(current.Session,option);
                    foreach(var key in animation.TargetKeys)
                    {
                        token.ThrowIfCancellationRequested();
                        var bytes=result.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                        var clip=Read(bytes,key,animation.PapTrials,token);
                        if(clip.Face)throw new InvalidDataException("Facial animation changes are excluded.");
                        var selected=mapping.Translate(clip.Info.FileHash,clip.Rig,rotations,out var names);
                        var selectedPositions=positions is null?new Dictionary<string,Vector3>():mapping.Translate(clip.Info.FileHash,clip.Rig,positions,out _);
                        allMapped &= names.Length==rotations.Count;
                        if(selected.Count==0){replacements[key]=bytes;continue;}
                        tailEdited |= selected.Keys.Any(PapInspector.TailBoneNames.Contains);
                        (object?[] Poses,int[] Bones)? samples=clip.Info.Motions[0].Codec!="hkaInterleavedUncompressedAnimation"
                            ? sample?.Invoke(clip.Bytes,clip.Info,clip.Skeleton,false,token)
                                ?? throw new InvalidDataException("Compressed animation sampling is unavailable.") : null;
                        var output=MergeEditedClip(clip,PapInspector.ApplyRotationOffsets(clip.Bytes,clip.Rig,selected,samples?.Poses,samples?.Bones,selectedPositions),token);
                        // No row is staged until all its proposed files pass validation.
                        PapInspector.PrepareSafeAnimation(output,"LivePoseModOutput",token,repair:false);
                        replacements[key]=output;applied.UnionWith(names);
                        if(clip.CompactBodyReference)compact.Add(ModScanner.Hash(output));
                    }
                }
                catch(Exception ex)when(ex is InvalidDataException or UserNoticeException)
                {
                    outcomes.Add(new(option.Id,animation.Id,option.Label,0,rotations.Count,ex.Message));continue;
                }
                if(applied.Count==0){outcomes.Add(new(option.Id,animation.Id,option.Label,0,rotations.Count,"No captured bones have a verified mapping"));continue;}
                var editedOption=result.Review.Session.Options.Single(o=>o.Id==option.Id);
                var edited=editedOption.Animations.Single(a=>a.Id==animation.Id);
                result.Writer.PrepareAssets(editedOption,edited,result.Review.History.Single(h=>h.OptionId==option.Id),replacements,"LivePoseRotation",preserveBody:true);
                RetainCompactBodyReference(edited,compact);
                edited.BoneFilter=null;edited.Feedback=AnimationFeedback.NotTested;edited.Status=positions is {Count:>0}?"LivePose adjustments ready to test":"LivePose rotations ready to test";
                if(tailEdited) edited.TailMovement=null;
                // A partially mapped target is a partial animation even if its
                // other target files collectively include all captured bones.
                outcomes.Add(new(option.Id,animation.Id,option.Label,applied.Count,rotations.Count,null,!allMapped));
            }
            return new(result,outcomes.ToArray());
        }
        catch{result.Writer.Dispose();throw;}
    }
}
