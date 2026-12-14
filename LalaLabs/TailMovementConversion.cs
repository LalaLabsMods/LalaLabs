using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class BoneFilterConversion
{
    internal sealed record TailSelection(LivePosePreviewStore.EditedAnimation[] Rows, TailMovementSettings Settings, bool CanRestore, bool StartupUnchanged = false);

    internal static bool HasAmbiguousTailStartup(Review current,ReviewTest selected)
    {
        var choices=LivePoseConnections.Find(current,selected,includeLinked:true);
        return selected.PlaybackAnimations.SelectMany(a=>a.TargetKeys).All(k=>ModScanner.Normalize(k).EndsWith("_loop.pap",StringComparison.Ordinal))
            && choices.Length>1 && LivePoseConnections.Match(current,selected,choices)<0;
    }

    internal static LivePosePreviewStore.EditedAnimation[] TailTargets(Review current, ReviewTest selected,string feature="tail movement")
    {
        var tests = new List<ReviewTest> { selected };
        if (current.Session.GenderSettings is { LinkVersions: true, Male: true, Female: true }
            && selected.Animations.Any(a => a.LinkedGender == true))
            tests.AddRange(selected.Versions.Where(a => a.LinkedGender == true && ReviewTest.HasPlaybackMapping(a))
                .Select(a => new ReviewTest(selected.Option, [a])));
        var rows = tests.SelectMany(t => t.PlaybackAnimations.Select(a => new LivePosePreviewStore.EditedAnimation(t.Option.Id, a.Id))).ToHashSet();
        foreach (var test in tests.ToArray())
        {
            var choices = LivePoseConnections.Find(current, test, includeLinked: true);
            if (choices.Length == 0) continue;
            var matched = LivePoseConnections.Match(current, test, choices);
            if (matched < 0)
            {
                // A loop can be edited independently. An ambiguous optional
                // startup must not block it or cause an unrelated option edit.
                // Starting from a startup still requires an unambiguous loop.
                if (test.PlaybackAnimations.SelectMany(a=>a.TargetKeys).All(k=>ModScanner.Normalize(k).EndsWith("_loop.pap",StringComparison.Ordinal))) continue;
                throw new UserNoticeException($"More than one startup or loop matches this animation. Its connected {feature} cannot be chosen safely yet.");
            }
            rows.Add(new(choices[matched].Option, choices[matched].Animation));
        }
        if (rows.Count == 0) throw new UserNoticeException($"Prepare a body animation before adding {feature}.");
        return rows.OrderBy(r => r.Option).ThenBy(r => r.Animation).ToArray();
    }

    internal TailSelection InspectTail(Review current, ReviewTest selected, CancellationToken token)
    {
        var rows = TailTargets(current, selected);
        using var writer = new AutomaticConversion(current.Session, token);
        foreach (var row in rows)
        {
            var option = current.Session.Options.Single(o => o.Id == row.Option);
            var animation = option.Animations.Single(a => a.Id == row.Animation);
            CheckTailRow(animation);
            PlaybackRedirects.VerifyFiles(current.Session, option, [animation], token);
            foreach (var key in animation.TargetKeys)
            {
                token.ThrowIfCancellationRequested();
                var clip = Read(writer.ReadPreparedAsset(ModScanner.Files(current.Session, option)[key]!.GetValue<string>()), key, animation.PapTrials, token);
                _ = PapInspector.TailBones(clip.Rig);
                if (clip.Face || clip.Movement) throw new UserNoticeException("Tail movement supports body emotes and poses only.");
                _ = PapInspector.EditingFrameCount(clip.Bytes, clip.Info, clip.Rig, false, token);
                if (sample is null && clip.Info.Motions[0].Codec != "hkaInterleavedUncompressedAnimation")
                    throw new UserNoticeException("Compressed animation sampling is unavailable.");
            }
        }
        var states = rows.Select(r => current.Session.Options.Single(o => o.Id == r.Option).Animations.Single(a => a.Id == r.Animation).TailMovement).ToArray();
        return new(rows, states.FirstOrDefault(s => s is not null)?.Settings ?? new(), states.Any(s => s is not null), HasAmbiguousTailStartup(current,selected));
    }
    private static void CheckTailRow(AnimationCase animation)
    {
        if (!ExpressionConversion.IsBody(animation) || !ReviewTest.HasPlaybackMapping(animation) || animation.SafetyBlocked || animation.BlockReason is not null
            || animation.TargetKeys.Any(PapInspector.IsMovementTarget))
            throw new UserNoticeException("Select a prepared body emote or pose to adjust its tail.");
        if (animation.BoneFilter?.Bones.Any(PapInspector.TailBoneNames.Contains) == true)
            throw new UserNoticeException("Remove the filters on tail bones before adding tail movement.");
    }
    private sealed record TailWork(TestOption Option, AnimationCase Animation, string Key, Clip Clip,
        (object?[] Poses, int[] Bones)? Samples, TailMotionSnapshot Original);

    private bool TailLoops(Clip clip, string key)
    {
        var name = clip.Bytes.AsSpan(clip.Info.InfoOffset, 32);
        var end = name.IndexOf((byte)0);
        if (end > 0 && motionLoop?.Invoke(System.Text.Encoding.UTF8.GetString(name[..end])) is { } loop) return loop;
        // Unknown custom motion names have no game-sheet entry. Keep the
        // conventional pose fallback; otherwise ease safely at both endpoints.
        return ModScanner.Normalize(key).EndsWith("_loop.pap", StringComparison.Ordinal);
    }

    internal static (TestOption Option, AnimationCase Animation)? TailCounterpart(Review review, TestOption option, AnimationCase animation, string key,
        LivePosePreviewStore.EditedAnimation[]? selectedRows = null)
    {
        // Only startup generation needs the loop's endpoint. A shared startup
        // must not search all alternative idles again after a pair was selected.
        if (!ModScanner.Normalize(key).EndsWith("_start.pap",StringComparison.Ordinal)) return null;
        var counterpart = LivePoseConnections.Counterpart(key);
        if (counterpart is null) return null;
        if (animation.TargetKeys.Any(k => ModScanner.Normalize(k) == counterpart)) return (option, animation);
        var test = new ReviewTest(option, [animation]);
        var choices = LivePoseConnections.Find(review, test, includeLinked: true);
        if (selectedRows is not null)
            choices = choices.Where(c => selectedRows.Contains(new(c.Option,c.Animation))).ToArray();
        else if (animation.TailMovement?.Connections.TryGetValue(key,out var saved) == true)
        {
            var chosen = choices.SingleOrDefault(c => c.Option == saved.Option && c.Animation == saved.Animation);
            if (chosen is null) throw new UserNoticeException("The saved tail startup/loop connection has changed. Reopen Tail Movement from the idle animation to select it again.");
            choices = [chosen];
        }
        if (choices.Length == 0) return null;
        var match = LivePoseConnections.Match(review, test, choices);
        if (match < 0) throw new UserNoticeException("More than one startup or loop matches this animation. Its connected tail movement cannot be chosen safely yet.");
        var owner = review.Session.Options.Single(o => o.Id == choices[match].Option);
        return (owner, owner.Animations.Single(a => a.Id == choices[match].Animation));
    }

    private void ReapplyTailAfterFilters(Conversion conversion, TestOption option, AnimationCase animation, CancellationToken token)
    {
        if (animation.TailMovement is not { } state) return;
        var replacements = new Dictionary<string, byte[]>(); var compact = new HashSet<string>();
        var files = ModScanner.Files(conversion.Review.Session, option);
        foreach (var key in animation.TargetKeys)
        {
            token.ThrowIfCancellationRequested();
            if (!state.Originals.TryGetValue(key, out var original))
                throw new UserNoticeException("The saved tail movement is incomplete. Restore this animation before changing its filters.");
            var clip = Read(conversion.Writer.ReadPreparedAsset(files[key]!.GetValue<string>()), key, animation.PapTrials, token);
            if (clip.Info.Motions[0].Codec != "hkaInterleavedUncompressedAnimation")
                throw new UserNoticeException("Reopen Tail Movement before filtering this compressed animation.");
            var counterpart = LivePoseConnections.Counterpart(key);
            var other = TailCounterpart(conversion.Review, option, animation, key);
            var loop = other?.Animation.TailMovement?.Originals.FirstOrDefault(p => ModScanner.Normalize(p.Key) == counterpart).Value;
            var startup = key.EndsWith("_start.pap", StringComparison.OrdinalIgnoreCase) && loop is not null;
            replacements[key] = MergeEditedClip(clip, PapInspector.ApplyTailMovement(clip.Bytes, clip.Rig, original, state.Settings,
                TailLoops(clip, key), startup ? loop!.Duration : 0, startup,
                startup ? loop : null, token: token), token);
            if (clip.CompactBodyReference) compact.Add(ModScanner.Hash(replacements[key]));
        }
        conversion.Writer.PrepareAssets(option, animation, conversion.Review.History.Single(h => h.OptionId == option.Id), replacements, "TailMovement", preserveBody: true);
        if (animation.BlockReason is not null) throw new UserNoticeException("The tail movement did not pass safety checks. No filters were applied.");
        RetainCompactBodyReference(animation, compact);
        if (animation.BoneFilter is { } filter) filter.Outputs = animation.TargetKeys.ToDictionary(k => k, k => files[k]!.GetValue<string>());
    }

    internal Conversion ChangeTail(Review current, LivePosePreviewStore.EditedAnimation[] rows, TailMovementSettings? settings, CancellationToken token)
    {
        settings?.Validate();
        var review = ExpressStore.Copy(current);
        var result = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
            var work = new List<TailWork>();
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                var sourceOption = current.Session.Options.Single(o => o.Id == row.Option);
                var source = sourceOption.Animations.Single(a => a.Id == row.Animation);
                if (settings is null && source.TailMovement is null) continue;
                CheckTailRow(source);
                PlaybackRedirects.VerifyFiles(current.Session, sourceOption, [source], token);
                var option = review.Session.Options.Single(o => o.Id == row.Option);
                var animation = option.Animations.Single(a => a.Id == row.Animation);
                foreach (var key in animation.TargetKeys)
                {
                    var path = ModScanner.Files(review.Session, option)[key]!.GetValue<string>();
                    var clip = Read(result.Writer.ReadPreparedAsset(path), key, animation.PapTrials, token);
                    if (clip.Face || clip.Movement) throw new UserNoticeException("Only body emotes and poses can receive tail movement.");
                    _ = PapInspector.TailBones(clip.Rig);
                    _ = PapInspector.EditingFrameCount(clip.Bytes, clip.Info, clip.Rig, false, token);
                    (object?[] Poses, int[] Bones)? samples = clip.Info.Motions[0].Codec == "hkaInterleavedUncompressedAnimation" ? null
                        : sample?.Invoke(clip.Bytes, clip.Info, clip.Skeleton, false, token)
                            ?? throw new UserNoticeException("Compressed animation sampling is unavailable.");
                    var original = animation.TailMovement?.Originals.GetValueOrDefault(key)
                        ?? PapInspector.CaptureTailMotion(clip.Bytes, clip.Rig, samples?.Poses, samples?.Bones);
                    work.Add(new(option, animation, key, clip, samples, original));
                }
            }
            if (work.Count == 0) throw new UserNoticeException("No saved tail movement was found to restore.");
            foreach (var group in work.GroupBy(w => (w.Option.Id, w.Animation.Id)))
            {
                var first = group.First(); var replacements = new Dictionary<string, byte[]>(); var compact = new HashSet<string>();
                var originals = new Dictionary<string, TailMotionSnapshot>();
                var connections = new Dictionary<string, TailMovementConnection>();
                foreach (var item in group)
                {
                    var counterpart = LivePoseConnections.Counterpart(item.Key);
                    var matched = TailCounterpart(review, item.Option, item.Animation, item.Key, rows);
                    var other = work.SingleOrDefault(w => matched is { } pair && w.Option.Id == pair.Option.Id
                        && w.Animation.Id == pair.Animation.Id && ModScanner.Normalize(w.Key) == counterpart);
                    var startup = ModScanner.Normalize(item.Key).EndsWith("_start.pap") && other is not null;
                    if (startup) connections[item.Key] = new(other!.Option.Id,other.Animation.Id);
                    var looping = TailLoops(item.Clip, item.Key);
                    var edited = PapInspector.ApplyTailMovement(item.Clip.Bytes, item.Clip.Rig, item.Original, settings, looping,
                        startup ? other!.Clip.Info.Motions[0].Duration : 0, startup, startup ? other!.Original : null,
                        item.Samples?.Poses, item.Samples?.Bones, token);
                    replacements[item.Key] = MergeEditedClip(item.Clip, edited, token);
                    originals[item.Key] = item.Original;
                    if (item.Clip.CompactBodyReference) compact.Add(ModScanner.Hash(replacements[item.Key]));
                }
                result.Writer.PrepareAssets(first.Option, first.Animation, review.History.Single(h => h.OptionId == first.Option.Id),
                    replacements, settings is null ? "RestoreTailMovement" : "TailMovement", preserveBody: true);
                if (first.Animation.SafetyBlocked || first.Animation.BlockReason is not null)
                    throw new UserNoticeException("The tail adjustment did not pass animation safety checks. Nothing was applied.");
                RetainCompactBodyReference(first.Animation, compact);
                first.Animation.TailMovement = settings is null ? null : new() { Settings = settings, Originals = originals, Connections = connections };
                first.Animation.Feedback = AnimationFeedback.NotTested;
                first.Animation.Status = settings is null ? "Original tail ready to test" : "Tail movement ready to test";
                if (first.Animation.BoneFilter is { } filter)
                    filter.Outputs = first.Animation.TargetKeys.ToDictionary(k => k, k => ModScanner.Files(review.Session, first.Option)[k]!.GetValue<string>());
            }
            return result;
        }
        catch { result.Writer.Dispose(); throw; }
    }
}
