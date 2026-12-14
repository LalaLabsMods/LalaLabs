using LalaTrainer.Core;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace LalaLabs;

internal static class ManualLipConversion
{
    internal static string? SelectionReason(ReviewTest test)
    {
        var bodies = test.PlaybackAnimations;
        if (bodies.Length == 0 || bodies.Any(a => !ExpressionConversion.IsBody(a) || a.TargetKeys.Count == 0)
            || bodies.Select(a => a.Gender).Distinct().Count() != 1)
            return "Select one prepared body animation.";
        var keys = bodies.SelectMany(a => a.TargetKeys).Select(ModScanner.Normalize).ToArray();
        if (keys.Length == 1) return null;
        // Some dance mods put the complete performance on both phases.
        // Admit only an exact start/loop pair; inspection verifies its clock.
        if (keys.Length != 2 || keys.Distinct().Count() != 2) return "Select one prepared body animation.";
        var start = keys.FirstOrDefault(k => k.EndsWith("_start.pap", StringComparison.Ordinal));
        return start is not null && keys.Contains(start[..^10] + "_loop.pap") ? null
            : "Select one prepared body animation.";
    }

    private static ReviewTest BodyTest(Review review, int optionId, int bodyId, IReadOnlyCollection<int>? bodyIds)
    {
        var option = review.Session.Options.Single(o => o.Id == optionId);
        var ids = (bodyIds ?? [bodyId]).ToHashSet();
        if (!ids.Contains(bodyId)) throw new UserNoticeException("The selected body animation changed. Reopen Create Lip Sync.");
        var rows = option.Animations.Where(a => ids.Contains(a.Id)).ToArray();
        if (rows.Length != ids.Count) throw new UserNoticeException("The selected body animation changed. Reopen Create Lip Sync.");
        var test = new ReviewTest(option, rows);
        if (SelectionReason(test) is { } reason) throw new UserNoticeException(reason);
        return test;
    }

    internal static ReviewTest SelectPerformance(Review review, ReviewTest test, CancellationToken token)
    {
        if (SelectionReason(test) is { } reason) throw new UserNoticeException(reason);
        var rows=test.PlaybackAnimations;
        if(rows.Length!=2 || rows.Any(a=>a.TargetKeys.Count!=1)) return test;
        var start=rows.SingleOrDefault(a=>a.TargetKeys[0].EndsWith("_start.pap",StringComparison.OrdinalIgnoreCase));
        var loop=rows.SingleOrDefault(a=>a.TargetKeys[0].EndsWith("_loop.pap",StringComparison.OrdinalIgnoreCase));
        if(start is null || loop is null) return test;
        var paths=PlaybackRedirects.VerifyFiles(review.Session,test.Option,rows,token);
        double Duration(AnimationCase row) => PapInspector.ManualLipDuration(PapInspector.RemoveAttachedFacialCues(PapInspector.ManualLipBodySource(ReadBody(paths[row.TargetKeys[0]]))));
        var intro=Duration(start); var performance=Duration(loop);
        // An ordinary short entrance is not another copy of the song. Record
        // against the loop's own verified clock and leave the entrance intact.
        return intro>0 && intro<=10 && performance>0 && Math.Abs(performance-intro)>.001
            ? new(test.Option,[loop]) : test;
    }

    internal static bool RecordsLoopOnly(ReviewTest test)
    {
        var keys=test.PlaybackAnimations.SelectMany(a=>a.TargetKeys).Select(ModScanner.Normalize).ToArray();
        if(keys.Length!=1||!keys[0].EndsWith("_loop.pap",StringComparison.Ordinal))return false;
        var start=keys[0][..^9]+"_start.pap";
        return test.Option.Animations.Any(a=>a.TargetKeys.Any(k=>ModScanner.Normalize(k)==start)
            &&ReviewTest.HasPlaybackMapping(a)&&!test.PlaybackAnimations.Contains(a));
    }

    internal static Review PrepareRecording(Review original, int optionId, int bodyId,
        IReadOnlyCollection<string> approvedMotions, CancellationToken token, Action<IEnumerable<string>>? trackAssets = null,
        IReadOnlyCollection<int>? bodyIds = null)
    {
        var source = BodyTest(original, optionId, bodyId, bodyIds);
        var sourceOption = source.Option;
        var inspection = InspectForCreation(original, source, token);
        if (!inspection.ExistingLipMotions.ToHashSet(StringComparer.Ordinal).SetEquals(approvedMotions))
            throw new UserNoticeException("The facial connection changed. Reopen Create Lip Sync before recording.");
        var recording = ExpressStore.Copy(original);
        var option = recording.Session.Options.Single(o => o.Id == optionId);
        var bodies = option.Animations.Where(a => source.Animations.Any(s => s.Id == a.Id)).ToArray();
        var paths = PlaybackRedirects.VerifyFiles(original.Session, sourceOption, source.PlaybackAnimations, token);
        var replacements = paths.ToDictionary(p => p.Key, p => PapInspector.EditManualLipBody(ReadBody(p.Value),PapInspector.RemoveAttachedFacialCues));
        using var writer = new AutomaticConversion(recording.Session, token);
        foreach (var body in bodies)
        {
            writer.PrepareAssets(option, body, recording.History.Single(h => h.OptionId == optionId),
                replacements.Where(p => body.TargetKeys.Contains(p.Key)).ToDictionary(), "ExpressionOverride", preserveBody: true);
            body.AttachedExpression = null; body.AttachedExpressionName = null; body.ExpressionBasePaths = null;
            body.AttachedCustomExpression = null;body.ExpressionReplacesLipSync=false;
            body.ValidatedFacialCues.Clear();
            if (body.PapTrials is { } trials) body.PapTrials = trials.Select(t => t with { OriginalFacialCuePreserved = false, DefaultLalafellFace = false }).ToList();
            foreach (var row in option.Animations.Where(a => a.IsLipSync))
                if (row.LipSyncBodyTargets?.RemoveAll(k => body.TargetKeys.Contains(k)) > 0 && row.LipSyncBodyTargets.Count == 0)
                    row.ConversionSkipped = true;
            if (body.SafetyBlocked) throw new UserNoticeException("The recording preview did not pass animation safety checks.");
        }
        trackAssets?.Invoke(writer.PreparedAssetPaths.ToArray());
        writer.WritePreviewAssets();
        return recording;
    }

    internal sealed record Inspection(double Duration, string[] ExistingLipMotions, bool RemovesExpression = false);

    internal static double Inspect(Review review, ReviewTest test, CancellationToken token)
    {
        var inspected = InspectForCreation(review, test, token);
        if (inspected.ExistingLipMotions.Length > 0) throw new UserNoticeException("Confirm replacing the existing lip sync before creating a new one.");
        return inspected.Duration;
    }

    internal static Inspection InspectForCreation(Review review, ReviewTest test, CancellationToken token)
    {
        if (SelectionReason(test) is { } reason) throw new UserNoticeException(reason);
        var animations = test.PlaybackAnimations;
        var targets = animations.SelectMany(a => a.TargetKeys).ToHashSet(StringComparer.Ordinal);
        var paths = PlaybackRedirects.VerifyFiles(review.Session, test.Option, animations, token);
        var bytes = ReadBody(paths.Values.First());
        var info = PapInspector.InspectDiagnostic(bytes, 16_000_000, allowPredictivePadding: true);
        var clean = PapInspector.RemoveAttachedFacialCues(PapInspector.ManualLipBodySource(bytes));
        var duration = PapInspector.ManualLipDuration(clean);
        foreach (var path in paths.Values.Skip(1).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var other = ReadBody(path);
            var otherInfo = PapInspector.InspectDiagnostic(other, 16_000_000, allowPredictivePadding: true);
            var otherDuration = PapInspector.ManualLipDuration(PapInspector.RemoveAttachedFacialCues(PapInspector.ManualLipBodySource(other)));
            if (Math.Abs(duration - otherDuration) > .001
                || !bytes.AsSpan(info.InfoOffset,32).SequenceEqual(other.AsSpan(otherInfo.InfoOffset,32))
                || !bytes.AsSpan(info.TimelineOffset).SequenceEqual(other.AsSpan(otherInfo.TimelineOffset)))
                throw new UserNoticeException("The startup and loop use different playback timings. Create Lip Sync currently needs matching timelines on both routes.");
        }
        var removesExpression = false;
        var lipSource=PapInspector.ManualLipBodySource(bytes);
        var lipMotions = PapInspector.ScheduledLipClips(lipSource).ToHashSet(StringComparer.Ordinal);
        foreach (var cue in PapInspector.ScheduledFacialCues(lipSource))
        {
            var known = review.Rows.Any(row => row.Animation.IsLipSync
                && row.Animation.LipSyncBodyTargets?.Any(targets.Contains) == true
                && ModOptionConditions.CanCombine(review.Session, test.Option, row.Option)
                && (row.Animation.ResidentLipClip == cue.Motion || row.Animation.TargetKeys.Any(k =>
                    Path.GetFileNameWithoutExtension(k) == cue.Library || "cfxf_" + Path.GetFileNameWithoutExtension(k) == cue.Motion)));
            removesExpression |= !known;
            lipMotions.Add(cue.Motion);
        }
        return new(duration, lipMotions.Order(StringComparer.Ordinal).ToArray(), removesExpression);
    }

    internal static Conversion Generate(Review before, int optionId, int bodyId, VocalTiming timing,
        Func<string, byte[]?> game, CancellationToken token, bool resumeAfterChat = false,
        IReadOnlyCollection<string>? replaceLipMotions = null, IReadOnlyCollection<int>? bodyIds = null)
    {
        timing.Validate();
        if (timing.Markers.Count == 0) throw new UserNoticeException("Add some vocal markers before generating lip sync.");
        var review = ExpressStore.Copy(before);
        var option = review.Session.Options.Single(o => o.Id == optionId);
        var sourceTest = BodyTest(before, optionId, bodyId, bodyIds);
        var bodies = option.Animations.Where(a => sourceTest.Animations.Any(s => s.Id == a.Id)).ToArray();
        var body = bodies.First();
        var conversion = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
            var paths = PlaybackRedirects.VerifyFiles(before.Session, sourceTest.Option, sourceTest.PlaybackAnimations, token);
            var inspection = InspectForCreation(before, sourceTest, token);
            if (!inspection.ExistingLipMotions.ToHashSet(StringComparer.Ordinal).SetEquals(replaceLipMotions ?? []))
                throw new UserNoticeException("The lip-sync connection changed. Reopen Create Lip Sync and confirm replacing it.");
            var duration = inspection.Duration;
            if (Math.Abs(duration - timing.Duration) > .001) throw new UserNoticeException("The animation duration changed. Reopen Create Lip Sync.");
            var bodyKeys = bodies.SelectMany(a => a.TargetKeys).ToHashSet(StringComparer.Ordinal);
            var key = bodyKeys.First();
            if (inspection.ExistingLipMotions.Length > 0)
            {
                // Disconnect only this body from previous lip rows. Shared face
                // mappings and source assets remain available to other animations.
                foreach (var old in option.Animations.Where(a => a.IsLipSync))
                    if (old.LipSyncBodyTargets?.RemoveAll(k => bodyKeys.Contains(ModScanner.Normalize(k))) > 0
                        && old.LipSyncBodyTargets.Count == 0)
                    { old.ConversionSkipped = true; old.Status = "Replaced lip sync · original files preserved"; }
                foreach (var row in bodies) { row.ExpressionBasePaths = null; row.AttachedExpression = null; row.AttachedExpressionName = null; row.AttachedCustomExpression = null;row.ExpressionReplacesLipSync=false; }
            }
            var race = ModScanner.Normalize(key).Split('/')[2];
            if (race is not ("c1101" or "c1201")) throw new UserNoticeException("Select a Lalafell animation first.");
            var library = "llv" + Guid.NewGuid().ToString("N")[..16];
            var template = game($"chara/human/{race}/animation/a0001/bt_common/emote/cry.pap")
                ?? throw new UserNoticeException("The vanilla lip-sync attachment template is unavailable.");
            var replacements = new Dictionary<string, byte[]>();
            var envelope = timing.Envelope(token);
            // A genuinely shared body keeps its one game route. Its facial
            // library needs separate native resources for both receiving races.
            foreach (var faceRace in body.Gender == LalafellGender.Shared ? new[] { "c1101", "c1201" } : new[] { race })
            foreach (var face in new[] { "f0002", "f0004" })
            {
                token.ThrowIfCancellationRequested();
                var skeleton = game($"chara/human/{faceRace}/skeleton/face/{face}/skl_{faceRace}{face}.sklb")
                    ?? throw new UserNoticeException("A required Lalafell face skeleton is unavailable.");
                var native = game($"chara/human/{faceRace}/animation/{face}/nonresident/happysmile.pap")
                    ?? throw new UserNoticeException("A required facial playback template is unavailable.");
                var target = $"chara/human/{faceRace}/animation/{face}/nonresident/{library}.pap";
                // New keys only. Never replace a mod's existing facial library.
                if (review.Session.Options.Any(o => ModScanner.Files(review.Session, o).ContainsKey(target)))
                    throw new UserNoticeException("This lip-sync library already exists. Try generating again.");
                replacements[target] = PapInspector.CreateManualLip(native, PapInspector.ReadFaceRig(skeleton), faceRace, face, library, timing, token, envelope);
            }
            var history = review.History.Single(h => h.OptionId == option.Id);
            foreach (var row in bodies)
            {
                var attachedBodies = new Dictionary<string,byte[]>();
                foreach (var target in row.TargetKeys)
                {
                    token.ThrowIfCancellationRequested();
                    var bytes = ReadBody(paths[target]);
                    var attached = PapInspector.EditManualLipBody(bytes,single=>inspection.ExistingLipMotions.Length > 0
                        ? PapInspector.ReplaceManualLipCue(single, template, library, inspection.ExistingLipMotions, duration)
                        : PapInspector.RouteLipTrack(PapInspector.AddVanillaExpression(single, template, "cfxf_" + library, library), library, false));
                    var originalInfo = PapInspector.InspectDiagnostic(bytes, 16_000_000, allowPredictivePadding: true);
                    if (!attached.AsSpan(0, originalInfo.TimelineOffset).SequenceEqual(bytes.AsSpan(0, originalInfo.TimelineOffset)))
                        throw new InvalidDataException("Lip-sync attachment changed the body motion.");
                    attachedBodies[target] = PapInspector.PrepareSafeAnimation(attached, "ManualLipAttachedBody", token, repair: false);
                }
                conversion.Writer.PrepareAssets(option, row, history, attachedBodies, "ExpressionOverride", preserveBody: true);
                if (inspection.ExistingLipMotions.Length > 0)
                {
                    row.ValidatedFacialCues.Clear();
                    if (row.PapTrials is { } trials)
                        row.PapTrials = trials.Select(t => t with { OriginalFacialCuePreserved = false, DefaultLalafellFace = false }).ToList();
                }
            }
            var faceAnimation = new AnimationCase
            {
                Id = review.Rows.Select(r => r.Animation.Id).DefaultIfEmpty(0).Max() + 1,
                Gender = body.Gender, Destination = replacements.Keys.First(), TargetKeys = replacements.Keys.ToList(),
                IsLipSync = true, LipSyncConversionType = 2, NaturalMouthOpening = timing.Opening,
                ManualVocalTiming = timing,
                LipSyncResumeAfterChat = resumeAfterChat,
                LipSyncMouthOpening = timing.Opening, LipSyncBodyTargets = bodyKeys.ToList(), AlternativesExhausted = true,
            };
            option.Animations.Add(faceAnimation);
            history.Animations.Add(new() { AnimationId = faceAnimation.Id });
            conversion.Writer.PrepareAssets(option, faceAnimation, history, replacements, "LipSyncMouthOnly");
            if (resumeAfterChat) FacialConversion.RouteLipTracks(conversion, faceAnimation,token);
            if (bodies.Any(a => a.SafetyBlocked) || faceAnimation.SafetyBlocked) throw new UserNoticeException("The generated lip sync did not pass animation safety checks.");
            var preparedFiles=ModScanner.Files(review.Session,option);
            var facialFiles=faceAnimation.TargetKeys.Select(target=>conversion.Writer.ReadPreparedAsset(preparedFiles[target]!.GetValue<string>())).ToArray();
            foreach(var target in bodyKeys)
            {
                token.ThrowIfCancellationRequested();
                var attached=conversion.Writer.ReadPreparedAsset(preparedFiles[target]!.GetValue<string>());
                foreach(var face in facialFiles) PapInspector.ValidateManualLipConnection(attached,face,library);
            }
            foreach (var row in bodies) RebaseFilteredBody(conversion, option, row, token);
            if (bodies.Any(a => a.SafetyBlocked) || faceAnimation.SafetyBlocked) throw new UserNoticeException("The generated lip sync did not pass animation safety checks.");
            return conversion;
        }
        catch { conversion.Writer.Dispose(); throw; }
    }

    private static byte[] ReadBody(string path)
    {
        if (new FileInfo(path).Length > 128L * 1024 * 1024)
            throw new UserNoticeException("This animation is too large for lip-sync creation.");
        return File.ReadAllBytes(path);
    }

    // The filtered and unfiltered bodies need the same new facial schedule.
    // Retain the baseline's motion bytes so resetting filters restores its bones.
    internal static void RebaseFilteredBody(Conversion conversion, TestOption option, AnimationCase body, CancellationToken token, bool facialChange=true)
    {
        if (body.BoneFilter is not { } state) return;
        var files = ModScanner.Files(conversion.Review.Session, option);
        if (state.Outputs.Count > 0 && state.Outputs.Keys.ToHashSet().SetEquals(body.TargetKeys)
            && state.Outputs.All(p => files[p.Key]?.GetValue<string>() == p.Value)) return;
        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in body.TargetKeys)
        {
            token.ThrowIfCancellationRequested();
            if (!state.Baselines.TryGetValue(key, out var baseline)) throw new IOException("The unfiltered animation baseline is incomplete.");
            var original = conversion.Writer.ReadPreparedAsset(baseline.Path);
            if (ModScanner.Hash(original) != baseline.Hash) throw new IOException("The unfiltered animation baseline changed.");
            var final = conversion.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
            var originalInfo = PapInspector.InspectDiagnostic(original, 16_000_000, allowPredictivePadding: true);
            var finalInfo = PapInspector.InspectDiagnostic(final, 16_000_000, allowPredictivePadding: true);
            if (originalInfo.PapAnimationCount != finalInfo.PapAnimationCount
                || !originalInfo.Motions.Select(m => (m.Binding, m.Duration)).SequenceEqual(finalInfo.Motions.Select(m => (m.Binding, m.Duration)))
                || !original.AsSpan(originalInfo.InfoOffset, originalInfo.PapAnimationCount * 40)
                    .SequenceEqual(final.AsSpan(finalInfo.InfoOffset, finalInfo.PapAnimationCount * 40)))
                throw new UserNoticeException("The unfiltered body no longer matches this animation. Restore its filters before creating lip sync.");
            var rebased = new byte[originalInfo.TimelineOffset + final.Length - finalInfo.TimelineOffset];
            original.AsSpan(0, originalInfo.TimelineOffset).CopyTo(rebased);
            final.AsSpan(finalInfo.TimelineOffset).CopyTo(rebased.AsSpan(originalInfo.TimelineOffset));
            BinaryPrimitives.WriteInt32LittleEndian(rebased.AsSpan(22), originalInfo.TimelineOffset);
            var path = conversion.Writer.PreparePrivatePap(rebased);
            var hash = ModScanner.Hash(rebased);
            changed[baseline.Hash] = hash;
            state.Baselines[key] = new(path, hash);
        }
        if (state.Trials is not null) state.Trials = state.Trials.Select(t => changed.TryGetValue(t.PreparedHash, out var hash)
            ? facialChange ? t with { PreparedHash = hash, OriginalFacialCuePreserved = false, DefaultLalafellFace = false } : t with {PreparedHash=hash} : t).ToList();
        state.PreparedHashes = state.Baselines.ToDictionary(p => ModScanner.Normalize(p.Key), p => p.Value.Hash, StringComparer.Ordinal);
        state.Fingerprint = ModScanner.Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state.PreparedHashes
            .Select(p => new[] { p.Key, p.Value }).OrderBy(p => p[0], StringComparer.Ordinal).ThenBy(p => p[1], StringComparer.Ordinal))));
        state.Outputs = body.TargetKeys.ToDictionary(k => k, k => files[k]!.GetValue<string>());
    }
}
