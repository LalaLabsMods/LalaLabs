using System.Buffers.Binary;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static (byte[] Bytes,AudioMuteTimeline? Baseline) MuteAudio(byte[] original)
    {
        var start=ExpressionTimelineOffset(original);
        // Multiple independent timelines need explicit support, never edit only
        // the first and misleadingly report that the complete animation is muted.
        if(BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8))!=1)
            throw new InvalidDataException("Audio muting is not available for this multi-clip animation yet.");
        var timeline=original[start..];
        if(timeline.Length==12&&BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8))==0)return(original,null);
        var chunks=ExpressionChunks(timeline);
        if(BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(4))!=timeline.Length)
            throw new InvalidDataException("This animation has an unsupported audio timeline layout.");
        var sounds=chunks.Where(c=>c.Type=="C063").ToArray();
        if(sounds.Length==0)return(original,null);
        if(sounds.Any(c=>c.Length!=32))throw new InvalidDataException("This sound trigger format is not supported yet.");
        foreach(var sound in sounds)
        {
            var path=ExpressionString(timeline,sound.Offset,20);
            if(!path.EndsWith(".scd",StringComparison.OrdinalIgnoreCase)||path.Contains("..",StringComparison.Ordinal))
                throw new InvalidDataException("This sound trigger could not be verified safely.");
        }
        var events=chunks.Where(c=>c.Type.StartsWith('C')&&c.Length>=12).ToArray();
        var eventIds=events.Select(c=>BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset+8))).ToArray();
        if(eventIds.Distinct().Count()!=eventIds.Length)throw new InvalidDataException("This animation has ambiguous sound event identifiers.");
        var ids=sounds.Select(c=>BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset+8))).ToHashSet();
        var tracks=chunks.Where(c=>c.Type=="TMTR").ToArray();
        if(tracks.Any(c=>c.Length!=24))throw new InvalidDataException("This animation uses an unsupported sound track layout.");
        var edits=tracks.Select(c=>new AudioMuteTrack(c.Offset,ExpressionIds(timeline,c.Offset,12),[]))
            .Select(t=>t with{Muted=t.Original.Where(id=>!ids.Contains(id)).ToArray()})
            .Where(t=>!t.Original.SequenceEqual(t.Muted)).ToArray();
        if(edits.Length==0)return(original,null);
        var signature=AudioSignature(timeline,sounds);
        return(PatchAudioTracks(original,start,timeline,edits.Select(t=>(t.Offset,t.Muted))),new(signature,edits));
    }

    internal static byte[] RestoreAudio(byte[] current,AudioMuteTimeline baseline)
    {
        var start=ExpressionTimelineOffset(current);var timeline=current[start..];
        if(BinaryPrimitives.ReadUInt16LittleEndian(current.AsSpan(8))!=1)throw new InvalidDataException("The animation timeline changed. Audio could not be restored safely.");
        var chunks=ExpressionChunks(timeline);
        if(AudioSignature(timeline,chunks.Where(c=>c.Type=="C063").ToArray())!=baseline.SoundSignature
            ||baseline.Tracks.Any(t=>!chunks.Any(c=>c.Type=="TMTR"&&c.Length==24&&c.Offset==t.Offset)
                ||!ExpressionIds(timeline,t.Offset,12).SequenceEqual(t.Muted)))
            throw new InvalidDataException("The animation timeline changed. Audio could not be restored safely. Revert this animation to recover its original sound.");
        return PatchAudioTracks(current,start,timeline,baseline.Tracks.Select(t=>(t.Offset,t.Original)));
    }

    private static string AudioSignature(byte[] timeline,ExpressionChunk[] sounds)
        => ModScanner.Hash(sounds.SelectMany(c=>timeline.AsSpan(c.Offset,c.Length).ToArray()
            .Concat(System.Text.Encoding.UTF8.GetBytes(ExpressionString(timeline,c.Offset,20)))).ToArray());

    private static byte[] PatchAudioTracks(byte[] original,int start,byte[] timeline,IEnumerable<(int Offset,short[] Ids)> changes)
    {
        using var output=new MemoryStream();output.Write(timeline);
        var patches=new List<(int Track,int At,short[] Ids)>();
        foreach(var (track,ids) in changes)
        {
            patches.Add((track,checked((int)output.Position),ids));
            foreach(var id in ids)output.Write(BitConverter.GetBytes(id));
        }
        while(output.Length%4!=0)output.WriteByte(0);
        var updated=output.ToArray();BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(4),updated.Length);
        foreach(var (track,at,ids) in patches)
        {
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(track+12),ids.Length==0?0:at-track-8);
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(track+16),ids.Length);
            if(!ExpressionIds(updated,track,12).SequenceEqual(ids))throw new InvalidDataException("Audio track verification failed.");
        }
        // Payload, skeleton binding, all event definitions and other tracks stay
        // in place. Only selected track ID lists are redirected to appended data.
        return original.AsSpan(0,start).ToArray().Concat(updated).ToArray();
    }
}
