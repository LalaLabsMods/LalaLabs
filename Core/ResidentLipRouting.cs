using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static ScheduledFacialCue[] ResidentLipCompanions(byte[] body,string lipClip)
    {
        var start=ExpressionTimelineOffset(body);
        var size=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(start+4));
        if(size<12 || size>body.Length-start)throw new InvalidDataException("The resident lip schedule is truncated.");
        var timeline=body.AsSpan(start,size).ToArray();var chunks=ExpressionChunks(timeline);
        var lips=chunks.Where(c=>c.Type=="C010" && c.Length==40 && ExpressionString(timeline,c.Offset,32)==lipClip).ToArray();
        if(lips.Length!=1)throw new InvalidDataException("The resident lip performance needs one unambiguous body cue.");
        var active=chunks.Where(c=>c.Type=="TMTR" && c.Length==24).SelectMany(c=>ExpressionIds(timeline,c.Offset,12)).ToHashSet();
        if(!active.Contains(BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(lips[0].Offset+8))))
            throw new InvalidDataException("The resident mouth cue is not linked to an animation track.");
        var libraries=chunks.Where(c=>c.Type=="TMPP").ToArray();
        if(libraries.Length>1 || libraries.Any(c=>c.Length!=12))throw new InvalidDataException("Multiple facial libraries are unsupported.");
        var expressions=chunks.Where(c=>c.Type=="C010" && c.Length==40)
            .Select(c=>ExpressionString(timeline,c.Offset,32)).Where(n=>n.StartsWith("cfxf_",StringComparison.Ordinal)).Distinct().ToArray();
        if(expressions.Length==0)return [];
        if(libraries.Length!=1 || expressions.Length>4)throw new InvalidDataException("The facial companion library is unavailable.");
        var library=ExpressionString(timeline,libraries[0].Offset,8);
        if(library.Length is <1 or >64 || library.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_')
            || expressions.Any(n=>n.Length>=32 || n.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_')))
            throw new InvalidDataException("Unsupported facial companion identity.");
        return expressions.Select(n=>new ScheduledFacialCue(n,library)).ToArray();
    }

    internal static byte[] RouteUncompressedResidentBody(byte[] body,byte[] schedule,string lipClip,string library,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(ScheduledLipClips(body).Contains("cfxl_"+library))
            return RouteLipTrack(body,library,false,lipClip,bodyClip:0);
        var receiving=InspectDiagnostic(body,AnimationEditValueLimit,true);
        var source=InspectDiagnostic(schedule,AnimationEditValueLimit,true);
        if(receiving.PapAnimationCount is <1 or >128 || receiving.Motions.Count!=receiving.PapAnimationCount
            || source.Motions.Count==0 || source.Motions.Count!=source.PapAnimationCount
            || receiving.Status.StartsWith("Disk motion inspection unavailable:",StringComparison.Ordinal)
            || source.Status.StartsWith("Disk motion inspection unavailable:",StringComparison.Ordinal))
            throw new InvalidDataException($"Resident lip routing needs a completely inspected body. Body: {receiving.Motions.Count} parsed / {receiving.PapAnimationCount} declared; schedule: {source.Motions.Count} parsed / {source.PapAnimationCount} declared. No lip sync was installed.");
        var bodyMotion=Encoding.ASCII.GetString(body,receiving.InfoOffset,32).TrimEnd('\0');
        var scheduledMotion=Encoding.ASCII.GetString(schedule,source.InfoOffset,32).TrimEnd('\0');
        // Some exports include the final endpoint in one race's body duration
        // and omit it in another. Allow at most one 30fps schedule frame, with
        // a small float-rounding margin; do not rescale motion or schedule times.
        var bodyDuration=receiving.Motions[0].Duration;
        var scheduleDuration=source.Motions[0].Duration;
        var matchingDuration=float.IsFinite(bodyDuration) && float.IsFinite(scheduleDuration)
            && Math.Abs((double)bodyDuration-scheduleDuration)<=1d/30+.0001;
        if(!matchingDuration || bodyMotion!=scheduledMotion)
            throw new InvalidDataException(FormattableString.Invariant($"Resident lip schedule mismatch: prepared body '{bodyMotion}' ({receiving.Motions[0].Duration:R}s); scheduled body '{scheduledMotion}' ({source.Motions[0].Duration:R}s). No lip sync was installed."));
        var companions=ResidentLipCompanions(schedule,lipClip);
        if(ScheduledFacialCues(body).Any(c=>!companions.Any(p=>p.Motion==c.Motion)))
            throw new InvalidDataException("A replacement expression conflicts with the resident lip performance. Reset the expression before preparing the lip sync.");
        var size=BinaryPrimitives.ReadInt32LittleEndian(schedule.AsSpan(source.TimelineOffset+4));
        var timeline=schedule.AsSpan(source.TimelineOffset,size).ToArray();
        var originalSize=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(receiving.TimelineOffset+4));
        if(originalSize<12 || originalSize>body.Length-receiving.TimelineOffset)
            throw new InvalidDataException("The prepared primary body timeline is truncated.");
        var preservedTail=body[(receiving.TimelineOffset+originalSize)..];
        // Import the complete authored primary schedule so actor IDs, conditions,
        // relative pointers and the original lip/wink start times stay together.
        // Only this exact body motion is eligible; all prepared body samples remain.
        var chunks=ExpressionChunks(timeline);
        var bodyName=Encoding.ASCII.GetString(body,receiving.InfoOffset,32).TrimEnd('\0');
        foreach(var chunk in chunks.Where(c=>c.Type=="C009" && c.Length==24 || c.Type=="C010" && c.Length==40))
        {
            var name=ExpressionString(timeline,chunk.Offset,chunk.Type=="C009"?20:32);
            if(name!=bodyName && name!=lipClip && !companions.Any(c=>c.Motion==name))
                throw new InvalidDataException("The resident lip schedule references an unsupported additional motion.");
        }
        timeline=WithSadFaceLibrary(timeline,library);
        var staged=body[..receiving.TimelineOffset].Concat(timeline).Concat(preservedTail).ToArray();
        var result=RouteLipTrack(staged,library,false,lipClip,bodyClip:0);
        var finalSize=BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(receiving.TimelineOffset+4));
        if(!body.AsSpan(0,receiving.TimelineOffset).SequenceEqual(result.AsSpan(0,receiving.TimelineOffset))
            || !result.AsSpan(receiving.TimelineOffset+finalSize).SequenceEqual(preservedTail)
            || !ScheduledLipClips(result).Contains("cfxl_"+library))
            throw new InvalidDataException("The resident lip schedule changed body samples or failed routing.");
        return result;
    }
}
