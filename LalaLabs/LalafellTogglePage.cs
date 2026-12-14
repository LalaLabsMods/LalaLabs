using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private ReviewTest? lalafellDisablePrompt;

    private void ChangeLalafellSupport(ReviewTest test)
    {
        ActivateBatchOption(test.Option);
        var mod = selected!;
        RequirePenumbraReady(mod);
        var current = review!;
        InitializeGenderLinks(test);
        if (GenderLinked(test)) test = new ReviewTest(test.Option, test.Animations.Concat(LinkedMembers(test)).Distinct().ToArray());
        var enabling = LalafellToggle.IsDisabled(test);
        EndTest();
        screen = Screen.Convert;
        StartStage(enabling ? "Re-enabling Lalafell animation…" : "Disabling Lalafell animation…", .14f, RunDisk(() =>
        {
            if (enabling && !backups.HasBackup(mod))
                throw new UserNoticeException("The backups for this mod are no longer available.");
            return LalafellToggle.Toggle(current, test.Option.Id, test.Animations.Select(animation => animation.Id).ToArray(), OperationToken);
        }), conversion => Apply(conversion, retry: true), Screen.Review);
    }
}

