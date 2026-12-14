namespace LalaLabs;

internal sealed class PlaybackProbeSchedule(bool retryWhileUnchanged=false)
{
    private int failures;
    private double next;
    private (ushort Main,ushort Secondary)? timeline;
    internal bool Suspended => failures >= 8;
    internal bool Due(double now,ushort main,ushort secondary)
    {
        if(timeline != (main,secondary)) { timeline=(main,secondary);failures=0;next=now; }
        return (!Suspended||retryWhileUnchanged) && now>=next;
    }
    internal void Result(double now,bool useful)
    {
        failures=useful?0:Math.Min(8,failures+1);
        next=now+(useful?.125:Math.Min(4,.125*Math.Pow(2,failures)));
    }
}
