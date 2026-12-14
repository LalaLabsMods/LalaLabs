using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static AnimationCase[] LinkedMembers(ReviewTest test)
    {
        var families = test.Animations.Where(a => a.VersionFamily != 0 && a.Gender != LalafellGender.Shared)
            .Select(a => a.VersionFamily).ToHashSet();
        return test.Option.Animations.Where(a => families.Contains(a.VersionFamily) && a.Gender != LalafellGender.Shared).ToArray();
    }

    private void InitializeGenderLinks(ReviewTest test)
    {
        var current = modBatch?.Owner(test.Option)?.Review ?? review;
        if (current?.Session.GenderSettings is { } settings)
        {
            settings.LinkVersions = playbackSettings.LalafellConversion is { LinkVersions: true, Male: true, Female: true };
            settings.Default = playbackSettings.LalafellConversion.Default;
        }
        if (!playbackSettings.LalafellConversion.LinkVersions || !playbackSettings.LalafellConversion.Male || !playbackSettings.LalafellConversion.Female) return;
        LinkedGenderPolicy.Initialize(test.Option, playbackSettings.LalafellConversion, test.Animations.Select(a => a.VersionFamily).ToHashSet());
    }

    private bool GenderLinked(ReviewTest test) => playbackSettings.LalafellConversion.LinkVersions
        && playbackSettings.LalafellConversion.Male && playbackSettings.LalafellConversion.Female
        && LinkedMembers(test) is { Length: > 1 } members && members.All(a => a.LinkedGender == true)
        && members.Select(a => a.Gender).Distinct().Count() == 2;

    private void SaveGenderLinkState(Review current, TestOption option)
    {
        var mod = modBatch?.Owner(option)?.Mod ?? selected;
        if (mod is null) return;
        var states = option.Animations.Select(a => (a.Id, a.LinkedGender, a.LinkedGenderNotice)).ToArray();
        var prior = feedbackWrite;
        feedbackWrite = backgroundWork.Start(() => Task.Run(async () =>
        {
            if (prior is not null) await prior.ConfigureAwait(false);
            backups.SaveGenderLinks(mod, option.Id, states);
        }));
    }

    // The second gender is prepared only after the first has been committed and
    // reloaded. It owns a separate writer: failure cannot publish partial edits.
    private Action<Review>? LinkedFollowUp(ReviewTest test,
        Func<Review, ReviewTest, ReviewTest, Conversion> prepare,
        Action<Conversion, ReviewTest, ReviewTest>? validate = null, Action? beforeCommit = null)
    {
        InitializeGenderLinks(test);
        if (!playbackSettings.LalafellConversion.LinkVersions)
            foreach (var a in LinkedMembers(test)) a.LinkedGender = false;
        if (!GenderLinked(test)) return null;
        var primaryIds = test.Animations.Select(a => a.Id).ToHashSet();
        var peerIds = LinkedMembers(test).Where(a => !primaryIds.Contains(a.Id)).Select(a => a.Id).ToArray();
        if (peerIds.Length == 0) return null;
        return applied =>
        {
            var option = applied.Session.Options.Single(o => o.Id == test.Option.Id);
            var primary = new ReviewTest(option, option.Animations.Where(a => primaryIds.Contains(a.Id)).ToArray());
            var peer = new ReviewTest(option, option.Animations.Where(a => peerIds.Contains(a.Id)).ToArray());
            var gender = peer.Animations.First().Gender;
            var message = $"This adjustment couldn’t be applied to {gender.ToString().ToLowerInvariant()} Lalafell. Unlink this animation to adjust that version separately.";
            string? failureReason = null;
            screen = Screen.Convert;
            StartStage("Preparing linked " + gender.ToString().ToLowerInvariant() + " version…", .2f, RunDisk(() =>
            {
                Conversion? result = null;
                try
                {
                    if (peer.Animations.Any(a => a.SafetyBlocked || a.DisabledLalafell is not null || a.ConversionSkipped))
                        throw new UserNoticeException("The linked version is unavailable.");
                    var working = ExpressStore.Copy(applied);
                    var workingOption = working.Session.Options.Single(o => o.Id == option.Id);
                    foreach (var a in workingOption.Animations.Where(a => peerIds.Contains(a.Id))) a.LinkedGenderNotice = null;
                    result = prepare(working, new ReviewTest(workingOption, workingOption.Animations.Where(a => peerIds.Contains(a.Id)).ToArray()), primary);
                    var prepared = result.Review.Session.Options.Single(o => o.Id == option.Id);
                    if (peerIds.Any(id => !ReviewTest.HasPlaybackMapping(prepared.Animations.Single(a => a.Id == id))))
                        throw new UserNoticeException("The linked version could not be prepared.");
                    validate?.Invoke(result, peer, primary);
                    foreach (var a in prepared.Animations.Where(a => peerIds.Contains(a.Id))) a.Feedback = AnimationFeedback.NotTested;
                    var partialNotice = prepared.Animations.Where(a => peerIds.Contains(a.Id)).Select(a => a.LinkedGenderNotice).FirstOrDefault(n => n is not null);
                    foreach (var a in prepared.Animations.Where(a => primaryIds.Contains(a.Id) || peerIds.Contains(a.Id))) a.LinkedGenderNotice = partialNotice;
                    return result;
                }
                catch (Exception ex) when (ex is UserNoticeException or InvalidDataException or NotSupportedException or AnimationSafetyException)
                {
                    failureReason = ex.GetBaseException().Message;
                    result?.Writer.Dispose();
                    return null;
                }
            }), outcome =>
            {
                if (outcome is { } conversion) Apply(conversion, retry: true, beforeCommit: beforeCommit,
                    afterApply: ready =>
                    {
                        var warning = ready.Session.Options.Single(o => o.Id == option.Id).Animations
                            .Where(a => peerIds.Contains(a.Id)).Select(a => a.LinkedGenderNotice).FirstOrDefault(n => n is not null);
                        if (warning is not null) Notify(warning + ". Unlink to adjust that version separately.", FontAwesomeIcon.ExclamationTriangle);
                    });
                else
                {
                    screen = Screen.Review;
                    foreach (var a in option.Animations.Where(a => primaryIds.Contains(a.Id) || peerIds.Contains(a.Id)))
                        a.LinkedGenderNotice = gender + " version needs separate adjustment" + (failureReason is null ? "" : ": " + failureReason);
                    reviewLayoutRevision++;
                    SaveGenderLinkState(applied, option);
                    Notify(message + (failureReason is null ? "" : "\n" + failureReason), FontAwesomeIcon.ExclamationTriangle);
                }
            }, Screen.Review);
        };
    }

    private Action<Review>? LinkedRetry(ReviewTest test, bool vanillaFace = false, bool? fullFace = null,
        LipSyncAdjustment? adjustment = null) => LinkedFollowUp(test, (current, peer, primary) =>
        Conversion.Retry(current, peer.Option.Id, peer.Animations.Select(a => a.Id).ToArray(), OperationToken,
            RetargetPredictivePap, facialConversion.ForPreparation(OperationToken), vanillaFace,
            expressionConversion.ForPreparation(OperationToken), fullFace, adjustment,
            LinkedGenderPolicy.RetrySources(primary.Option, primary.Animations)));
}
