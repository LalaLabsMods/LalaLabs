using System.Buffers.Binary;

namespace LalaTrainer.Core;

public sealed record VocalMarker(double Start, double End)
{
    // Editor-only appearance; never used by mouth motion generation.
    public int Colour {get;init;}
}

// Song timing only: no names, game pointers or sampled animation payloads.
public sealed class VocalTiming
{
    public double Duration { get; set; }
    public int Opening { get; set; } = 70;
    public double OffsetSeconds { get; set; }
    public List<VocalMarker> Markers { get; set; } = [];
    public const int MarkerLimit = 4096;

    public void Validate()
    {
        if (!double.IsFinite(Duration) || Duration is <= 0 or > 300 || Opening is < 0 or > 120
            || !double.IsFinite(OffsetSeconds) || OffsetSeconds is < -1 or > 1
            || Markers.Count > MarkerLimit || Markers.Any(m => !double.IsFinite(m.Start) || !double.IsFinite(m.End)
                || m.Start < 0 || m.End <= m.Start || m.End > Duration))
            throw new UserNoticeException("The vocal timing is outside the supported range.");
    }

    public float Strength(double time)
    {
        var value = 0f;
        foreach (var marker in Markers)
            value = Math.Max(value, MarkerStrength(marker, time - OffsetSeconds));
        var fade = (float)Math.Clamp((Duration - time) / .12, 0, 1);
        return value * fade * fade * (3 - 2 * fade);
    }

    public static float MarkerStrength(VocalMarker marker, double time)
    {
        // A short syllable still needs time to open. Let nearby releases overlap
        // the next attack instead of snapping fully closed between words.
        var end = Math.Max(marker.End, marker.Start + .26);
        if (time <= marker.Start || time >= end + .14) return 0;
        static float Smooth(double x) { var t = (float)Math.Clamp(x, 0, 1); return t * t * (3 - 2 * t); }
        var amount = Smooth((time - marker.Start) / .09) * (1 - Smooth((time - end) / .14));
        var elapsed = time - marker.Start;
        var shortMovement = .90f + .10f * MathF.Cos((float)elapsed * MathF.Tau * 2);
        // A held phrase needs visible articulation, not a fixed open vowel.
        // Introduce it gently after the initial syllable; short dots retain
        // their softer movement and overlapping releases.
        var phraseBlend = Smooth((marker.End - marker.Start - .25) / .25) * Smooth((elapsed - .15) / .25);
        var phraseMovement = .70f + .30f * MathF.Cos((float)elapsed * MathF.Tau * 2.1f);
        return amount * (shortMovement + (phraseMovement - shortMovement) * phraseBlend);
    }

    internal float[] Envelope(CancellationToken token = default)
    {
        Validate();
        token.ThrowIfCancellationRequested();
        var frames = (int)Math.Round(Duration * 30) + 1;
        var values = new float[frames];
        foreach (var marker in Markers)
        {
            token.ThrowIfCancellationRequested();
            var first = (int)Math.Clamp(Math.Floor((marker.Start + OffsetSeconds) * (frames - 1) / Duration), 0, frames - 1);
            var last = (int)Math.Clamp(Math.Ceiling((Math.Max(marker.End, marker.Start + .26) + .14 + OffsetSeconds) * (frames - 1) / Duration), 0, frames - 1);
            for (var f = first; f <= last; f++)
            {
                if ((f & 63) == 0) token.ThrowIfCancellationRequested();
                values[f] = Math.Max(values[f], MarkerStrength(marker, f * Duration / (frames - 1) - OffsetSeconds));
            }
        }
        for (var f = 0; f < frames; f++)
        {
            var fade = (float)Math.Clamp((Duration - f * Duration / (frames - 1)) / .12, 0, 1);
            values[f] *= fade * fade * (3 - 2 * fade);
        }
        return values;
    }
}

internal sealed class VocalMarkerHistory
{
    private readonly List<VocalMarker[]> entries = [];
    internal int Count => entries.Count;
    internal void Capture(IReadOnlyList<VocalMarker> markers)
    {
        entries.Add(markers.ToArray());
        if (entries.Count > 50) entries.RemoveAt(0);
    }
    internal bool Undo(VocalTiming timing)
    {
        if (entries.Count == 0) return false;
        timing.Markers = entries[^1].ToList(); entries.RemoveAt(entries.Count - 1); return true;
    }
    internal static VocalMarker Drag(VocalMarker original, double delta, int edge, double duration)
    {
        if (edge < 0) return original with { Start = Math.Clamp(original.Start + delta, 0, Math.Max(0, original.End - .02)) };
        if (edge > 0) return original with { End = Math.Clamp(original.End + delta, Math.Min(duration, original.Start + .02), duration) };
        delta = Math.Clamp(delta, -original.Start, duration - original.End);
        return original with {Start=original.Start + delta,End=original.End + delta};
    }
}

internal enum VocalTimelineMode { Select, Add, Delete }

internal static class VocalTimelineEdits
{
    internal static VocalMarker? Placement(double anchor,double end,bool dragged,double duration,int colour)
    {
        if(!double.IsFinite(anchor)||!double.IsFinite(end)||!double.IsFinite(duration)||duration<=0)return null;
        anchor=Math.Clamp(anchor,0,duration);end=Math.Clamp(end,0,duration);
        var start=dragged?Math.Min(anchor,end):anchor;
        var finish=dragged?Math.Max(anchor,end):Math.Min(duration,start+.18);
        if(finish-start<.02)
        {
            start=Math.Min(start,Math.Max(0,duration-.18));
            finish=Math.Min(duration,start+.18);
        }
        return finish>start?new(start,finish){Colour=colour}:null;
    }
    internal static int Place(VocalTiming timing,VocalMarkerHistory undo,double anchor,double end,bool dragged,int colour)
    {
        if(timing.Markers.Count>=VocalTiming.MarkerLimit||Placement(anchor,end,dragged,timing.Duration,colour) is not {} marker)return -1;
        undo.Capture(timing.Markers);timing.Markers.Add(marker);return timing.Markers.Count-1;
    }
    internal static bool Delete(VocalTiming timing,VocalMarkerHistory undo,int index)
    {
        if(index<0||index>=timing.Markers.Count)return false;
        undo.Capture(timing.Markers);timing.Markers.RemoveAt(index);return true;
    }
}

internal static class VocalTimingClock
{
    internal static bool TransportActive(bool session,bool preparing,double? playbackStartedAt,bool finished)
        =>session&&!finished&&(preparing||playbackStartedAt is not null);
    internal static bool AwaitingConfirmation(double now,double readyAt,double? playbackStartedAt)
    {
        var start=playbackStartedAt is { } actual&&double.IsFinite(actual)&&actual<=now?actual:readyAt;
        return double.IsFinite(now)&&double.IsFinite(start)&&now>=start&&now-start<10;
    }
    internal static bool Unreliable(double previous, double current, double elapsed, double speed)
        => !double.IsFinite(previous) || !double.IsFinite(current) || !double.IsFinite(elapsed) || !double.IsFinite(speed)
            || elapsed < 0 || elapsed > .35 || Math.Abs(speed - 1) > .02
            || current < previous - .15 || Math.Abs((current - previous) - elapsed) > .35;
}

internal static class VocalMarkerCapture
{
    internal static void PrepareGeneration(PendingVocalCapture pending,VocalTiming timing,ref double? hold,double now,double? position,Action remember)
    {
        if(!pending.HasEvents)return;
        if(position is not {} time||!double.IsFinite(time))
            throw new UserNoticeException("Wait for the animation timing to confirm your early vocal marks before generating.");
        pending.Flush(timing,ref hold,now,time,remember);
    }
    internal static bool Finish(VocalTiming timing, ref double? hold, double time, Action remember,int colour=0)
    {
        if (hold is not { } start) return false;
        hold = null;
        if (timing.Markers.Count >= VocalTiming.MarkerLimit) return false;
        var end = Math.Min(timing.Duration, Math.Max(start + .18, time));
        if (end <= start) return false;
        remember(); timing.Markers.Add(new(start, end){Colour=colour}); return true;
    }

    internal static void Sample(VocalTiming timing, ref double? hold, double time, bool pressed, bool held, Action remember,int colour=0)
    {
        if (!double.IsFinite(time) || time < 0 || time > timing.Duration) return;
        if (pressed && hold is not null) Finish(timing, ref hold, time, remember,colour);
        if ((pressed || held) && hold is null && time < timing.Duration && timing.Markers.Count < VocalTiming.MarkerLimit) hold = time;
        if (!held) Finish(timing, ref hold, time, remember,colour);
    }
}

// Keep early mouse events until the verified animation clock is available.
// Rebase them against that clock rather than treating detection time as zero.
internal sealed class PendingVocalCapture
{
    private readonly List<(double Clock, bool Pressed, bool Held,int Colour)> events = [];
    private bool held;
    internal int Colour {get;private set;}
    internal bool HasEvents=>events.Count>0;
    internal void Clear() { events.Clear(); held = false; }
    internal void Sample(double clock, bool pressed, bool down,int colour=0)
    {
        if (!double.IsFinite(clock)) return;
        if(pressed || down&&!held)Colour=colour;
        if ((pressed || down != held) && events.Count < VocalTiming.MarkerLimit * 2)
            events.Add((clock, pressed, down,Colour));
        held = down;
    }
    internal void Flush(VocalTiming timing, ref double? hold, double clock, double position, Action remember)
    {
        foreach (var entry in events)
        {
            var time = Math.Clamp(position - (clock - entry.Clock), 0, timing.Duration);
            VocalMarkerCapture.Sample(timing, ref hold, time, entry.Pressed, entry.Held, remember,entry.Colour);
        }
        Clear();
    }
}

public static partial class PapInspector
{
    internal static double ManualLipDuration(byte[] body)
    {
        body=ManualLipBodySource(body);
        var info = InspectDiagnostic(body, 16_000_000, allowPredictivePadding: true);
        if (info.PapAnimationCount != 1 || info.Motions.Count != 1 || ScheduledFacialCues(body).Length != 0 || ScheduledLipClips(body).Length != 0)
            throw new UserNoticeException("Create Lip Sync currently needs one body clip without an attached facial animation.");
        var duration = (double)info.Motions[0].Duration;
        if (!double.IsFinite(duration) || duration is <= 0 or > 300)
            throw new UserNoticeException("Create Lip Sync supports animations up to five minutes long.");
        PrepareSafeAnimation(body, "ManualLipBody", repair: false);
        return duration;
    }

    internal static byte[] CreateManualLip(byte[] nativeFace, YasMotionTransfer.FaceRig rig, string race,
        string face, string library, VocalTiming timing, CancellationToken token, float[]? preparedEnvelope = null)
    {
        timing.Validate();
        var source = nativeFace.ToArray();
        var info = InspectDiagnostic(source);
        if (info.PapAnimationCount != 1 || info.Motions.Count != 1) throw new UserNoticeException("The facial playback template is unavailable.");
        var envelope = preparedEnvelope ?? timing.Envelope(token);
        if (envelope.Length != (int)Math.Round(timing.Duration * 30) + 1 || envelope.Any(v => !float.IsFinite(v) || v < 0 || v > 1))
            throw new InvalidDataException("Invalid vocal envelope.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(info.TimelineOffset + 8));
        var cues = 0;
        for (var at = info.TimelineOffset + 12; count-- > 0;)
        {
            if (at < 0 || at > source.Length - 8) throw new InvalidDataException("Invalid facial timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(at + 4));
            if (size < 8 || size > source.Length - at) throw new InvalidDataException("Invalid facial timeline chunk.");
            if (source.AsSpan(at, 4).SequenceEqual("C009"u8))
            {
                if (size < 16) throw new InvalidDataException("Invalid facial motion cue.");
                BinaryPrimitives.WriteInt16LittleEndian(source.AsSpan(at + 10), 0);
                BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(at + 12), envelope.Length - 1); cues++;
            }
            if (source.AsSpan(at, 4).SequenceEqual("TMDH"u8))
            {
                if (size < 16) throw new InvalidDataException("Invalid facial duration cue.");
                BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(at + 12), envelope.Length - 1);
            }
            at += size;
        }
        if (cues != 1) throw new UserNoticeException("The facial playback template has an unsupported layout.");
        info.Motions[0].Duration = (float)timing.Duration;
        var motion = YasMotionTransfer.NaturalMouthFromEnvelope(rig, envelope, timing.Opening / 100f, token: token);
        var generated = WriteSampledPap(source, info, motion.Keys.Order().ToArray(), motion, envelope.Length,
            ushort.Parse(race[1..]), $"{race}{face}_0:mdl:j_kao", 16_000_000);
        generated = RouteLipTrack(generated, library, true, "cfxf_happysmile");
        return PrepareSafeAnimation(generated, "ManualLipGenerated", token, rig, repair: false);
    }
}
