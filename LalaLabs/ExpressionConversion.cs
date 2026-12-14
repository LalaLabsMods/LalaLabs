using System.Text;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal enum ExpressionLipAction { Standard, Replace, Keep }
internal sealed record ExpressionLipConflict(bool HasLipSync,bool CanKeep,int[] LipAnimationIds);

internal sealed record VanillaExpression(uint Id, string Name, uint Icon, string Stem, CustomExpression? Custom=null,
    EmoteExpressionSource? Source=null, AuthoredMouthPose? Authored=null, AuthoredEyePose? AuthoredEye=null)
{
    internal bool IsAuthored=>Authored is not null||AuthoredEye is not null;
    internal bool IsTrial=>(Authored?.Tags??AuthoredEye?.Tags??"").Split('|').Contains("Test",StringComparer.Ordinal);
}

internal sealed class ExpressionConversion(Func<string, byte[]?> readGameFile,
    Func<IReadOnlyList<VanillaExpression>> choices, CancellationToken token = default,
    Func<byte[], string, byte[], CancellationToken, (int[] Bones, object?[] Poses)>? sampleExpression = null,
    Func<byte[], DiagnosticPap, byte[], CancellationToken, (object?[] Poses, int[] Bones)>? sampleLipSync = null)
{
    internal ExpressionConversion ForPreparation(CancellationToken operationToken) =>
        new(readGameFile, choices, operationToken, sampleExpression, sampleLipSync);

    internal static bool IsBody(AnimationCase animation) => animation.TargetKeys.Count > 0
        && animation.TargetKeys.All(key => ModScanner.Normalize(key).Contains("/animation/a", StringComparison.Ordinal));

    internal static AnimationCase[] StandaloneFaces(ReviewTest test)=>test.Animations.Where(a=>FacialConversion.IsFace(a)
        && !a.IsLipSync && a.FaceVanillaAvailable!=false && !a.SafetyBlocked && a.DisabledLalafell is null && !a.ConversionSkipped).ToArray();

    internal static bool ReplacesLipSync(AnimationCase animation)=>animation.ExpressionReplacesLipSync&&animation.AttachedExpression is not null;

    private static AnimationCase[] ExpressionBodies(TestOption option,int[] ids)
    {
        var bodies=option.Animations.Where(a=>ids.Contains(a.Id)&&IsBody(a)).ToList();
        var keys=bodies.SelectMany(a=>a.TargetKeys).Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var phases=keys.Select(key=>key.EndsWith("_start.pap",StringComparison.Ordinal)?key[..^10]+"_loop.pap"
            :key.EndsWith("_loop.pap",StringComparison.Ordinal)?key[..^9]+"_start.pap":key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var other in option.Animations.Where(a=>IsBody(a)&&!bodies.Contains(a)
            &&bodies.Any(b=>b.Gender==a.Gender)&&a.TargetKeys.Any(k=>phases.Contains(ModScanner.Normalize(k)))))
        {
            if(!other.Awaiting||other.ConversionSkipped||other.DisabledLalafell is not null)
                throw new UserNoticeException("Prepare the connected startup and loop before changing their expression.");
            bodies.Add(other);
        }
        return bodies.ToArray();
    }

    internal static ExpressionLipConflict InspectLipConflict(Review current,int optionId,int[] ids,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var option=current.Session.Options.Single(o=>o.Id==optionId);
        var bodies=ExpressionBodies(option,ids).Where(a=>!ReplacesLipSync(a)).ToArray();
        var keys=bodies.SelectMany(a=>a.TargetKeys).Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var connected=current.Rows.Where(row=>row.Animation.IsLipSync&&!row.Animation.ConversionSkipped
            &&row.Animation.DisabledLalafell is null&&row.Animation.LipSyncBodyTargets?.Any(k=>keys.Contains(ModScanner.Normalize(k)))==true
            &&bodies.Any(b=>b.Gender==LalafellGender.Shared||row.Animation.Gender==LalafellGender.Shared||b.Gender==row.Animation.Gender)
            &&(row.Option.Id==optionId||!option.Animations.Any(a=>a.IsLipSync&&a.TargetKeys.Any(k=>row.Animation.TargetKeys.Any(f=>Path.GetFileNameWithoutExtension(k)==Path.GetFileNameWithoutExtension(f)))))).ToArray();
        var found=connected.Length>0;
        if(!found&&bodies.Length>0)
        {
            var files=ModScanner.Files(current.Session,option);
            foreach(var body in bodies)foreach(var key in body.TargetKeys)
            {
                token.ThrowIfCancellationRequested();
                var path=SampleCollector.ResolveLocalPap(current.Session.Directory,files[key]!.GetValue<string>());
                if(new FileInfo(path).Length>128L*1024*1024)throw new UserNoticeException("This animation is too large to inspect for lip sync.");
                found|=PapInspector.ScheduledBodyLipClips(File.ReadAllBytes(path)).Length>0;
            }
        }
        var canKeep=connected.Length>0&&connected.All(row=>row.Option.Id==optionId&&row.Animation.Awaiting
            &&!row.Animation.LipSyncFullFace&&row.Animation.PapTrials?.Any(t=>t.Method=="LipSyncMouthOnly")==true
            &&row.Animation.LipSyncBodyTargets!.All(k=>keys.Contains(ModScanner.Normalize(k)))
            &&!current.Rows.Any(other=>other.Option.Id!=optionId&&IsBody(other.Animation)
                &&other.Animation.TargetKeys.Any(k=>row.Animation.LipSyncBodyTargets!.Contains(k,StringComparer.OrdinalIgnoreCase))));
        return new(found,canKeep,connected.Where(r=>r.Option.Id==optionId).Select(r=>r.Animation.Id).ToArray());
    }

    public Conversion Change(Review current, int optionId, int[] animationIds, uint? expressionId,ExpressionLipAction lipAction=ExpressionLipAction.Standard,
        bool? fullAnimation=null)
    {
        token.ThrowIfCancellationRequested();
        if(lipAction==ExpressionLipAction.Keep)
        {
            var conflict=InspectLipConflict(current,optionId,animationIds,token);
            if(!conflict.CanKeep)throw new UserNoticeException("This lip sync cannot receive the expression separately. Replace its connection to apply the full expression.");
            animationIds=conflict.LipAnimationIds;
        }
        var review = ExpressStore.Copy(current);
        BoneFilterConversion.RestoreUnfiltered(review);
        var conversion = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
        var option = review.Session.Options.Single(item => item.Id == optionId);
        if(lipAction==ExpressionLipAction.Replace&&expressionId is not null)
        {
            var bodies=ExpressionBodies(option,animationIds);
            if(bodies.Length==0)throw new UserNoticeException("Choose a prepared body animation to replace its lip-sync connection.");
            animationIds=bodies.Select(a=>a.Id).ToArray();
            foreach(var body in bodies)body.ExpressionReplacesLipSync=true;
        }
        else if(expressionId is null&&option.Animations.Any(a=>animationIds.Contains(a.Id)&&ReplacesLipSync(a)))
            animationIds=ExpressionBodies(option,animationIds).Select(a=>a.Id).ToArray();
        foreach (var animation in option.Animations.Where(item => animationIds.Contains(item.Id)))
        {
            if (IsBody(animation)) animation.ExpressionFullAnimation = expressionId is null ? null : fullAnimation;
            if(animation.IsLipSync)animation.LipSyncExpressionEyesOnly=expressionId is not null&&lipAction==ExpressionLipAction.Keep;
            if(expressionId!=animation.AttachedCustomExpression?.Id||choices().Any(c=>c.Id==expressionId))
                animation.AttachedCustomExpression=null;
            Prepare(conversion, option, animation, expressionId,eyesOnly:lipAction==ExpressionLipAction.Keep);
        }
        LinkedGenderPolicy.ClearResolvedNotices(option, option.Animations.Where(a => animationIds.Contains(a.Id)));
        FacialConversion.RouteLipTracks(conversion);
        PruneUnusedLibraries(conversion,option);
        return conversion;
        }
        catch {conversion.Writer.Dispose();throw;}
    }

    public void Reapply(Conversion conversion, TestOption option, IEnumerable<AnimationCase> animations)
    {
        foreach (var animation in animations.Where(item => item.Awaiting && item.AttachedExpression is not null))
        {
            if(animation.AttachedCustomExpression is {} applied&&IsBody(animation)&&animation.ExpressionBasePaths is not null)
            {
                var files=ModScanner.Files(conversion.Review.Session,option);
                if(animation.TargetKeys.All(key=>files[key] is {} path&&PapInspector.ReferencedFacialLibraries(
                    conversion.Writer.ReadPreparedAsset(path.GetValue<string>())).Contains(applied.Library,StringComparer.Ordinal)))
                    continue; // Already applied: keep the true pre-expression restore baseline.
            }
            animation.ExpressionBasePaths = null;
            if (animation.IsLipSync && animation.LipSyncFullFace) continue;
            Prepare(conversion, option, animation, animation.AttachedExpression);
        }
        PruneUnusedLibraries(conversion,option);
    }

    internal static void PruneUnusedLibraries(Conversion conversion,TestOption option)
    {
        var files=ModScanner.Files(conversion.Review.Session,option);
        var owned=option.GeneratedKeys.Concat(option.Animations.SelectMany(a=>a.GeneratedKeys)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates=files.Select(p=>p.Key).Where(key=>owned.Contains(key)
            &&key.Contains("/nonresident/llx",StringComparison.Ordinal)
            &&Path.GetFileNameWithoutExtension(key) is var stem&&stem.Length==21&&stem[3..].All(char.IsAsciiHexDigit)).ToArray();
        if(candidates.Length==0)return;
        var used=conversion.Review.Session.Options.SelectMany(o=>o.Animations)
            .Select(a=>a.AttachedCustomExpression?.Library).OfType<string>().ToHashSet(StringComparer.Ordinal);
        try
        {
            // Preserve real timeline dependencies as well as recipe ownership.
            // Unknown body layouts are kept conservatively rather than guessed.
            foreach(var body in option.Animations.Where(IsBody))
            foreach(var key in body.TargetKeys)
                if(files[key] is {} path)
                    foreach(var library in PapInspector.ReferencedFacialLibraries(conversion.Writer.ReadPreparedAsset(path.GetValue<string>())))
                        used.Add(library);
        }
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException){return;}
        foreach(var key in candidates.Where(k=>!used.Contains(Path.GetFileNameWithoutExtension(k))))
        {
            files.Remove(key);option.GeneratedKeys.RemoveAll(k=>k.Equals(key,StringComparison.OrdinalIgnoreCase));
            foreach(var animation in option.Animations)animation.GeneratedKeys.RemoveAll(k=>k.Equals(key,StringComparison.OrdinalIgnoreCase));
        }
        // Content-addressed files can still be referenced by backup history;
        // retiring live mappings must not delete those recoverable assets.
    }

    private void Prepare(Conversion conversion, TestOption option, AnimationCase animation, uint? expressionId,bool eyesOnly=false)
    {
        token.ThrowIfCancellationRequested();
        if (animation.IsLipSync)
        {
            PrepareLipSync(conversion, option, animation, expressionId,eyesOnly||animation.LipSyncExpressionEyesOnly);
            return;
        }
        if(FacialConversion.IsFace(animation))
        {
            PrepareStandalone(conversion,option,animation,expressionId);
            return;
        }
        if (!IsBody(animation) || !animation.Awaiting)
            throw new UserNoticeException("Prepare the body animation before choosing an expression.");
        var selected = Selection(animation,expressionId);
        if(selected is not null&&!animation.ExpressionReplacesLipSync&&conversion.Review.Rows.Any(row=>row.Animation.IsLipSync
            &&!row.Animation.ConversionSkipped&&row.Animation.DisabledLalafell is null
            &&(animation.Gender==LalafellGender.Shared||row.Animation.Gender==animation.Gender)
            &&row.Animation.LipSyncBodyTargets?.Any(key=>animation.TargetKeys.Contains(key,StringComparer.OrdinalIgnoreCase))==true))
            throw new UserNoticeException("This animation has an attached lip sync. Choose an expression on its lip-sync animation instead, so its mouth movements are kept.");
        var writer = conversion.Writer;
        var targets = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet();
        var files = ModScanner.Files(conversion.Review.Session, option);
        animation.ExpressionBasePaths ??= files.Where(row => targets.Contains(ModScanner.Normalize(row.Key)))
            .ToDictionary(row => ModScanner.Normalize(row.Key), row => row.Value!.GetValue<string>());
        if (!targets.SetEquals(animation.ExpressionBasePaths.Keys))
            throw new InvalidDataException("A body animation phase is missing its Lalafell mapping.");

        var replacements = new Dictionary<string, byte[]>();
        string? motion = null;
        string? library = null;
        byte[]? template = null;
        if (selected is not null)
        {
            if(selected.Custom is {} custom)
            {
                library=custom.Library;motion="cfxf_"+library;
                foreach(var race in animation.Gender==LalafellGender.Shared?new[]{"c1101","c1201"}:new[]{LalafellVersions.Race(animation.Gender)})
                foreach(var faceVariant in new[]{"f0002","f0004"})
                {
                    var key=$"chara/human/{race}/animation/{faceVariant}/nonresident/{library}.pap";
                    var bytes=ExpressionBuilder.Build(custom,race,faceVariant,readGameFile,token);
                    files[key]=writer.PrepareExpressionAsset(bytes);
                    if(!animation.GeneratedKeys.Contains(key))animation.GeneratedKeys.Add(key);
                    if(!option.GeneratedKeys.Contains(key))option.GeneratedKeys.Add(key);
                }
                template=readGameFile($"chara/human/{LalafellVersions.Race(animation.Gender)}/animation/a0001/bt_common/emote/cry.pap")
                    ??throw new InvalidDataException("The expression timeline template is unavailable.");
            }
            else
            {
            if (selected.Stem.Length == 0 || selected.Stem.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_')))
                throw new InvalidDataException("The expression has an unsupported animation key.");
            var face = readGameFile($"chara/human/{LalafellVersions.Race(animation.Gender)}/animation/f0002/nonresident/{selected.Stem}.pap");
            library = face is null ? null : selected.Stem;
            face ??= readGameFile($"chara/human/{LalafellVersions.Race(animation.Gender)}/animation/f0002/resident/face.pap");
            motion = ReadNames(face).FirstOrDefault(name => name == "cfxf_" + selected.Stem)
                ?? throw new InvalidDataException("The selected vanilla facial expression could not be found.");
            template = readGameFile($"chara/human/{LalafellVersions.Race(animation.Gender)}/animation/a0001/bt_common/emote/cry.pap")
                ?? throw new InvalidDataException("The expression timeline template is unavailable.");
            }
        }
        foreach (var (key, source) in animation.ExpressionBasePaths)
        {
            token.ThrowIfCancellationRequested();
            var bytes = writer.ReadPreparedAsset(source);
            replacements[key] = selected is null ? bytes : animation.ExpressionReplacesLipSync
                ?PapInspector.EditManualLipBody(bytes,single=>PapInspector.AddVanillaExpression(
                    PapInspector.RemoveAttachedFacialCues(single),template!,motion!,library,animation.ExpressionFullAnimation))
                :PapInspector.AddVanillaExpression(bytes,template!,motion!,library,animation.ExpressionFullAnimation);
        }
        writer.PrepareAssets(option, animation, conversion.Review.History.Single(history => history.OptionId == option.Id),
            replacements, "ExpressionOverride", preserveBody: true);
        animation.AttachedExpression = selected?.Id;
        animation.AttachedExpressionName = selected?.Name;
        animation.AttachedCustomExpression=selected?.Custom;
        if(selected?.Custom is {} attached)
            foreach(var key in files.Select(p=>p.Key).Where(k=>k.EndsWith("/"+attached.Library+".pap",StringComparison.Ordinal)))
                if(!animation.GeneratedKeys.Contains(key))animation.GeneratedKeys.Add(key);
        if (animation.PapTrials is { } trials)
            animation.PapTrials = trials.Select(trial => trial.Method == "RetargetNofflebones"
                ? trial with { DefaultLalafellFace = selected is null && !trial.OriginalFacialCuePreserved } : trial).ToList();
        if (selected is null) { animation.ExpressionBasePaths = null;animation.ExpressionReplacesLipSync=false; }
    }

    private void PrepareStandalone(Conversion conversion,TestOption option,AnimationCase animation,uint? expressionId)
    {
        if(animation.SafetyBlocked || animation.DisabledLalafell is not null || animation.ConversionSkipped)
            throw new UserNoticeException("Restore this facial animation before replacing its expression.");
        var selected=Selection(animation,expressionId);
        if(selected is not null && (selected.Stem.Length==0 || selected.Stem.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='_')))
            throw new InvalidDataException("The expression has an unsupported animation key.");
        var replacements=new Dictionary<string,byte[]>();
        foreach(var key in animation.TargetKeys.Select(ModScanner.Normalize))
        {
            token.ThrowIfCancellationRequested();
            var parts=key.Split('/');var race=parts[2];var face=parts[4];
            if(race is not ("c1101" or "c1201") || animation.Gender!=LalafellGender.Shared && race!=LalafellVersions.Race(animation.Gender))
                throw new InvalidDataException("The facial target does not match the selected Lalafell version.");
            var native=readGameFile(key) ?? throw new InvalidDataException("The default vanilla facial expression is unavailable for this target.");
            var skeleton=readGameFile($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb")
                ?? throw new InvalidDataException("The receiving Lalafell face skeleton is unavailable.");
            var rig=PapInspector.ReadFaceRig(skeleton);
            var output=native;
            if(selected is not null)
            {
                if(selected.Custom is {} custom)output=PapInspector.ReplaceStandaloneExpression(native,
                    ExpressionBuilder.Build(custom,race,face,readGameFile,token,nativeIdentity:true),"cfxf_happysmile",rig,token);
                else
                {
                var chosen=readGameFile($"chara/human/{race}/animation/{face}/nonresident/{selected.Stem}.pap")
                    ?? readGameFile($"chara/human/{race}/animation/{face}/resident/face.pap")
                    ?? throw new InvalidDataException("The selected vanilla expression is unavailable for this face.");
                output=PapInspector.ReplaceStandaloneExpression(native,chosen,"cfxf_"+selected.Stem,rig,token);
                }
            }
            replacements[key]=PapInspector.PrepareSafeAnimation(output,"StandaloneExpressionPrepare",token,rig,repair:false);
        }
        conversion.Writer.PrepareAssets(option,animation,conversion.Review.History.Single(h=>h.OptionId==option.Id),
            replacements,"FaceExpressionReplacement");
        animation.FaceUsesVanilla=true;
        animation.FaceRetargetUnavailable=false;
        animation.AttachedExpression=selected?.Id;
        animation.AttachedExpressionName=selected?.Name;
        animation.AttachedCustomExpression=selected?.Custom;
        animation.ExpressionBasePaths=null;
    }

    private void PrepareLipSync(Conversion conversion, TestOption option, AnimationCase animation, uint? expressionId,bool eyesOnly=false)
    {
        if (animation.LipSyncFullFace) throw new UserNoticeException("Expression replacement supports mouth only mode");
        if (!animation.Awaiting || !FacialConversion.IsFace(animation))
            throw new UserNoticeException("Prepare the lip-sync animation before choosing an expression.");
        var selected = Selection(animation,expressionId);
        if (selected is not null && (selected.Stem.Length == 0 || selected.Stem.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_'))))
            throw new InvalidDataException("The expression has an unsupported animation key.");
        var files = ModScanner.Files(conversion.Review.Session, option);
        var targets = animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet();
        if (animation.PapTrials?.Any(trial => trial.Method == "LipSyncMouthOnly") != true)
        {
            var prepared = new Dictionary<string, byte[]>();
            foreach (var key in targets)
            {
                token.ThrowIfCancellationRequested();
                var path = files[key]?.GetValue<string>() ?? throw new InvalidDataException("The existing lip-sync mapping is missing.");
                var bytes = conversion.Writer.ReadPreparedAsset(path);
                var parts=key.Split('/');var race=parts[2];var face=parts[4];
                if(race is not ("c1101" or "c1201"))throw new InvalidDataException("The lip-sync target is not a Lalafell face.");
                var skeleton = readGameFile($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb")
                    ?? throw new InvalidDataException("The Lalafell face skeleton is unavailable.");
                var rig = PapInspector.ReadFaceRig(skeleton);
                var info = PapInspector.InspectDiagnostic(bytes, 8_000_000, allowPredictivePadding: true);
                (object?[] Poses, int[] Bones)? sampled = info.Motions.SingleOrDefault()?.Codec == "hkaPredictiveCompressedAnimation"
                    ? sampleLipSync?.Invoke(bytes, info, skeleton, token)
                        ?? throw new InvalidDataException("Existing lip-sync sampling is unavailable.") : null;
                prepared[key] = PapInspector.PrepareExistingLipMouth(bytes, rig, $"{race}{face}_0:mdl:j_kao", sampled?.Poses, sampled?.Bones);
            }
            // Filter the existing Lalafell motion, without retargeting or rescaling it again.
            conversion.Writer.PrepareFace(option, animation, conversion.Review.History.Single(history => history.OptionId == option.Id),
                prepared, "LipSyncMouthOnly");
            animation.ExpressionBasePaths = null;
        }
        animation.ExpressionBasePaths ??= files.Where(row => targets.Contains(ModScanner.Normalize(row.Key)))
            .ToDictionary(row => ModScanner.Normalize(row.Key), row => row.Value!.GetValue<string>());
        if (!targets.SetEquals(animation.ExpressionBasePaths.Keys)) throw new InvalidDataException("A prepared lip-sync face is missing.");
        var replacements = new Dictionary<string, byte[]>();
        foreach (var (key, path) in animation.ExpressionBasePaths)
        {
            token.ThrowIfCancellationRequested();
            var original = conversion.Writer.ReadPreparedAsset(path);
            if (selected is null) { replacements[key] = original; continue; }
            var parts=ModScanner.Normalize(key).Split('/');var race=parts[2];var face=parts[4];
            if(race is not ("c1101" or "c1201"))throw new InvalidDataException("The lip-sync target is not a Lalafell face.");
            var skeleton = readGameFile($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb")
                ?? throw new InvalidDataException("The Lalafell face skeleton is unavailable.");
            var rig = PapInspector.ReadFaceRig(skeleton);
            var expression = selected.Custom is {} custom
                ?ExpressionBuilder.Build(custom,race,face,readGameFile,token,nativeIdentity:true)
                :readGameFile($"chara/human/{race}/animation/{face}/nonresident/{selected.Stem}.pap")
                ?? readGameFile($"chara/human/{race}/animation/{face}/resident/face.pap")
                ?? throw new InvalidDataException("The selected vanilla expression is unavailable for this face.");
            var sampled = sampleExpression?.Invoke(expression, selected.Custom is null?"cfxf_" + selected.Stem:"cfxf_happysmile", skeleton, token)
                ?? throw new InvalidDataException("Vanilla expression sampling is unavailable.");
            if(eyesOnly)
            {
                var upper=sampled.Bones.Select((bone,index)=>(bone,index)).Where(pair=>
                    !rig.Names[pair.bone].Contains("hoho",StringComparison.Ordinal)
                    &&!rig.Names[pair.bone].Contains("cheek",StringComparison.OrdinalIgnoreCase)).ToArray();
                sampled=(upper.Select(p=>p.bone).ToArray(),upper.Select(p=>sampled.Poses[p.index]).ToArray());
            }
            replacements[key] = PapInspector.AddLipSyncExpression(original, rig, sampled.Bones, sampled.Poses, token);
        }
        conversion.Writer.PrepareAssets(option, animation, conversion.Review.History.Single(history => history.OptionId == option.Id),
            replacements, "LipSyncExpression", preserveBody: true);
        animation.AttachedExpression = selected?.Id;
        animation.AttachedExpressionName = selected?.Name;
        animation.AttachedCustomExpression=selected?.Custom;
        if (selected is null) animation.ExpressionBasePaths = null;
    }

    private VanillaExpression? Selection(AnimationCase animation,uint? id)
    {
        if(id is null)return null;
        if(animation.AttachedCustomExpression is {} saved && saved.Id==id)return new(saved.Id,saved.Name,saved.Icon,saved.Library,saved);
        return choices().FirstOrDefault(c=>c.Id==id)??throw new UserNoticeException("This saved expression is no longer available. Choose another expression.");
    }

    private static IEnumerable<string> ReadNames(byte[]? pap)
    {
        if (pap is null || pap.Length < 26 || !pap.AsSpan(0, 4).SequenceEqual("pap "u8)) yield break;
        var count = BitConverter.ToUInt16(pap, 8);
        var offset = BitConverter.ToInt32(pap, 14);
        if (count > 128 || offset < 26 || (long)offset + count * 40 > pap.Length) yield break;
        for (var index = 0; index < count; index++)
            yield return Encoding.ASCII.GetString(pap, offset + index * 40, 32).TrimEnd('\0');
    }
}
