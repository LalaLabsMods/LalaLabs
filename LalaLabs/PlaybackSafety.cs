using System.Text;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Playback
{
    private static Dictionary<string, string> IncludeSafetyCompanions(ModSession session, TestOption option,
        AnimationCase[] animations, Dictionary<string, string> selected)
    {
        var result = new Dictionary<string, string>(selected, StringComparer.Ordinal);
        var files = ModScanner.Files(session, option);
        var bodyKeys = animations.Where(a=>!ExpressionConversion.ReplacesLipSync(a)).SelectMany(a => a.TargetKeys).Select(ModScanner.Normalize).ToHashSet();
        var created = option.Animations.Where(a => a.ManualVocalTiming is not null
            && a.LipSyncBodyTargets?.Any(k => bodyKeys.Contains(ModScanner.Normalize(k))) == true
            && a.DisabledLalafell is null && !a.ConversionSkipped).ToArray();
        if (created.Any(a => a.SafetyBlocked || !a.Awaiting))
            throw new UserNoticeException("The connected generated lip sync needs preparing before testing.");
        if (created.Length > 0)
            foreach (var pair in PlaybackRedirects.VerifyAnimations(session, option, created, new(StringComparer.OrdinalIgnoreCase), default))
                result.TryAdd(pair.Key, pair.Value);
        foreach (var key in animations.SelectMany(a => PosePlaybackSelection.CompanionKeys(option, a)).Distinct())
        {
            if (option.Animations.Any(a => a.BlockReason?.StartsWith("CrashPrevention:", StringComparison.Ordinal) == true
                && a.TargetKeys.Any(k => ModScanner.Normalize(k) == key)))
                throw new AnimationSafetyException("BlockedCompanion", "A linked start or loop animation failed crash-prevention checks. No test was started.");
            if (files[key] is { } local) result.TryAdd(key, SampleCollector.ResolveLocalPap(session.Directory, local.GetValue<string>()));
        }
        foreach(var expression in animations.Select(a=>a.AttachedCustomExpression).OfType<CustomExpression>().Distinct())
        foreach(var pair in files.Where(p=>p.Key.EndsWith("/"+expression.Library+".pap",StringComparison.Ordinal)))
            result.TryAdd(pair.Key,SampleCollector.ResolveLocalPap(session.Directory,pair.Value!.GetValue<string>()));
        return result;
    }
    private sealed record SafetyPath(string AnimationPath, string SkeletonPath, string ResolvedSkeleton, int LoadedBones,
        string? RequiredAnimationHash = null, string? RequiredSkeletonHash = null);
    private sealed record SafetyFile(string ResourceKey,string SkeletonPath, string ResolvedSkeleton, string Hash, int Bones, string AnimationPath, string AnimationHash,
        string[] Names,int[] Parents);
    private sealed record ValidatedPlayback(Dictionary<string,SafetyPath> Paths,SafetyFile[] Files);
    private unsafe (nint Draw,nint Skeleton) RenderedModelIdentity()
    {var human=RequireRenderedHuman();if(human->Skeleton==null)throw new ModelLoadingException();return((nint)human,(nint)human->Skeleton);}

    private unsafe Dictionary<string, SafetyPath> CaptureSafetyPaths(Dictionary<string, string> expected, int playerIndex,
        AnimationCase[]? animations = null)
    {
        var human = RequireRenderedHuman();
        var skeleton = human->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount is < 1 or > 16)
            throw new AnimationSafetyException("SkeletonNotReady", "Wait for your character's skeleton to finish loading before testing.");
        var rigs = new List<ReceivingRig>();
        Span<byte> buffer = stackalloc byte[1024];
        for (uint partial = 0; partial < skeleton->PartialSkeletonCount; partial++)
        {
            buffer.Clear();
            var path = Encoding.UTF8.GetString(human->ResolveSklbPath(buffer, partial)).TrimEnd('\0');
            var handle = skeleton->SkeletonResourceHandles[partial];
            if (handle == null || handle->BoneCount is < 1 or > 4096) continue;
            rigs.Add(new(checked((int)partial),path, checked((int)handle->BoneCount)));
        }
        if (!rigs.Any(r=>r.Partial == 0))
            throw new AnimationSafetyException("SkeletonNotReady","Wait for your character's body skeleton to finish loading before testing.");
        var result = new Dictionary<string, SafetyPath>(StringComparer.Ordinal);
        foreach (var (key, file) in expected)
        {
            var rig = ReceivingRigSelection.Select(key,rigs);
            result[key] = new(file, rig.Path, penumbra.Resolve(rig.Path, playerIndex), rig.Bones);
        }
        foreach (var animation in animations ?? [])
        {
            if (animation.AttachedExpression is not null || animation.PapTrials?.Any(t => t.OriginalFacialCuePreserved) != true) continue;
            foreach (var cue in animation.ValidatedFacialCues.Where(c => expected.ContainsKey(c.BodyKey)))
            {
                var faceRigs = rigs.Where(r => r.Path.Contains("/skeleton/face/", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (faceRigs.Length != 1) throw new AnimationSafetyException("AmbiguousReceivingRig", "The preserved facial cue's receiving rig could not be identified.");
                var currentFace = faceRigs[0];
                var resource = cue.Resources.SingleOrDefault(r => r.SkeletonPath.Equals(currentFace.Path, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AnimationSafetyException("UnverifiedFacialCue", "This animation needs re-preparing for your current face. Open its … menu and choose \"Revert & Re-Test\".");
                result[resource.GamePath] = new(penumbra.Resolve(resource.GamePath, playerIndex), currentFace.Path,
                    penumbra.Resolve(currentFace.Path, playerIndex), currentFace.Bones, resource.Hash, resource.SkeletonHash);
            }
        }
        return result;
    }

    private Task<T> WithValidatedPlayback<T>((nint Address,int Index) actor, Dictionary<string,string> expected,
        SafetyFile[]? baseline, AnimationCase[] animations, Action requireReady,CancellationToken token,
        Func<ValidatedPlayback,T> commit,bool preview=true,bool requireLoaded=true,bool settle=false)
    {
        void Guard()
        {
            token.ThrowIfCancellationRequested();requireReady();
            if(RequirePlayerIdentity()!=actor||preview&&(!penumbra.IsPreview(token)||!penumbra.IsCurrent(actor.Index)))
                throw new UserNoticeException("Your character or collection changed during the test.");
            ValidateGender(animations);
        }
        return PlaybackReadiness.Run(async()=>
        {
            var capture=await framework.RunOnTick(()=>{Guard();return(Paths:CaptureSafetyPaths(expected,actor.Index,animations),Identity:RenderedModelIdentity());},cancellationToken:token).ConfigureAwait(false);
            var paths=capture.Paths;
            var files=await Task.Run(()=>VerifySafetyFiles(paths,token),token).ConfigureAwait(false);
            if(baseline is not null)VerifyCompatibleSafetyFiles(baseline,files);
            if(settle)await Task.Delay(150,token).ConfigureAwait(false);
            // The resource definitions were read off-thread. Check the current
            // model again on the command's actual framework tick, before commit.
            return await framework.RunOnTick(()=>
            {
                Guard();
                var current=CaptureSafetyPaths(expected,actor.Index,animations);
                if(!SafetyPathsSame(paths,current)||capture.Identity!=RenderedModelIdentity())throw new ModelLoadingException();
                if(requireLoaded&&files.Any(file=>current.Values.Any(p=>SamePath(p.SkeletonPath,file.SkeletonPath)&&p.LoadedBones!=file.Bones)))
                    throw new ModelLoadingException();
                try{return commit(new(current,files));}
                catch(PlaybackResourcesChangedException){throw new ModelLoadingException();}
            },cancellationToken:token).ConfigureAwait(false);
        },()=>Task.Delay(100,token),token);
    }
    private static bool SamePath(string a,string b)=>a.Replace('\\','/').Equals(b.Replace('\\','/'),StringComparison.OrdinalIgnoreCase);
    private static bool SafetyPathsSame(Dictionary<string,SafetyPath> a,Dictionary<string,SafetyPath> b)
        =>a.Count==b.Count&&a.All(pair=>b.TryGetValue(pair.Key,out var current)&&SamePath(pair.Value.AnimationPath,current.AnimationPath)
            &&SamePath(pair.Value.SkeletonPath,current.SkeletonPath)&&SamePath(pair.Value.ResolvedSkeleton,current.ResolvedSkeleton));
    private static void VerifyCompatibleSafetyFiles(SafetyFile[] original,SafetyFile[] current)
    {
        if(original.Length!=current.Length)throw new AnimationSafetyException("ValidatedFileChanged","The selected animation resources changed during testing.");
        foreach(var prior in original)
        {
            // ResolveSklbPath can itself return an override's physical filename.
            // Match the receiving animation route, then verify the new rig's
            // actual bone mapping rather than treating that filename as identity.
            var next=current.FirstOrDefault(c=>SamePath(c.ResourceKey,prior.ResourceKey)&&SamePath(c.AnimationPath,prior.AnimationPath));
            if(next is null||next.AnimationHash!=prior.AnimationHash)
                throw new AnimationSafetyException("ValidatedFileChanged","An animation changed during test setup. No emote was requested.");
            if(!PlaybackSkeletonCompatibility.Compatible(prior.Names,prior.Parents,next.Names,next.Parents))
                throw new AnimationSafetyException("LoadedSkeletonMismatch","The character's new skeleton uses a different bone mapping. No emote was requested.");
        }
    }
    private static bool SafetyFilesSame(SafetyFile[] original,SafetyFile[] current)
        =>original.Length==current.Length&&original.All(a=>current.Any(b=>SamePath(a.ResourceKey,b.ResourceKey)&&SamePath(a.AnimationPath,b.AnimationPath)
            &&a.AnimationHash==b.AnimationHash&&a.Hash==b.Hash&&a.Bones==b.Bones));

    private SafetyFile[] VerifySafetyFiles(Dictionary<string, SafetyPath> paths, CancellationToken token)
    {
        try { return VerifySafetyFilesCore(paths, token); }
        catch (AnimationSafetyException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { throw new AnimationSafetyException("SafetyFileUnavailable", "An animation or receiving skeleton could not be read and verified. No test was started."); }
    }

    private SafetyFile[] VerifySafetyFilesCore(Dictionary<string, SafetyPath> paths, CancellationToken token)
    {
        var checkedRigs = new Dictionary<string, (byte[] Bytes, YasMotionTransfer.FaceRig Rig)>();
        var records = new List<SafetyFile>();
        foreach (var (resourceKey,item) in paths)
        {
            token.ThrowIfCancellationRequested();
            var cacheKey=item.SkeletonPath+"\0"+item.ResolvedSkeleton;
            if (!checkedRigs.TryGetValue(cacheKey, out var reference))
            {
                var bytes = Path.IsPathFullyQualified(item.ResolvedSkeleton)
                    ? ReadSafetyFile(item.ResolvedSkeleton, 2 * 1024 * 1024)
                    : readGameFile(item.ResolvedSkeleton) ?? throw new AnimationSafetyException("MissingReceivingSkeleton", "The receiving skeleton could not be read. No test was started.");
                YasMotionTransfer.FaceRig rig;
                try { rig = PapInspector.ReadSamplingSafetyRig(bytes); }
                catch (InvalidDataException) { throw new AnimationSafetyException("InvalidReceivingSkeleton", "The receiving skeleton could not be verified. No test was started."); }
                PapInspector.ValidateSafetyRig(rig);
                reference = (bytes, rig);
                checkedRigs[cacheKey] = reference;
            }
            // No in-place playback repair: any changed output must pass the normal staged installation transaction.
            var animationBytes = Path.IsPathFullyQualified(item.AnimationPath)
                ? ReadSafetyFile(item.AnimationPath, PapInspector.AnimationEditByteLimit)
                : readGameFile(item.AnimationPath) ?? throw new AnimationSafetyException("MissingFacialCue", "The preserved facial animation could not be read.");
            if (item.RequiredAnimationHash is not null && item.RequiredSkeletonHash is not null)
                FacialCuePreservation.VerifyResource(animationBytes, reference.Bytes, item.RequiredAnimationHash,
                    item.RequiredSkeletonHash, reference.Rig, token);
            PapInspector.PrepareSafeAnimation(animationBytes,
                "BeforePlayback", token, reference.Rig, repair: false);
            records.Add(new(resourceKey,item.SkeletonPath, item.ResolvedSkeleton, ModScanner.Hash(reference.Bytes), reference.Rig.Names.Length,
                item.AnimationPath, ModScanner.Hash(animationBytes),reference.Rig.Names,reference.Rig.Parents));
        }
        return records.ToArray();
    }

    private static byte[] ReadSafetyFile(string path, int maximum)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > maximum) throw new AnimationSafetyException("InspectionLimit", "The safety check file exceeds its inspection limit.");
        var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes); return bytes;
    }

    private void VerifySafetyUnchanged(Dictionary<string, SafetyPath> original, Dictionary<string, SafetyPath> current,
        SafetyFile[] records)
    {
        if (!SafetyPathsSame(original,current))throw new PlaybackResourcesChangedException();
        foreach (var record in records)
            if (current.Values.Any(path => path.SkeletonPath == record.SkeletonPath && path.LoadedBones != record.Bones))
                throw new PlaybackResourcesChangedException();
    }
}
