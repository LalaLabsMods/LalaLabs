using System.Text.Json;
using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class BoneFilterConversion(Func<string, byte[]?> readGameFile,
    Func<byte[], DiagnosticPap, byte[], bool, CancellationToken, (object?[] Poses, int[] Bones)>? sample = null,
    Func<string, bool?>? motionLoop = null)
{
    internal sealed record Bone(string Name, string Label, string Category, bool Identified, bool Animated, string Aliases);
    internal sealed record Catalog(Bone[] Bones, bool HasUnidentifiedBones);
    internal sealed record Compatibility(string? BonesReason, string? LivePoseReason, string? Scope = null);
    private readonly Dictionary<string, string?> compatibilityCache = new(StringComparer.Ordinal);

    internal Compatibility CheckCompatibility(Review review, ReviewTest test, CancellationToken token)
    {
        var combined=false;
        var movement=test.PlaybackAnimations.Any(a=>a.TargetKeys.Any(PapInspector.IsMovementTarget));
        string? Check(bool baseline)
        {
            try
            {
                if (test.PlaybackAnimations.Length == 0) return "Prepare a Lalafell animation before editing it.";
                using var writer = new AutomaticConversion(review.Session, token);
                foreach (var animation in test.PlaybackAnimations)
                foreach (var key in animation.TargetKeys)
                {
                    token.ThrowIfCancellationRequested();
                    var files = ModScanner.Files(review.Session, test.Option);
                    var path = (baseline ? animation.BoneFilter?.Baselines.GetValueOrDefault(key)?.Path : null)
                        ?? files[key]?.GetValue<string>() ?? throw new InvalidDataException("This animation has no prepared Lalafell mapping.");
                    var clip = Read(writer.ReadPreparedAsset(path), key, baseline ? animation.BoneFilter?.Trials ?? animation.PapTrials : animation.PapTrials,token);
                    if (clip.Movement) continue; // Read validates every movement clip.
                    combined |= clip.Container is not null;
                    var cacheKey = $"{clip.Info.FileHash}:{clip.Rig.Hash}:{clip.Face}:{sample is not null}";
                    string? reason;
                    lock (compatibilityCache)
                    {
                        if (compatibilityCache.TryGetValue(cacheKey, out reason))
                        { if (reason is not null) return reason; continue; }
                    }
                    try
                    {
                        if (sample is null && clip.Info.Motions[0].Codec != "hkaInterleavedUncompressedAnimation")
                            throw new InvalidDataException("Compressed animation sampling is unavailable.");
                        _ = PapInspector.EditingFrameCount(clip.Bytes, clip.Info, clip.Rig, clip.Face, token);
                        reason = null;
                    }
                    catch (InvalidDataException ex) { reason = EditingReason(ex.Message); }
                    lock (compatibilityCache)
                    {
                        if (compatibilityCache.Count >= 128) compatibilityCache.Clear();
                        compatibilityCache[cacheKey] = reason;
                    }
                    if (reason is not null) return reason;
                }
                return null;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or InvalidOperationException)
            { return EditingReason(ex.Message); }
        }
        var bones = Check(true);
        var live = movement ? "LivePose is unavailable for movement animations. Use Bone Filters and walk or run to test the result."
            : test.PlaybackAnimations.Any(a => !ExpressionConversion.IsBody(a))
            ? "LivePose modification supports body animations only. Facial animations are excluded." : Check(false);
        return new(bones, live,movement ? "Bone filters apply across all supported movement clips." : combined ? "Edits affect the main animation clip only. Other clips remain unchanged." : null);
    }

    internal static T ForEditor<T>(bool livePose, Func<T> action)
    {
        try { return action(); }
        catch (InvalidDataException ex)
        { throw new InvalidDataException($"{(livePose ? "LivePose modification" : "Bone Filters")}: {EditingReason(ex.Message)}", ex); }
    }

    private static string EditingReason(string message)
    {
        if (message.Contains("schema", StringComparison.OrdinalIgnoreCase))
            return "This animation uses a compression layout that has not been validated for editing yet.";
        if (message.Contains("predictive", StringComparison.OrdinalIgnoreCase))
            return "This predictive-compressed animation cannot be decoded safely with the available reference skeleton.";
        if (message.Contains("spline", StringComparison.OrdinalIgnoreCase))
            return "This spline-compressed animation uses unsupported data or timing and cannot be edited safely yet.";
        return message;
    }
    private sealed record Clip(byte[] Bytes, byte[] Skeleton, YasMotionTransfer.FaceRig Rig, DiagnosticPap Info, bool Face,
        byte[]? Container=null,int MainClip=0, bool CompactBodyReference=false, byte[]? Original=null, bool Movement=false)
    {
        internal byte[] WholeBytes => Container ?? Original ?? Bytes;
    }
    private static byte[] MergeEditedClip(Clip clip,byte[] edited,CancellationToken token)
        => clip.Container is null ? edited : PapInspector.MergeCombinedEditing(clip.Container,clip.MainClip,edited,token);
    private sealed record NamesFile(string Source, Dictionary<string, string> Names,
        Dictionary<string, string>? Aliases = null, Dictionary<string, string[]>? Categories = null);
    private static readonly Lazy<NamesFile> NameData = new(() =>
    {
        using var stream = typeof(BoneFilterConversion).Assembly.GetManifestResourceStream("LalaLabs.BoneNames.json")!;
        return JsonSerializer.Deserialize<NamesFile>(stream)!;
    });

    internal static void RestoreUnfiltered(Review review)
    {
        var checkedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, animation) in review.Rows)
        {
            if (animation.SafetyBlocked || animation.DisabledLalafell is not null || animation.BoneFilter is not { Outputs.Count: > 0 } state) continue;
            var files = ModScanner.Files(review.Session, option);
            if (!state.Outputs.All(output => files[output.Key]?.GetValue<string>() == output.Value)) continue;
            if (!state.Outputs.Keys.ToHashSet().SetEquals(state.Baselines.Keys)) throw new InvalidDataException("The unfiltered animation baseline is incomplete.");
            foreach (var baseline in state.Baselines.Values)
            {
                var path = SampleCollector.ResolveLocalPap(review.Session.Directory, baseline.Path);
                if (!checkedHashes.TryGetValue(path, out var hash))
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > PapInspector.AnimationEditByteLimit) throw new InvalidDataException("The unfiltered animation exceeds the size limit.");
                    checkedHashes[path] = hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                }
                if (hash != baseline.Hash) throw new InvalidDataException("The unfiltered animation changed. Restore the original mod before editing its filters.");
            }
            foreach (var (key, baseline) in state.Baselines) files[key] = baseline.Path;
            animation.PapTrials = state.Trials;
            animation.PreparedTargetHashes = state.PreparedHashes;
            animation.ExistingTrial = state.ExistingTrial;
            animation.PapContentFingerprint = state.Fingerprint;
        }
    }

    internal Bone[] List(Review review, ReviewTest test, CancellationToken token, bool unfiltered = true)
        => InspectCatalog(review, test, token, unfiltered).Bones;

    internal Catalog InspectCatalog(Review review, ReviewTest test, CancellationToken token, bool unfiltered = true)
    {
        var unidentified = false;
        var identified = new HashSet<string>(StringComparer.Ordinal);
        var animated = new HashSet<string>(StringComparer.Ordinal);
        using var writer = new AutomaticConversion(review.Session, token);
        foreach (var animation in test.PlaybackAnimations)
        foreach (var key in animation.TargetKeys)
        {
            token.ThrowIfCancellationRequested();
            var files = ModScanner.Files(review.Session, test.Option);
            var path = (unfiltered ? animation.BoneFilter?.Baselines.GetValueOrDefault(key)?.Path : null) ?? files[key]?.GetValue<string>()
                ?? throw new InvalidDataException("This animation has no prepared Lalafell mapping.");
            var clip = Read(writer.ReadPreparedAsset(path), key, unfiltered ? animation.BoneFilter?.Trials ?? animation.PapTrials : animation.PapTrials,token);
            identified.UnionWith(clip.Rig.Names);
            foreach (var index in clip.Info.Motions.SelectMany(m=>m.TrackToBone).Distinct())
            {
                if (index >= clip.Rig.Names.Length) { unidentified = true; continue; }
                var name = clip.Rig.Names[index];
                animated.Add(name);
            }
        }
        if (animated.Count == 0) throw new InvalidDataException("No editable animation bones were found.");
        var bones = NameData.Value.Names.Keys.Concat(identified).Distinct(StringComparer.Ordinal).Select(name =>
        {
            var label = NameData.Value.Names.GetValueOrDefault(name) ?? $"Additional bone ({name})";
            return new Bone(name, label, Category(name, label, name.StartsWith("j_f_", StringComparison.Ordinal)),
                identified.Contains(name), animated.Contains(name), NameData.Value.Aliases?.GetValueOrDefault(name) ?? "");
        });
        return new(bones.OrderBy(bone => bone.Category).ThenBy(bone => bone.Label).ToArray(), unidentified);
    }

    internal static bool MatchesSearch(Bone bone, string query)
    {
        var searchable = $"{bone.Label} {bone.Name} {bone.Category} {bone.Aliases}";
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(term => searchable.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    internal static readonly string[] Regions = ["All", "Body", "Arms", "Hands", "Legs", "Head & Face", "Hair & Ears", "Tail", "Clothing", "Other"];

    internal static string Region(Bone bone)
    {
        var name = bone.Name.ToLowerInvariant();
        var label = bone.Label.ToLowerInvariant();
        if (bone.Category is "Clothes" or "Clothing") return "Clothing";
        if (bone.Category is "Hair" or "Ears" || label.Contains("hair") || label.StartsWith("ear") || label.Contains(" ear")) return "Hair & Ears";
        if (bone.Category == "Tail" || name.Contains("sippo") || name.Contains("sipo") || label.Contains("tail")) return "Tail";
        if (name.StartsWith("j_f_") || name.StartsWith("j_ago") || name.StartsWith("j_kao") || name.StartsWith("j_kubi")
            || bone.Category is "Head" or "Head and neck" or "Eyes" or "Jaw" or "Lips" or "Face" or "Legacy" or "EX"
            || bone.Category.StartsWith("Face ·")) return "Head & Face";
        if (bone.Category is "Hands" or "Hands and fingers" || label.Contains("finger") || label.Contains("thumb") || label.Contains("hand")) return "Hands";
        if (bone.Category is "Legs" or "Legs and feet" || label.Contains("leg") || label.Contains("knee") || label.Contains("foot") || label.Contains("toe") || label.Contains("ankle")) return "Legs";
        if (bone.Category == "Arms and shoulders" || label.Contains("arm") || label.Contains("shoulder") || label.Contains("elbow") || label.Contains("wrist") || label.Contains("clavicle")) return "Arms";
        if (bone.Category == "Body" || name is "n_root" or "n_hara" or "j_kosi" || name.StartsWith("j_sebo_") || name.StartsWith("j_mune_")) return "Body";
        return "Other";
    }

    private static string Category(string name, string label, bool face)
    {
        var match = NameData.Value.Categories?.SelectMany(category => category.Value.Select(prefix => (Category: category.Key, Prefix: prefix)))
            .Where(item => name.StartsWith(item.Prefix, StringComparison.Ordinal)).OrderByDescending(item => item.Prefix.Length).FirstOrDefault();
        if (match is { Prefix.Length: > 0 }) return match.Value.Category;
        var text = label.ToLowerInvariant();
        if (face) return name.Contains("eye") || name.Contains("mab") ? "Face · Eyes"
            : PapInspector.IsMouthBone(name) ? "Face · Mouth and jaw" : "Face · Other";
        if (text.Contains("finger") || text.Contains("thumb") || text.Contains("hand") || name.Contains("te_") || name.Contains("yubi")
            || name.StartsWith("j_hito_") || name.StartsWith("j_naka_") || name.StartsWith("j_kusu_") || name.StartsWith("j_ko_") || name.StartsWith("j_oya_")) return "Hands and fingers";
        if (text.Contains("ear") || text.Contains("tail") || name.Contains("sipo")) return "Ears and tail";
        if (text.Contains("hair") || name.Contains("kami")) return "Hair";
        if (text.Contains("arm") || text.Contains("shoulder") || text.Contains("elbow") || text.Contains("wrist") || name.Contains("ude")) return "Arms and shoulders";
        if (text.Contains("leg") || text.Contains("knee") || text.Contains("foot") || text.Contains("toe") || text.Contains("ankle")) return "Legs and feet";
        if (name.Contains("buki") || text.Contains("weapon") || text.Contains("holster") || text.Contains("sheathe")) return "Weapons and attachments";
        if (text.Contains("skirt") || text.Contains("cloth") || name.Contains("suso")) return "Clothing";
        if (name.Contains("kao") || text.Contains("head") || text.Contains("neck") || name.Contains("ago")) return "Head and neck";
        return "Body and other";
    }

    private Clip Read(byte[] bytes, string target, IReadOnlyList<PapTrialReport>? trials,CancellationToken token=default)
    {
        if (bytes.Length > PapInspector.AnimationEditByteLimit) throw new InvalidDataException("This animation exceeds the editing size limit.");
        var info = PapInspector.InspectDiagnostic(bytes, PapInspector.AnimationEditValueLimit, allowPredictivePadding: true);
        if (info.ModelType != 0 || info.Variant != 0)
            throw new InvalidDataException("Only character body and face animations can be edited here. Creature and prop animations are excluded.");
        var wholeHash=info.FileHash;
        var convertedWhole=info.DeclaredModel=="C0101" && trials?.Any(t=>t.PreparedHash==wholeHash&&t.PreparedModel=="C0101"
            && t.Method is "RetargetBody" or "RetargetCompressed" or "RetargetUncompressed" or "RetargetNofflebones" or "BodyNormalisation")==true;
        if (PapInspector.IsMovementTarget(target)
            && (info.PapAnimationCount != 1 || info.Motions.Count != 1 || info.Motions[0].Blend != 0))
        {
            if (info.Motions.Count == 0 || info.Motions.Count != info.PapAnimationCount
                || info.Status.StartsWith("Disk motion inspection unavailable:",StringComparison.Ordinal))
                throw new InvalidDataException($"Movement PAP inspection is incomplete ({info.Motions.Count} of {info.PapAnimationCount} clips). {info.Status}");
            if (!Regex.IsMatch(info.DeclaredModel,@"^C\d{4}$"))
                throw new InvalidDataException("The movement PAP does not identify a character reference model.");
            var modelCode=info.DeclaredModel.ToLowerInvariant();
            var movementSkeleton=convertedWhole?[]:readGameFile($"chara/human/{modelCode}/skeleton/base/b0001/skl_{modelCode}b0001.sklb")
                ?? throw new InvalidDataException("The movement animation's reference skeleton is unavailable.");
            var movementRig=convertedWhole?YasMotionTransfer.ConvertedBodyRig():PapInspector.ReadEditingRig(movementSkeleton,info.Motions[0].Binding,info.DeclaredModel);
            foreach(var binding in info.Motions.Select(m=>m.Binding).Distinct(StringComparer.Ordinal).Skip(1))
            {
                token.ThrowIfCancellationRequested();
                if(convertedWhole)throw new InvalidDataException("Converted movement clips use inconsistent reference bindings.");
                var other=PapInspector.ReadEditingRig(movementSkeleton,binding,info.DeclaredModel);
                if (!movementRig.Names.SequenceEqual(other.Names) || !movementRig.Parents.SequenceEqual(other.Parents)
                    || !movementRig.Rest.SelectMany(p=>p).SequenceEqual(other.Rest.SelectMany(p=>p)))
                    throw new InvalidDataException("Movement clips resolve to different bone layouts. Filtering them together is unavailable.");
            }
            _=PapInspector.FilterMovementBones(bytes,movementRig,new HashSet<string>(),BoneFilterMode.RemoveAnimation,token);
            return new(bytes,movementSkeleton,movementRig,info,false,Movement:true);
        }
        byte[]? container=null; var mainClip=0;
        if (info.PapAnimationCount != 1 || info.Motions.Count != 1)
        {
            if(!ModScanner.Normalize(target).Contains("/animation/a",StringComparison.Ordinal))
                throw new InvalidDataException("Combined facial animation clips cannot currently be edited.");
            var selected=PapInspector.PrepareCombinedEditing(bytes,token);
            container=bytes; mainClip=selected.Index; bytes=selected.Source;
            info=PapInspector.InspectDiagnostic(bytes,PapInspector.AnimationEditValueLimit);
        }
        if (info.Motions[0].Blend != 0)
            throw new InvalidDataException("This is an additive animation layered over another pose. Editing additive clips is not supported yet.");
        if (info.Motions[0].Codec is not ("hkaInterleavedUncompressedAnimation" or "hkaPredictiveCompressedAnimation" or "hkaSplineCompressedAnimation" or "hkaQuantizedAnimation"))
            throw new InvalidDataException("This animation's compression format is not supported for editing yet.");
        var match = Regex.Match(ModScanner.Normalize(target), @"/animation/(?<part>[af]\d{4})/");
        if (!match.Success || !Regex.IsMatch(info.DeclaredModel, @"^C\d{4}$")) throw new InvalidDataException("The animation skeleton could not be identified.");
        var face = match.Groups["part"].Value.StartsWith('f');
        byte[]? originalQuantized = null;
        var quantizedBody = !face && PapInspector.IsCompactQuantizedEditing(info);
        if (info.Motions[0].Codec == "hkaQuantizedAnimation")
        {
            if (!quantizedBody) throw new InvalidDataException("This quantized animation layout has not been validated for editing yet.");
            originalQuantized = bytes;
            bytes = PapInspector.DecodeCompactQuantizedEditing(bytes,token);
            info = PapInspector.InspectDiagnostic(bytes,PapInspector.AnimationEditValueLimit);
        }
        var part = face ? match.Groups["part"].Value : "b0001";
        var model = info.DeclaredModel.ToLowerInvariant();
        var path = $"chara/human/{model}/skeleton/{(face ? "face" : "base")}/{part}/skl_{model}{part}.sklb";
        // These conversion methods write tracks using the embedded C0101 reference.
        // The PAP model code alone does not establish that same bone layout.
        var convertedBody = !face && info.DeclaredModel == "C0101"
            && info.Motions[0].Codec == "hkaInterleavedUncompressedAnimation"
            && trials?.Any(trial => trial.PreparedHash == wholeHash && trial.PreparedModel == "C0101"
                && trial.Method is "RetargetBody" or "RetargetCompressed" or "RetargetUncompressed" or "RetargetNofflebones" or "BodyNormalisation") == true;
        var compactBody = !face && PapInspector.IsCompactBodyEditing(info);
        if (compactBody) _ = PapInspector.PrepareCompactBodyEditing(bytes, token);
        var retainedCompactBody = !face && info.DeclaredModel is "C0101" or "C0801"
            && info.Motions[0].Codec == "hkaInterleavedUncompressedAnimation"
            && trials?.Any(t => t.PreparedHash == info.FileHash && t.PreparedModel == info.DeclaredModel
                && t.DetectedProfile == $"Compact{info.DeclaredModel}Editing") == true;
        var uncompressedCompactBody = !face && !retainedCompactBody && PapInspector.IsCompactC0801UncompressedEditing(info);
        if (uncompressedCompactBody) PapInspector.ValidateCompactC0801UncompressedEditing(bytes, token);
        var skeleton = compactBody ? PapInspector.ReadCompactBodySamplingSkeleton(info.DeclaredModel) : convertedBody || retainedCompactBody || quantizedBody || uncompressedCompactBody ? [] : readGameFile(path)
            ?? throw new InvalidDataException("The animation's reference skeleton is unavailable.");
        if (!convertedBody && !compactBody && !retainedCompactBody && !quantizedBody && !uncompressedCompactBody) skeleton = PapInspector.PrepareEditingSkeleton(skeleton, info.Motions[0].Binding, info.DeclaredModel);
        var rig = compactBody || retainedCompactBody || quantizedBody || uncompressedCompactBody ? PapInspector.CompactBodyEditingRig(info.DeclaredModel)
            : convertedBody ? YasMotionTransfer.ConvertedBodyRig() : PapInspector.ReadEditingRig(skeleton, info.Motions[0].Binding, info.DeclaredModel);
        if (info.Motions[0].TrackToBone.Any(bone => bone < 0))
            throw new InvalidDataException("The animation contains invalid bone bindings.");
        if (info.Motions[0].Codec != "hkaInterleavedUncompressedAnimation" && info.Motions[0].TrackToBone.Any(bone => bone >= rig.Names.Length))
            throw new InvalidDataException("This compressed animation needs its full custom skeleton before its bone tracks can be sampled safely.");
        return new(bytes, skeleton, rig, info, face,container,mainClip,compactBody || retainedCompactBody || quantizedBody || uncompressedCompactBody,originalQuantized);
    }

    // Preserve the verified layout across save/reopen and subsequent edits.
    // Bind it to the output hash rather than inferring it from a model code.
    private static void RetainCompactBodyReference(AnimationCase animation, IReadOnlySet<string> outputHashes)
    {
        if (animation.PapTrials is null || outputHashes.Count == 0) return;
        animation.PapTrials = animation.PapTrials.Select(trial => outputHashes.Contains(trial.PreparedHash)
            ? trial with { DetectedProfile = $"Compact{trial.PreparedModel}Editing" } : trial).ToList();
    }

    internal Conversion Change(Review current, ReviewTest test, IEnumerable<string> names, BoneFilterMode mode, CancellationToken token)
    {
        if (!Enum.IsDefined(mode)) throw new InvalidDataException("Unknown bone-filter behaviour.");
        var selected = names.Distinct(StringComparer.Ordinal).ToList();
        if(selected.Count>0)
        {
            var available = List(current, test, token).Where(bone => bone.Identified).Select(bone => bone.Name).ToHashSet(StringComparer.Ordinal);
            if (selected.Any(name => !available.Contains(name))) throw new InvalidDataException("A selected bone is not part of this animation.");
        }
        var review = ExpressStore.Copy(current);
        RestoreUnfiltered(review);
        var ids = test.PlaybackAnimations.Select(animation => animation.Id).ToHashSet();
        var option = review.Session.Options.Single(option => option.Id == test.Option.Id);
        foreach (var animation in option.Animations.Where(animation => ids.Contains(animation.Id)))
        {
            if (selected.Count == 0) animation.BoneFilter = null;
            else animation.BoneFilter = new() { Bones = selected.ToList(), Mode = mode };
            animation.Feedback = AnimationFeedback.NotTested;
        }
        var conversion = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
        foreach (var animation in test.PlaybackAnimations)
            if (animation.BoneFilter is { } prior)
                foreach (var baseline in prior.Baselines.Values)
                    conversion.Writer.TrackFaceSource(SampleCollector.ResolveLocalPap(review.Session.Directory, baseline.Path), baseline.Hash);
        Reapply(conversion, token);
        foreach (var (tailOption, tailAnimation) in conversion.Review.Rows.Where(r => r.Option.Id == option.Id && ids.Contains(r.Animation.Id)
            && r.Animation.TailMovement is not null && r.Animation.BoneFilter is null))
            ReapplyTailAfterFilters(conversion, tailOption, tailAnimation, token);
        LinkedGenderPolicy.ClearResolvedNotices(option, option.Animations.Where(a => ids.Contains(a.Id)));
        return conversion;
        }
        catch { conversion.Writer.Dispose();throw; }
    }

    internal void Reapply(Conversion conversion, CancellationToken token)
    {
        foreach (var (option, animation) in conversion.Review.Rows)
        {
            if (animation.DisabledLalafell is not null || !ReviewTest.HasPlaybackMapping(animation)
                || animation.BoneFilter is not { Bones.Count: > 0 } state) continue;
            var files = ModScanner.Files(conversion.Review.Session, option);
            if (state.Outputs.Count > 0 && state.Outputs.All(output => files[output.Key]?.GetValue<string>() == output.Value)) continue;
            var replacements = new Dictionary<string, byte[]>();
            var baselines = new Dictionary<string, BoneFilterBaseline>();
            var compactOutputs = new HashSet<string>(StringComparer.Ordinal);
            var mappedSelection = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in animation.TargetKeys)
            {
                token.ThrowIfCancellationRequested();
                var path = files[key]?.GetValue<string>() ?? throw new InvalidDataException("The animation mapping is missing.");
                var clip = Read(conversion.Writer.ReadPreparedAsset(path), key, animation.PapTrials,token);
                var selected = state.Bones.Where(clip.Rig.Names.Contains).ToHashSet(StringComparer.Ordinal);
                mappedSelection.UnionWith(selected);
                (object?[] Poses, int[] Bones)? sampled = !clip.Movement && clip.Info.Motions[0].Codec != "hkaInterleavedUncompressedAnimation"
                    ? sample?.Invoke(clip.Bytes, clip.Info, clip.Skeleton, clip.Face, token)
                        ?? throw new InvalidDataException("Compressed animation bone sampling is unavailable.") : null;
                replacements[key] = clip.Movement ? PapInspector.FilterMovementBones(clip.Bytes,clip.Rig,selected,state.Mode,token)
                    : MergeEditedClip(clip,PapInspector.FilterAnimationBones(clip.Bytes, clip.Rig, selected, state.Mode, sampled?.Poses, sampled?.Bones),token);
                if (clip.CompactBodyReference) compactOutputs.Add(ModScanner.Hash(replacements[key]));
                var hash = ModScanner.Hash(clip.WholeBytes);
                baselines[key] = new(path, hash);
                // Facial routing can supply an unfiltered body staged by this
                // same transaction. It has no on-disk path until commit.
                if (!conversion.Writer.PreparedAssetPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    conversion.Writer.TrackFaceSource(SampleCollector.ResolveLocalPap(conversion.Review.Session.Directory, path), hash);
            }
            if(state.Bones.Any(bone=>!mappedSelection.Contains(bone)))
                throw new UserNoticeException("Some saved bone filters are unavailable in the current animation skeleton. Reopen Bone Filters before applying changes.");
            state.Baselines = baselines;
            state.Trials = animation.PapTrials;
            state.PreparedHashes = animation.PreparedTargetHashes;
            state.ExistingTrial = animation.ExistingTrial;
            state.Fingerprint = animation.PapContentFingerprint;
            conversion.Writer.PrepareAssets(option, animation, conversion.Review.History.Single(history => history.OptionId == option.Id),
                replacements, "BoneFilter", preserveBody: true);
            RetainCompactBodyReference(animation, compactOutputs);
            state.Outputs = animation.TargetKeys.ToDictionary(key => key, key => files[key]!.GetValue<string>());
            if (!state.Bones.Any(PapInspector.TailBoneNames.Contains)) ReapplyTailAfterFilters(conversion, option, animation, token);
        }
    }
}
