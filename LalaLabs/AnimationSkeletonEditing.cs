using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record AnimationSkeletonEditor(BoneFilterConversion Editor,LivePoseSkeletonReferences References,string Character);
    private string EditingCharacter()=>playback.EditingCharacter+":"+penumbra.EditingCollection;
    private void VerifyEditingScope(AnimationSkeletonEditor scope)
    {
        if(scope.Character!=EditingCharacter()||!scope.References.PathsMatch(path=>penumbra.Resolve(path,0)))
            throw new UserNoticeException("Your character, collection or animation skeleton changed. Reopen the bone editor before applying changes.");
    }
    private void VerifyEditingScopeOnFramework(AnimationSkeletonEditor scope,CancellationToken token)
    {
        if(framework.IsInFrameworkUpdateThread)VerifyEditingScope(scope);
        else framework.RunOnTick(()=>VerifyEditingScope(scope),cancellationToken:token).GetAwaiter().GetResult();
    }

    private AnimationSkeletonEditor CaptureAnimationSkeletonEditor(IEnumerable<AnimationCase> animations,CancellationToken token)
    {
        var rows=animations.ToArray();
        token.ThrowIfCancellationRequested();RequirePenumbraReady();
        var models=ModScanner.Priority.Append("C1101").Append("C1201").Distinct().ToArray();
        var faces=rows.SelectMany(a=>a.TargetKeys).Select(key=>Regex.Match(key,@"(?i)/animation/(?<part>f\d{4})/"))
            .Where(m=>m.Success).Select(m=>m.Groups["part"].Value.ToLowerInvariant()).Distinct().ToArray();
        var paths=models.SelectMany(race=>new[]{$"chara/human/{race.ToLowerInvariant()}/skeleton/base/b0001/skl_{race.ToLowerInvariant()}b0001.sklb"}
            .Concat(faces.Select(face=>$"chara/human/{race.ToLowerInvariant()}/skeleton/face/{face}/skl_{race.ToLowerInvariant()}{face}.sklb")))
            .ToDictionary(path=>path,path=>penumbra.Resolve(path,0),StringComparer.OrdinalIgnoreCase);
        var references=boneFilters.CaptureLivePoseReferences(paths);
        return new(boneFilters.WithLivePoseReferences(references),references,EditingCharacter());
    }

    private void ReapplyEffectiveBoneFilters(Conversion conversion,CancellationToken token)
    {
        var rows=conversion.Review.Rows.Where(row=>row.Animation.DisabledLalafell is null
            &&ReviewTest.HasPlaybackMapping(row.Animation)&&row.Animation.BoneFilter is{Bones.Count:>0})
            .Where(row=>row.Animation.BoneFilter!.Outputs.Count==0||row.Animation.BoneFilter.Outputs.Any(output=>
                ModScanner.Files(conversion.Review.Session,row.Option)[output.Key]?.GetValue<string>()!=output.Value))
            .Select(row=>row.Animation).ToArray();
        if(rows.Length==0)return;
        var scope=framework.IsInFrameworkUpdateThread?CaptureAnimationSkeletonEditor(rows,token)
            :framework.RunOnTick(()=>CaptureAnimationSkeletonEditor(rows,token),cancellationToken:token).GetAwaiter().GetResult();
        scope.Editor.Reapply(conversion,token);
        scope.References.VerifyFiles(token);
        scope.References.TrackSources(conversion.Writer);
        conversion.Writer.ValidateBeforeCommit(()=>VerifyEditingScopeOnFramework(scope,token));
    }
}
