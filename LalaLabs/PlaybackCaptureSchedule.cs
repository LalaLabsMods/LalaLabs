namespace LalaLabs;

internal sealed class PlaybackCaptureSchedule
{
    private static readonly double[] Checkpoints = [0,3,8,20,60];
    private int checkpoint, captures;
    private (ushort Main,ushort Secondary)? previous;
    private double changedAt, lastCapture = double.NegativeInfinity;
    private bool settlePending;
    internal bool Exhausted => captures >= 12;
    internal int CaptureCount => captures;

    internal string? Observe(double seconds,ushort main,ushort secondary)
    {
        if(Exhausted) return null;
        var timeline=(main,secondary);
        var changed=previous is not null && previous.Value!=timeline;
        if(previous is null || changed) { changedAt=seconds;settlePending=true; }
        previous=timeline;
        // Allow a transition to interrupt the timed schedule, but never take
        // expensive snapshots more often than twice a second.
        if(seconds-lastCapture<.5) return null;
        string? reason=null;
        if(changed) reason="Timeline changed; transition candidate, not proof of the selected loop";
        else if(settlePending && seconds-changedAt>=1) {reason="Timeline stable for one second after transition";settlePending=false;}
        else if(checkpoint<Checkpoints.Length && seconds>=Checkpoints[checkpoint]) reason="Timed playback checkpoint";
        if(reason is null) return null;
        while(checkpoint<Checkpoints.Length && seconds>=Checkpoints[checkpoint])checkpoint++;
        captures++;lastCapture=seconds;
        return reason;
    }
}
