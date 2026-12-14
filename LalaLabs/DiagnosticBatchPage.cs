using System.Text.Json.Nodes;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void GenerateBlockedDiagnostics()
    {
        RequireDiagnosticsCapture();
        var mod = diagnosticFailures.FirstOrDefault(f => f.Mod.Directory == diagnosticMod)?.Mod
            ?? throw new UserNoticeException("Choose a mod first.");
        var context = diagnosticPreparationContext is { } current && current.Mod.Directory == mod.Directory
            ? current.Review : null;
        var token = OperationToken;
        var anonymise = diagnosticAnonymise;
        var notes = diagnosticNotes;
        var pendingPlayback=testing;
        EndTest();
        helpOpen = settingsOpen = false;
        diagnosticGenerating = true;
        screen = Screen.Analyse;
        StartStage("Creating blocked-animation report…", .1f, RunDisk(() =>
        {
            try
            {
                if(pendingPlayback is not null)
                    try{pendingPlayback.GetAwaiter().GetResult();}
                    catch(Exception ex)when(ex is not OutOfMemoryException){log.Debug(ex,"Playback settled before blocked diagnostic export");}
                token.ThrowIfCancellationRequested();
                // Build from the complete review, not the bounded diagnostic history.
                // Thus even mods with more than 200 blocked rows are fully included.
                var source = context ?? backups.LoadReview(mod)
                    ?? throw new UserNoticeException("Reopen the mod and choose Report preparation issue to export its blocked animations.");
                var failures = SupportDiagnostics.PreparationBatch(mod, source);
                var optionNames = source.Session.Options.Select(o => o.Label).ToArray();
                IEnumerable<JsonObject> Reports()
                {
                    for (var i = 0; i < failures.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var failure = failures[i];
                        var option = failure.Review.Session.Options.Single(o => o.Id == failure.Option);
                        var animation = option.Animations.Single(a => a.Id == failure.Animation);
                        // Native resource resolution stays on the framework thread;
                        // managed file analysis and report writing stay on this worker.
                        var capture = framework.RunOnTick(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            return (Character: playback.CaptureDiagnostic(mod, failure.Review.Session, option,
                                PosePlaybackSelection.RelatedAnimations(option, animation)
                                    .Concat(SupportDiagnostics.FacialPlaybackEvidence(option, animation)).Distinct().ToArray(), includeSourceSkeletons: true),
                                Name: Label(animation).Name);
                        }, cancellationToken: token).GetAwaiter().GetResult();
                        ReportScanProgress(i, failures.Length);
                        yield return BuildDiagnosticReport(failure, capture.Character.Complete(), capture.Name,
                            "Couldn’t prepare / safety block", notes, token);
                        ReportScanProgress(i + 1, failures.Length);
                    }
                }
                return supportDiagnostics.SavePreparationBatch(Reports(), mod.Directory, token, anonymise, optionNames);
            }
            finally { diagnosticGenerating = false; }
        }), path =>
        {
            diagnosticReport = path;
            helpOpen = diagnosticsOpen = true;
            screen = Screen.Welcome;
            Notify("Blocked-animation report saved locally.", FontAwesomeIcon.CheckCircle);
        }, Screen.Welcome);
    }
}
