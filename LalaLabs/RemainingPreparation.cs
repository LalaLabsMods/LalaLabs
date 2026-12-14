using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private CancellationTokenSource? operationCancellation;
    private string samplingProgress = "";
    private float samplingFraction = -1;
    private CancellationToken OperationToken => (operationCancellation ??=
        CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token)).Token;

    private void CancelOperation()
    {
        operationCancellation?.Cancel();
        remainingPreparation?.Cancellation.Cancel();
    }

    private void FinishOperation()
    {
        operationCancellation?.Dispose();
        operationCancellation = null;
        Volatile.Write(ref samplingProgress, "");
        Volatile.Write(ref samplingFraction, -1);
    }

    private sealed class RemainingPreparation(CancellationTokenSource cancellation)
    {
        internal readonly CancellationTokenSource Cancellation = cancellation;
        internal string Detail = "Preparing remaining animations…";
        internal string Sampling = "";
        internal float Progress;
    }
    private RemainingPreparation? remainingPreparation;

    private void RecheckPreparationBlocks(Review saved)
    {
        var token = OperationToken;
        StartStage("Rechecking blocked animations…", .6f, RunDisk(() => PreparationRecheck.Prepare(saved, token,
            RetargetPredictivePap, facialConversion, ReportScanProgress)), prepared =>
        {
            Apply(prepared, retry: true, afterApply: ready =>
            {
                if (ready.ExpressPartial) PrepareRemainingAnimations(ready);
            }, reapplyAdjustments: false, recordConversion: false);
        }, Screen.Review);
    }

    private void PrepareRemainingAnimations(Review partial)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(OperationToken);
        var pending = remainingPreparation = new(cancellation);
        StartStage("Preparing remaining animations…", .6f, RunDisk(() =>
            Conversion.PlanExpressRemainder(partial, cancellation.Token, RetargetPredictivePap, facialConversion,
                (done, total, animation) =>
                {
                    Volatile.Write(ref pending.Detail, $"Preparing {animation.Gender.ToString().ToLowerInvariant()} animation {Math.Min(done + 1, total)} of {total}…");
                    Volatile.Write(ref pending.Sampling, "");
                    Volatile.Write(ref pending.Progress, total == 0 ? 1 : (float)done / total);
                })), ready =>
        {
            remainingPreparation = null;
            pending.Cancellation.Dispose();
            plan = ready;
            review = ready.Review;
            screen = Screen.Plan;
        }, Screen.Review);
    }

    private void ReportSampling(int first, int frames)
    {
        Volatile.Write(ref samplingProgress, $"Reading lip-sync frames · {(float)first / frames:P0}");
        Volatile.Write(ref samplingFraction, (float)first / frames);
        if (remainingPreparation is not { } pending) return;
        Volatile.Write(ref pending.Sampling, $"Reading lip-sync frames · {(float)first / frames:P0}");
    }

    private void FinishRemainingPreparationFailure()
    {
        if (remainingPreparation is not { } pending) return;
        remainingPreparation = null;
        pending.Cancellation.Dispose();
    }
}
