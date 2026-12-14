namespace LalaLabs;

internal enum QuickGuideStep { Choose, Preparing, TestFirst, TooTall, Failed, Retrying, TestAgain, Correct, Worked }
internal enum QuickGuideAction { ChooseMod, Test, DidntWork, TryAgain, Worked }

// A self-contained demo clock: never starts real playback or conversion work.
internal sealed class QuickGuidePlayback
{
    internal const double PreparationDuration = 2.25;
    internal double Elapsed { get; private set; }
    internal double StepElapsed { get; private set; }
    internal bool Paused { get; private set; }
    internal QuickGuideStep Step { get; private set; } = QuickGuideStep.Choose;
    internal bool Finished => Step == QuickGuideStep.Worked;
    internal bool ShowingFailureFeedback => Step == QuickGuideStep.Failed && StepElapsed < .65;
    internal QuickGuideAction? ExpectedAction => Step switch
    {
        QuickGuideStep.Choose => QuickGuideAction.ChooseMod,
        QuickGuideStep.TestFirst or QuickGuideStep.TestAgain => QuickGuideAction.Test,
        QuickGuideStep.TooTall => QuickGuideAction.DidntWork,
        QuickGuideStep.Failed when !ShowingFailureFeedback => QuickGuideAction.TryAgain,
        QuickGuideStep.Correct => QuickGuideAction.Worked,
        _ => null,
    };
    internal void Advance(double delta)
    {
        if (Paused || !double.IsFinite(delta) || delta <= 0) return;
        delta = Math.Min(delta, .1);
        Elapsed += delta;
        StepElapsed += delta;
        // Only fictional preparation advances automatically, including its
        // quarter-second full-bar hold. User decisions wait for a click.
        if (StepElapsed >= PreparationDuration)
        {
            if (Step == QuickGuideStep.Preparing) MoveTo(QuickGuideStep.TestFirst);
            else if (Step == QuickGuideStep.Retrying) MoveTo(QuickGuideStep.TestAgain);
        }
    }
    internal bool Click(QuickGuideAction action)
    {
        if (ExpectedAction != action) return false;
        MoveTo(action switch
        {
            QuickGuideAction.ChooseMod => QuickGuideStep.Preparing,
            QuickGuideAction.Test => Step == QuickGuideStep.TestFirst ? QuickGuideStep.TooTall : QuickGuideStep.Correct,
            QuickGuideAction.DidntWork => QuickGuideStep.Failed,
            QuickGuideAction.TryAgain => QuickGuideStep.Retrying,
            _ => QuickGuideStep.Worked,
        });
        Paused = false;
        return true;
    }
    private void MoveTo(QuickGuideStep step) { Step = step; StepElapsed = 0; }
    internal void TogglePause() => Paused = !Paused;
    internal void Replay() { Elapsed = StepElapsed = 0; Paused = false; Step = QuickGuideStep.Choose; }
}
