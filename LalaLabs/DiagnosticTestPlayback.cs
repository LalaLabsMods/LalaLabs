using System.Diagnostics;
using System.Text.Json.Nodes;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly List<DeferredDiagnostic> testPlaybackCaptures = [];
    private long testPlaybackReadyAt;
    private PlaybackCaptureSchedule testPlaybackSchedule = new();
    private long testPlaybackLastPoll;
    private Task<Playback.TestDiagnosticSnapshot>? testPlaybackCaptureWork;
    private Playback.TestDiagnosticSnapshot? testPlaybackBaseline;

    private void TickDiagnosticTestPlayback()
    {
        if (!playbackSettings.EnableDiagnosticsCapture) return;
        // Follow timeline transitions and later checkpoints, retaining at most
        // eight snapshots and taking no more than twelve per test. Native
        // copying stays on the framework thread; expansion is deferred until
        // feedback is saved. Never sample while preparation/redraw is running.
        if (activeReviewTest is not { } test || testing is not null || reviewPlaybackNote is null
            || review is not { } current || selected is not { } mod) return;
        playback.TickPlaybackTrace();
        if(testPlaybackCaptureWork is {} work)
        {
            if(!work.IsCompleted)return;
            testPlaybackCaptureWork=null;
            try
            {
                var result=work.GetAwaiter().GetResult();
                testPlaybackBaseline=result;
                testPlaybackCaptures.Add(result.Capture);
                if(testPlaybackCaptures.Count>8)testPlaybackCaptures.RemoveAt(1);
            }
            catch(OperationCanceledException){return;}
            catch(Exception ex)when(ex is not OutOfMemoryException){log.Debug(ex,"Active-test diagnostics unavailable");}
        }
        // The compact trace continues after the larger snapshot budget is exhausted.
        if (testPlaybackSchedule.Exhausted) return;
        var now = Stopwatch.GetTimestamp();
        if(testPlaybackLastPoll!=0 && Stopwatch.GetElapsedTime(testPlaybackLastPoll,now).TotalSeconds<.25)return;
        testPlaybackLastPoll=now;
        if(testPlaybackReadyAt==0)testPlaybackReadyAt=now;
        var elapsed=Stopwatch.GetElapsedTime(testPlaybackReadyAt,now).TotalSeconds;
        (ushort Main,ushort Secondary) timeline;
        try { timeline=playback.DiagnosticTimeline(); }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return; }
        var reason=testPlaybackSchedule.Observe(elapsed,timeline.Main,timeline.Secondary);
        if(reason is null)return;
        var context = new JsonObject
        {
            ["Sequence"] = testPlaybackSchedule.CaptureCount,
            ["AutomaticPlaybackRequested"] = !reviewManualTest,
            ["PlaybackResult"] = reviewPlaybackNote,
            ["CapturePhase"] = "During active test, after playback preparation completed",
            ["SecondsSincePlaybackReady"] = elapsed,
            ["CaptureReason"] = reason,
        };
        var token=testToken?.Token??lifetime.Token;
        var baseline=testPlaybackBaseline;
        testPlaybackCaptureWork=backgroundWork.Start(async()=>
        {
            var result=await playback.CaptureTestDiagnostic(mod,current.Session,test.Option,test.PlaybackAnimations,baseline,token).ConfigureAwait(false);
            result.Capture.Root.Remove("PenumbraSettings");
            result.Capture.Root["TestContext"]=context;
            return result;
        });
    }
}
