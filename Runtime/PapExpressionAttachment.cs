using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal static (bool Found, List<string> Paths) VfxReferences(byte[] original)
    {
        var start = ExpressionTimelineOffset(original);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8));
        return VfxTimelineReferences(original.AsSpan(start).ToArray(), count);
    }

    internal static (bool Found, List<string> Paths) VfxTimelineReferences(byte[] original, int count)
    {
        if (count is < 1 or > 128) throw new InvalidDataException("Invalid VFX timeline count.");
        var found = false;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        for (var index = 0; index < count; index++)
        {
            while (index > 0 && position < original.Length && original[position] == 0) position++;
            if (position > original.Length - 12) throw new InvalidDataException("Truncated VFX timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(position + 4));
            if (size < 12 || size > original.Length - position) throw new InvalidDataException("Invalid VFX timeline length.");
            var timeline = original.AsSpan(position, size).ToArray();
            var chunks = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) == 0 && size == 12
                ? [] : ExpressionChunks(timeline);
            foreach (var entry in chunks.Where(chunk => chunk.Type == "C012"))
            {
                found = true;
                if (entry.Length < 24) continue;
                var path = ExpressionString(timeline, entry.Offset, 20);
                if (path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)) paths.Add(path);
            }
            position += size;
        }
        return (found, paths.ToList());
    }

    internal static (byte[] Bytes, int Count) ScaleVfxTriggers(byte[] original, string target,
        Dictionary<string, float[]> baselines, Func<string, (string BaselinePath, string PreparedPath)>? prepareEffect = null,
        float triggerScale = .5f)
    {
        if (!float.IsFinite(triggerScale) || triggerScale is <= 0 or > 1)
            throw new InvalidDataException("Unsupported VFX trigger scale.");
        var start = ExpressionTimelineOffset(original);
        var position = start;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8));
        var effects = 0;
        var changed = false;
        using var output = new MemoryStream();
        output.Write(original.AsSpan(0, start));
        for (var index = 0; index < count; index++)
        {
            while (index > 0 && position < original.Length && original[position] == 0)
            { output.WriteByte(0); position++; }
            if (position > original.Length - 12) throw new InvalidDataException("Truncated VFX timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(position + 4));
            if (size < 12 || size > original.Length - position) throw new InvalidDataException("Invalid VFX timeline length.");
            var timeline = original.AsSpan(position, size).ToArray();
            // Empty timelines contain no effect triggers.
            var chunks = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) == 0
                && size == 12 ? [] : ExpressionChunks(timeline);
            using var edited = new MemoryStream();
            edited.Write(timeline);
            var patches = new List<(int Entry, int Field, int Data)>();
            var dataStart = chunks.Count == 0 ? 12 : chunks[^1].Offset + chunks[^1].Length;
            foreach (var entry in chunks.Where(chunk => chunk.Type == "C012"))
            {
                if (entry.Length != 72 || BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(entry.Offset + 36)) != 3)
                    throw new InvalidDataException("This VFX trigger uses an unsupported scale layout.");
                var path = ExpressionString(timeline, entry.Offset, 20);
                if (!path.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The VFX trigger has an unsupported effect path.");
                var effect = prepareEffect?.Invoke(path) ?? (BaselinePath: path, PreparedPath: path);
                var scale = checked(entry.Offset + 8 + BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(entry.Offset + 32)));
                if (scale < dataStart || scale > size - 12)
                    throw new InvalidDataException("The VFX scale pointer is outside timeline data.");
                var current = Enumerable.Range(0, 3).Select(axis => BinaryPrimitives.ReadSingleLittleEndian(timeline.AsSpan(scale + axis * 4))).ToArray();
                var key = $"{target}|{index}|{BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(entry.Offset + 8))}|{effect.BaselinePath}";
                if (!baselines.TryGetValue(key, out var baseline)) baselines[key] = baseline = current;
                if (baseline.Length != 3 || baseline.Concat(current).Any(value => !float.IsFinite(value) || Math.Abs(value) > 10000))
                    throw new InvalidDataException("The VFX scale is outside the supported range.");
                effects++;
                if (effect.PreparedPath != path)
                {
                    if (effect.PreparedPath.StartsWith('/')
                        || !effect.PreparedPath.EndsWith(".avfx", StringComparison.OrdinalIgnoreCase)
                        || effect.PreparedPath.Split('/').Any(segment => segment is ".." or "." or "")
                        || effect.PreparedPath.Any(character => character > 127 || char.IsControl(character) || character is '\\' or ':'))
                        throw new InvalidDataException("Invalid VFX game path.");
                    var pathOffset = checked((int)edited.Position);
                    edited.Write(Encoding.ASCII.GetBytes(effect.PreparedPath + "\0"));
                    while ((edited.Length - timeline.Length) % 4 != 0) edited.WriteByte(0);
                    patches.Add((entry.Offset, 20, pathOffset));
                }
                var desired = baseline.Select(value => value * triggerScale).ToArray();
                if (current.SequenceEqual(desired)) continue;
                // Give this cue its own vector, preserving any other fields sharing the old pointer.
                var appended = checked((int)edited.Position);
                foreach (var value in desired) edited.Write(BitConverter.GetBytes(value));
                patches.Add((entry.Offset, 32, appended));
            }
            if (patches.Count > 0)
            {
                timeline = edited.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(4), timeline.Length);
                foreach (var (entry, field, data) in patches)
                    BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(entry + field), data - entry - 8);
                changed = true;
            }
            output.Write(timeline);
            position += size;
        }
        output.Write(original.AsSpan(position));
        return (changed ? output.ToArray() : original, effects);
    }

    // Accept the earlier stock identity when upgrading already prepared mods.
    private const string LegacyLipTrackMotion = "cfxl_lip_nor1";

    // Change only the PAP scheduler identity; the Havok samples and all cue timing stay intact.
    internal static byte[] RouteLipTrack(byte[] original, string library, bool facial, string? originalMotion = null, int? bodyClip = null)
    {
        if (library.Length is < 1 or > 120 || library.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new InvalidDataException("Unsupported lip-sync library name.");
        var normal = "cfxf_" + library;
        // Stock names resolve to resident/face.pap before our custom library. Keep a custom
        // identity so the scheduler can resolve the song's own samples instead of stock speech.
        var desired = "cfxl_" + library;
        var timelineOffset = ExpressionTimelineOffset(original);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8));
        if(bodyClip is { } selected && (facial || selected<0 || selected>=count))
            throw new InvalidDataException("Invalid selected body timeline for lip routing.");
        var prefix = original.AsSpan(0, timelineOffset).ToArray();
        if (facial)
        {
            var info = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(14));
            var havok = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(18));
            if (count != 1 || info < 26 || info > havok - 40 || desired.Length >= 32)
                throw new InvalidDataException("Unsupported lip-sync animation header.");
            var name = Encoding.ASCII.GetString(prefix, info, 32).TrimEnd('\0');
            if (name != normal && name != desired && name != LegacyLipTrackMotion && name != originalMotion)
                throw new InvalidDataException("The lip-sync animation identity does not match its library.");
            if (BinaryPrimitives.ReadInt16LittleEndian(prefix.AsSpan(info + 32)) is not (17 or 19)
                || BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(info + 36)) != 1)
                throw new InvalidDataException("Unsupported lip-sync animation category.");
            prefix.AsSpan(info, 32).Clear();
            Encoding.ASCII.GetBytes(desired).CopyTo(prefix, info);
            BinaryPrimitives.WriteInt16LittleEndian(prefix.AsSpan(info + 32), 19);
        }
        using var output = new MemoryStream();
        output.Write(prefix);
        var position = timelineOffset;
        var changed = false;
        for (var index = 0; index < count; index++)
        {
            while (index > 0 && position < original.Length && original[position] == 0)
            { output.WriteByte(0); position++; }
            if (position > original.Length - 12) throw new InvalidDataException("Truncated lip-sync timeline.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(position + 4));
            if (size < 12 || size > original.Length - position) throw new InvalidDataException("Invalid lip-sync timeline length.");
            var timeline = original.AsSpan(position, size).ToArray();
            if(bodyClip is { } only && index!=only)
            { output.Write(timeline);position+=size;continue; }
            var chunks = ExpressionChunks(timeline);
            var matchingLibrary = facial || chunks.Any(chunk => chunk.Type == "TMPP" && chunk.Length == 12
                && ExpressionString(timeline, chunk.Offset, 8) == library)
                || originalMotion is not null && chunks.Any(chunk => chunk.Type == "C010" && chunk.Length == 40 && ExpressionString(timeline,chunk.Offset,32) == originalMotion);
            var entries = matchingLibrary ? chunks.Where(chunk => facial ? chunk.Type == "C009" && chunk.Length == 24
                : chunk.Type == "C010" && chunk.Length == 40).Where(chunk =>
                ExpressionString(timeline, chunk.Offset, facial ? 20 : 32) is var name
                && (name == normal || name == desired || name == LegacyLipTrackMotion || name == originalMotion)).ToArray() : [];
            var residentBody = !facial && originalMotion is not null && entries.Length > 0;
            changed |= entries.Length > 0;
            if (!facial)
            {
                // Let the custom lip motion run on its own clock so facial expressions
                // do not end it. Chat speech can still replace the custom lip motion;
                // this scheduling change does not prevent that separate interruption.
                // Keep the full cue, start/end values and unrelated motions intact.
                // Include already-routed names so re-preparation upgrades older output.
                foreach (var entry in entries) timeline[entry.Offset + 20] = 0;
            }
            entries = entries.Where(entry => ExpressionString(timeline, entry.Offset, facial ? 20 : 32) != desired).ToArray();
            if (entries.Length > 0)
            {
                // Append strings instead of shifting existing chunks or their relative pointers.
                using var edited = new MemoryStream();
                edited.Write(timeline);
                var nameOffset = checked((int)edited.Position);
                edited.Write(Encoding.ASCII.GetBytes(desired + "\0"));
                while (edited.Length % 4 != timeline.Length % 4) edited.WriteByte(0);
                timeline = edited.ToArray();
                BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(4), timeline.Length);
                foreach (var entry in entries)
                    BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(entry.Offset + (facial ? 20 : 32)), nameOffset - entry.Offset - 8);
                if (entries.Any(entry => ExpressionString(timeline, entry.Offset, facial ? 20 : 32) != desired))
                    throw new InvalidDataException("Lip-sync timeline routing failed verification.");
            }
            if (residentBody)
            {
                var libraries = ExpressionChunks(timeline).Where(c => c.Type == "TMPP").ToArray();
                if (libraries.Length > 1 || libraries.Any(c => c.Length != 12 || ExpressionString(timeline,c.Offset,8) != library))
                    throw new InvalidDataException("This resident lip-sync animation already loads another facial library. Combining those libraries is not supported yet.");
                if (libraries.Length == 0) timeline = WithSadFaceLibrary(timeline,library);
            }
            output.Write(timeline);
            position += size;
        }
        output.Write(original.AsSpan(position));
        if (facial && !changed) throw new InvalidDataException("No matching facial playback cue was found.");
        return !changed && !facial ? original : output.ToArray();
    }

    private sealed record ExpressionChunk(string Type, int Offset, int Length);

    internal static string[] ReferencedFacialLibraries(byte[] source)
    {
        var position=ExpressionTimelineOffset(source);
        var result=new HashSet<string>(StringComparer.Ordinal);
        for(var clip=0;clip<BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8));clip++)
        {
            while(clip>0&&position<source.Length&&source[position]==0)position++;
            if(position>source.Length-12)throw new InvalidDataException("The facial library timeline is truncated.");
            var length=BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(position+4));
            if(length<12||length>source.Length-position)throw new InvalidDataException("The facial library timeline length is invalid.");
            var timeline=source.AsSpan(position,length).ToArray();
            foreach(var chunk in ExpressionChunks(timeline).Where(c=>c.Type=="TMPP"&&c.Length==12))
                result.Add(ExpressionString(timeline,chunk.Offset,8));
            position+=length;
        }
        return result.ToArray();
    }

    // An incompatible legacy face must not be indexed against the modern face rig.
    // Unlink only its freeze events, retaining every body cue, library and relative
    // pointer. Leaving the face unforced uses the character's normal neutral pose.
    internal static byte[] SuppressLegacyFreezeCue(byte[] original)
        => SuppressScheduledFacialCues(original, legacyFreezeOnly: true);

    internal static byte[] RemoveAttachedFacialCues(byte[] original)
        => SuppressScheduledFacialCues(original, legacyFreezeOnly: false);

    // A native emote can have several body clips/timelines. Remove scheduled
    // faces from every timeline while keeping the Havok payload and entry table.
    internal static byte[] RemoveVanillaBodyFacialCues(byte[] original,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info=InspectDiagnostic(original,AnimationEditValueLimit);
        if(info.PapAnimationCount is <1 or >128||info.PapAnimationCount!=info.Motions.Count)
            throw new InvalidDataException("Unsupported vanilla body clip table.");
        for(var i=0;i<info.PapAnimationCount;i++)
        {
            var name=Encoding.ASCII.GetString(original,info.InfoOffset+i*40,32).TrimEnd('\0');
            if(name.StartsWith("cfxf_",StringComparison.Ordinal)||name.StartsWith("cfxl_",StringComparison.Ordinal))
                throw new UserNoticeException("This emote contains embedded facial clips that cannot be separated safely yet. Choose another source.");
        }
        if(info.PapAnimationCount==1)return RemoveAttachedFacialCues(original);
        using var output=new MemoryStream();output.Write(original.AsSpan(0,info.TimelineOffset));
        var at=info.TimelineOffset;
        for(var i=0;i<info.PapAnimationCount;i++)
        {
            token.ThrowIfCancellationRequested();
            while(i>0&&at<original.Length&&original[at]==0)at++;
            if(at>original.Length-12)throw new InvalidDataException("Missing vanilla body timeline.");
            var length=BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(at+4));
            if(length<12||length>original.Length-at)throw new InvalidDataException("Invalid vanilla body timeline size.");
            // The cue suppressor edits only timeline data. A temporary one-entry
            // envelope lets it operate on this timeline without touching others.
            var single=original.AsSpan(0,info.TimelineOffset).ToArray().Concat(original.AsSpan(at,length).ToArray()).ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(single.AsSpan(8),1);
            var cleaned=RemoveAttachedFacialCues(single);
            while(output.Length%4!=at%4)output.WriteByte(0);
            output.Write(cleaned.AsSpan(info.TimelineOffset));at+=length;
        }
        if(original.AsSpan(at).ContainsAnyExcept((byte)0))throw new InvalidDataException("Unexpected vanilla timeline trailing data.");
        var result=output.ToArray();
        _=InspectDiagnostic(result,AnimationEditValueLimit);
        return result;
    }

    internal sealed record ScheduledFacialCue(string Motion, string Library);

    internal static ScheduledFacialCue[] ScheduledFacialCues(byte[] original)
    {
        if (BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8)) != 1) return [];
        var timeline = original.AsSpan(ExpressionTimelineOffset(original)).ToArray();
        if (timeline.Length >= 12 && BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) == 0) return [];
        var chunks = ExpressionChunks(timeline);
        var libraries = chunks.Where(c => c.Type == "TMPP" && c.Length == 12).ToArray();
        if (libraries.Length != 1) return [];
        var library = ExpressionString(timeline, libraries[0].Offset, 8);
        var active = chunks.Where(c => c.Type == "TMTR" && c.Length == 24)
            .SelectMany(c => ExpressionIds(timeline, c.Offset, 12)).ToHashSet();
        return chunks.Where(c => c.Type == "C010" && c.Length == 40 || c.Type == "C009" && c.Length == 24)
            .Where(c => active.Contains(BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset + 8))))
            .Select(c => new ScheduledFacialCue(ExpressionString(timeline, c.Offset, c.Type == "C010" ? 32 : 20), library))
            .Where(c => c.Motion.StartsWith("cfxf_", StringComparison.Ordinal)).Distinct().ToArray();
    }

    internal static bool BodyLipLibraryMatches(byte[] original, string library)
    {
        if (BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8)) != 1) return false;
        var timeline = original.AsSpan(ExpressionTimelineOffset(original)).ToArray();
        var libraries = ExpressionChunks(timeline).Where(c => c.Type == "TMPP" && c.Length == 12).ToArray();
        return libraries.Length == 1 && ExpressionString(timeline, libraries[0].Offset, 8) == library;
    }

    internal static byte[] ReplaceManualLipCue(byte[] original, byte[] vanillaCry, string library,
        IReadOnlyCollection<string> approvedMotions, double duration)
    {
        var start = ExpressionTimelineOffset(original);
        var sourceTimeline = original.AsSpan(start).ToArray();
        var chunks = ExpressionChunks(sourceTimeline);
        var active = chunks.Where(c => c.Type == "TMTR" && c.Length == 24)
            .SelectMany(c => ExpressionIds(sourceTimeline, c.Offset, 12)).ToHashSet();
        var cue = chunks.FirstOrDefault(c => c.Type == "C010" && c.Length == 40
            && active.Contains(BinaryPrimitives.ReadInt16LittleEndian(sourceTimeline.AsSpan(c.Offset + 8)))
            && approvedMotions.Contains(ExpressionString(sourceTimeline, c.Offset, 32)))
            ?? throw new UserNoticeException("This lip-sync connection cannot be replaced safely yet.");
        var id = BinaryPrimitives.ReadInt16LittleEndian(sourceTimeline.AsSpan(cue.Offset + 8));
        var tracks = chunks.Where(c => c.Type == "TMTR" && c.Length == 24 && ExpressionIds(sourceTimeline, c.Offset, 12).Contains(id)).ToArray();
        if (tracks.Length != 1) throw new UserNoticeException("The existing lip-sync track is ambiguous and cannot be replaced safely.");
        var cleaned = RemoveAttachedFacialCues(original);
        var timeline = cleaned.AsSpan(start).ToArray();
        var native = vanillaCry.AsSpan(ExpressionTimelineOffset(vanillaCry)).ToArray();
        var template = ExpressionChunks(native).Single(c => c.Type == "C010" && c.Length == 40 && ExpressionString(native, c.Offset, 32) == "cfxf_cry");
        native.AsSpan(template.Offset, 40).CopyTo(timeline.AsSpan(cue.Offset, 40));
        BinaryPrimitives.WriteInt16LittleEndian(timeline.AsSpan(cue.Offset + 8), id);
        BinaryPrimitives.WriteInt16LittleEndian(timeline.AsSpan(cue.Offset + 10), 0);
        BinaryPrimitives.WriteInt32LittleEndian(timeline.AsSpan(cue.Offset + 12), checked((int)Math.Round(duration * 30)));
        timeline[cue.Offset + 20] = 0;
        using var output = new MemoryStream(); output.Write(timeline);
        var listAt = checked((int)output.Position);
        foreach (var retained in ExpressionIds(timeline, tracks[0].Offset, 12)) output.Write(BitConverter.GetBytes(retained));
        output.Write(BitConverter.GetBytes(id));
        var nameAt = checked((int)output.Position);
        output.Write(Encoding.ASCII.GetBytes("cfxl_" + library + "\0"));
        while (output.Length % 4 != timeline.Length % 4) output.WriteByte(0);
        var updated = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(4), updated.Length);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(cue.Offset + 32), nameAt - cue.Offset - 8);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(tracks[0].Offset + 12), listAt - tracks[0].Offset - 8);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(tracks[0].Offset + 16), ExpressionIds(timeline, tracks[0].Offset, 12).Length + 1);
        updated = WithSadFaceLibrary(updated, library);
        var result = new byte[start + updated.Length];
        original.AsSpan(0, start).CopyTo(result); updated.CopyTo(result, start);
        if (!ScheduledLipClips(result).SequenceEqual(new[] { "cfxl_" + library }) || ScheduledFacialCues(result).Length != 0)
            throw new InvalidDataException("Replacement lip-sync connection failed validation.");
        return result;
    }

    internal static byte[] RestoreValidatedFacialCues(byte[] original, byte[] repaired, Func<ScheduledFacialCue, bool> validate)
    {
        var accepted = ScheduledFacialCues(original).Where(validate).ToHashSet();
        if (accepted.Count == 0) return repaired;
        var timeline = original.AsSpan(ExpressionTimelineOffset(original));
        var prefix = repaired.AsSpan(0, ExpressionTimelineOffset(repaired));
        var result = new byte[checked(prefix.Length + timeline.Length)];
        prefix.CopyTo(result); timeline.CopyTo(result.AsSpan(prefix.Length));
        // Restore the original schedule, then disconnect only unvalidated cues.
        // Havok/body bytes and animation-info fields remain those of the repair.
        return SuppressScheduledFacialCues(result, false, accepted.Select(c => c.Motion).ToHashSet(StringComparer.Ordinal));
    }

    private static byte[] SuppressScheduledFacialCues(byte[] original, bool legacyFreezeOnly, HashSet<string>? retainedMotions = null)
    {
        var start = ExpressionTimelineOffset(original);
        if (BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8)) != 1) return original;
        var timeline = original.AsSpan(start).ToArray();
        if (timeline.Length >= 12 && BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8)) == 0) return original;
        var chunks = ExpressionChunks(timeline);
        var libraries = chunks.Where(c => c.Type == "TMPP").ToArray();
        if (legacyFreezeOnly && (libraries.Length != 1 || libraries[0].Length != 12
            || ExpressionString(timeline, libraries[0].Offset, 8) != "freeze")) return original;
        var faces = chunks.Where(c => c.Type == "C010" && c.Length == 40 || !legacyFreezeOnly && c.Type == "C009" && c.Length == 24)
            .Where(c => ExpressionString(timeline, c.Offset, c.Type == "C009" ? 20 : 32) is var name
                && (name.StartsWith("cfxf_", StringComparison.Ordinal) || !legacyFreezeOnly && name.StartsWith("cfxl_", StringComparison.Ordinal))
                && retainedMotions?.Contains(name) != true).ToArray();
        if (faces.Length == 0 || legacyFreezeOnly && faces.Any(c => ExpressionString(timeline, c.Offset, 32) != "cfxf_freeze")) return original;
        var ids = faces.Select(c => BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset + 8))).ToHashSet();
        var events = chunks.Where(c => c.Type.StartsWith('C') && c.Length >= 12).ToArray();
        if (events.Select(c => BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset + 8))).Distinct().Count() != events.Length)
            throw new InvalidDataException("Ambiguous facial event identifiers.");
        using var output = new MemoryStream(); output.Write(timeline);
        var patches = new List<(int Track, int Offset, int Count)>();
        foreach (var track in chunks.Where(c => c.Type == "TMTR" && c.Length == 24))
        {
            var prior = ExpressionIds(timeline, track.Offset, 12);
            var retained = prior.Where(id => !ids.Contains(id)).ToArray();
            if (retained.Length == prior.Length) continue;
            var offset = checked((int)output.Position);
            foreach (var id in retained) output.Write(BitConverter.GetBytes(id));
            patches.Add((track.Offset, offset, retained.Length));
        }
        if (patches.Count == 0) return original;
        while (output.Length % 4 != timeline.Length % 4) output.WriteByte(0);
        var updated = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(4), updated.Length);
        foreach (var (track, offset, count) in patches)
        {
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(track + 12), count == 0 ? 0 : offset - track - 8);
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(track + 16), count);
        }
        if (chunks.Where(c => c.Type == "TMTR" && c.Length == 24)
            .Any(c => ExpressionIds(updated, c.Offset, 12).Any(ids.Contains)))
            throw new InvalidDataException("A removed facial cue remained scheduled.");
        return original.AsSpan(0, start).ToArray().Concat(updated).ToArray();
    }

    internal static byte[] AddVanillaSad(byte[] original, byte[] vanillaCry) =>
        AddVanillaExpression(original, vanillaCry, "cfxf_cry", "cry");

    internal static byte[] AddVanillaExpression(byte[] original, byte[] vanillaCry, string motionName, string? libraryName,
        bool? fullAnimation = null)
    {
        var nativeOffset = ExpressionTimelineOffset(vanillaCry);
        var native = ExpressionChunks(vanillaCry.AsSpan(nativeOffset).ToArray());
        var nativeFace = native.Single(chunk => chunk.Type == "C010" && chunk.Length == 40);
        var nativeTimeline = vanillaCry.AsSpan(nativeOffset).ToArray();
        if (ExpressionString(nativeTimeline, nativeFace.Offset, 32) != "cfxf_cry")
            throw new InvalidDataException("The installed vanilla crying emote has an unexpected expression entry.");
        var template = nativeTimeline.AsSpan(nativeFace.Offset, 40).ToArray();

        var timelineOffset = ExpressionTimelineOffset(original);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(8));
        var position = timelineOffset;
        using var output = new MemoryStream();
        output.Write(original.AsSpan(0, timelineOffset));
        for (var index = 0; index < count; index++)
        {
            if (index > 0)
            {
                while (position < original.Length && original[position] == 0)
                {
                    output.WriteByte(0);
                    position++;
                }
            }
            if (position > original.Length - 12)
                throw new InvalidDataException("The animation timeline is truncated.");
            var size = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(position + 4));
            if (size < 12 || size > original.Length - position)
                throw new InvalidDataException("The animation timeline length is invalid.");
            var sourceTimeline = original.AsSpan(position, size).ToArray();
            var sourceChunks = ExpressionChunks(sourceTimeline);
            var sourceTracks=sourceChunks.Where(c=>c.Type=="TMTR"&&c.Length==24).ToArray();
            var activeCues=sourceTracks.SelectMany(c=>ExpressionIds(sourceTimeline,c.Offset,12)).ToHashSet();
            if (sourceChunks.Any(c => c.Type == "C010" && c.Length == 40
                    &&(sourceTracks.Length==0||activeCues.Contains(BinaryPrimitives.ReadInt16LittleEndian(sourceTimeline.AsSpan(c.Offset+8))))
                    && ExpressionString(sourceTimeline, c.Offset, 32).StartsWith("cfxl_", StringComparison.Ordinal))
                && (libraryName is null || !sourceChunks.Any(c => c.Type == "TMPP" && c.Length == 12
                    && ExpressionString(sourceTimeline, c.Offset, 8) == libraryName)))
                throw new UserNoticeException("This animation already uses a lip-sync library. Choose an expression on its lip-sync animation instead, so its mouth movements are kept.");
            var timeline = AttachSadTimeline(sourceTimeline, template, motionName, fullAnimation);
            output.Write(libraryName is null || ReferenceEquals(timeline, sourceTimeline) ? timeline : WithSadFaceLibrary(timeline, libraryName));
            position += size;
        }
        output.Write(original.AsSpan(position));
        var prepared = output.ToArray();
        if (!prepared.AsSpan(0, timelineOffset).SequenceEqual(original.AsSpan(0, timelineOffset)))
            throw new InvalidDataException("Attaching the expression changed the body animation data.");
        return prepared;
    }

    private static byte[] WithSadFaceLibrary(byte[] timeline, string libraryName)
    {
        var chunks = ExpressionChunks(timeline);
        if (chunks[0] is not { Type: "TMDH", Length: 16 })
            throw new InvalidDataException("Unsupported face library timeline header.");
        var libraries = chunks.Where(chunk => chunk.Type == "TMPP").ToArray();
        if (libraries.Length > 1 || libraries.Any(chunk => chunk.Length != 12))
            throw new InvalidDataException("Unsupported face library header layout.");
        const int headerOffset = 28;
        using var output = new MemoryStream();
        if (libraries.Length == 0)
        {
            if (chunks[1] is not { Type: "TMAL", Offset: headerOffset })
                throw new InvalidDataException("The timeline actor list is not in the expected header position.");
            output.Write(timeline.AsSpan(0, headerOffset));
            output.Write("TMPP"u8);
            output.Write(BitConverter.GetBytes(12));
            output.Write(new byte[4]);
            // The actor list and its referenced data move together, retaining their relative offsets.
            output.Write(timeline.AsSpan(headerOffset));
        }
        else output.Write(timeline);
        var library = libraries.Length == 0 ? headerOffset : libraries[0].Offset;
        var path = checked((int)output.Position);
        // Stock PAPs use a nonresident face library stem here, such as "smile".
        output.Write(Encoding.ASCII.GetBytes(libraryName + "\0"));
        while (output.Length % 4 != timeline.Length % 4) output.WriteByte(0);
        var result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), chunks.Count + (libraries.Length == 0 ? 1 : 0));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(library + 8), path - library - 8);
        if (ExpressionChunks(result).Count(chunk => chunk.Type == "TMPP") != 1
            || ExpressionString(result, library, 8) != libraryName)
            throw new InvalidDataException("The Sad face library reference failed verification.");
        return result;
    }

    private static int ExpressionTimelineOffset(byte[] pap)
    {
        if (pap.Length < 66 || pap.Length > 64 * 1024 * 1024 || !pap.AsSpan(0, 4).SequenceEqual("pap "u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(pap.AsSpan(4)) != 0x20001 || pap[12] != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(pap.AsSpan(8)) is < 1 or > 128)
            throw new InvalidDataException("This test needs a supported human animation PAP.");
        var offset = BinaryPrimitives.ReadInt32LittleEndian(pap.AsSpan(22));
        var havok = BinaryPrimitives.ReadInt32LittleEndian(pap.AsSpan(18));
        if (havok < 26 || offset < havok || offset > pap.Length - 12)
            throw new InvalidDataException("The PAP timeline offset is invalid.");
        return offset;
    }

    private static List<ExpressionChunk> ExpressionChunks(byte[] timeline)
    {
        if (timeline.Length < 12 || !timeline.AsSpan(0, 4).SequenceEqual("TMLB"u8))
            throw new InvalidDataException("No supported animation timeline was found.");
        var size = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(4));
        var count = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(8));
        if (size > timeline.Length || size < 12 || count is < 2 or > 4096)
            throw new InvalidDataException("The timeline item count or length is invalid.");
        var chunks = new List<ExpressionChunk>();
        var position = 12;
        for (var index = 0; index < count; index++)
        {
            if (position > size - 8) throw new InvalidDataException("The timeline item header is truncated.");
            var length = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(position + 4));
            if (length < 8 || length > size - position) throw new InvalidDataException("The timeline item length is invalid.");
            chunks.Add(new(Encoding.ASCII.GetString(timeline, position, 4), position, length));
            position += length;
        }
        return chunks;
    }

    private static string ExpressionString(byte[] timeline, int chunk, int field)
    {
        if (chunk + field > timeline.Length - 4) throw new InvalidDataException("Invalid expression string field.");
        var offset = checked(chunk + 8 + BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk + field)));
        if (offset < 0 || offset >= timeline.Length) throw new InvalidDataException("Invalid expression string offset.");
        var end = Array.IndexOf(timeline, (byte)0, offset);
        if (end < 0) throw new InvalidDataException("Unterminated expression name.");
        return Encoding.UTF8.GetString(timeline, offset, end - offset);
    }

    private static short[] ExpressionIds(byte[] timeline, int chunk, int field)
    {
        var count = BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk + field + 4));
        var offset = checked(chunk + 8 + BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk + field)));
        if (count is < 0 or > 4096 || offset < 0 || offset > timeline.Length - count * 2)
            throw new InvalidDataException("Invalid timeline ID list.");
        return Enumerable.Range(0, count).Select(index => BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(offset + index * 2))).ToArray();
    }

    private static byte[] AttachSadTimeline(byte[] timeline, byte[] template, string motionName, bool? fullAnimation)
    {
        var chunks = ExpressionChunks(timeline);
        var facialTracks=chunks.Where(c=>c.Type=="TMTR"&&c.Length==24).ToArray();
        var active=facialTracks.SelectMany(c=>ExpressionIds(timeline,c.Offset,12)).ToHashSet();
        var facialEntries = chunks.Where(chunk => chunk.Type == "C010" && chunk.Length == 40
            &&(facialTracks.Length==0||active.Contains(BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(chunk.Offset+8))))
            && ExpressionString(timeline, chunk.Offset, 32).StartsWith("cfxf_", StringComparison.Ordinal)).ToArray();
        // No original expression means no expression window to replace.
        if (fullAnimation == false && facialEntries.Length == 0) return timeline;
        var bodyEntries = chunks.Where(chunk => chunk.Type == "C009" && chunk.Length == 24
                || chunk.Type == "C010" && chunk.Length == 40
                    && !ExpressionString(timeline, chunk.Offset, 32).StartsWith("cfxf_", StringComparison.Ordinal)).ToArray();
        var indefinite = bodyEntries.Any(chunk => BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk.Offset + 12)) == -1);
        if (bodyEntries.Any(chunk => BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk.Offset + 12)) < -1))
            throw new InvalidDataException("The body timeline contains an invalid negative duration.");
        var bodyEnd = indefinite ? -1 : bodyEntries.Select(chunk => checked((int)BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(chunk.Offset + 10))
                + BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(chunk.Offset + 12))))
            .DefaultIfEmpty(Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(chunks[0].Offset + 12))))
            .Max();
        if (!indefinite && bodyEnd is < 1 or > 1_000_000) throw new InvalidDataException("The body timeline duration is outside the expression test limits.");
        if (facialEntries.Length > 0)
        {
            using var replacement = new MemoryStream();
            replacement.Write(timeline);
            var nameOffset = checked((int)replacement.Position);
            replacement.Write(Encoding.ASCII.GetBytes(motionName + "\0"));
            while (replacement.Length % 4 != timeline.Length % 4) replacement.WriteByte(0);
            var modified = replacement.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(modified.AsSpan(4), modified.Length);
            foreach (var entry in facialEntries)
            {
                BinaryPrimitives.WriteInt32LittleEndian(modified.AsSpan(entry.Offset + 32), nameOffset - entry.Offset - 8);
                if (fullAnimation == false) continue; // Retain authored start, end, flags and playback parameters.
                if (fullAnimation == true) BinaryPrimitives.WriteUInt16LittleEndian(modified.AsSpan(entry.Offset + 10), 0);
                var start = BinaryPrimitives.ReadUInt16LittleEndian(modified.AsSpan(entry.Offset + 10));
                BinaryPrimitives.WriteInt32LittleEndian(modified.AsSpan(entry.Offset + 12), indefinite ? -1 : Math.Max(1, bodyEnd - start));
                modified[entry.Offset + 20] = 1; // Hold the expression for the timeline's specified duration.
                BinaryPrimitives.WriteSingleLittleEndian(modified.AsSpan(entry.Offset + 24), 0);
                BinaryPrimitives.WriteSingleLittleEndian(modified.AsSpan(entry.Offset + 28), 1);
            }
            if (fullAnimation == true && facialEntries.Length > 1)
            {
                // One continuous cue, rather than overlapping replacements of every original cue.
                var removed = facialEntries.Skip(1).Select(e => BinaryPrimitives.ReadInt16LittleEndian(modified.AsSpan(e.Offset + 8))).ToHashSet();
                foreach (var track in facialTracks)
                {
                    var kept = ExpressionIds(modified, track.Offset, 12).Where(id => !removed.Contains(id)).ToArray();
                    var list = track.Offset + 8 + BinaryPrimitives.ReadInt32LittleEndian(modified.AsSpan(track.Offset + 12));
                    for (var i = 0; i < kept.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(modified.AsSpan(list + i * 2), kept[i]);
                    BinaryPrimitives.WriteInt32LittleEndian(modified.AsSpan(track.Offset + 16), kept.Length);
                }
            }
            if (facialEntries.Any(entry => ExpressionString(modified, entry.Offset, 32) != motionName)
                || ExpressionChunks(modified).Count != chunks.Count)
                throw new InvalidDataException("The Sad facial cue replacement failed verification.");
            return modified;
        }
        var actorHeader=chunks.SingleOrDefault(c=>c.Type=="TMAL");
        if (chunks[0] is not { Type: "TMDH", Length: 16 } || actorHeader is not { Length: 16 }
            ||chunks.TakeWhile(c=>c!=actorHeader).Any(c=>c.Type is not ("TMDH" or "TMPP"))
            || chunks.Count(chunk => chunk.Type == "TMAC") != 1)
            throw new InvalidDataException("Adding an expression currently requires a supported single-actor timeline.");
        var actor = chunks.Single(chunk => chunk.Type == "TMAC");
        if (actor.Length != 28) throw new InvalidDataException("Unsupported animation actor layout.");
        var tracks = ExpressionIds(timeline, actor.Offset, 20);
        var actorIds = ExpressionIds(timeline, actorHeader.Offset, 8);
        if (actorIds.Length != 1 || actorIds[0] != BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(actor.Offset + 8)))
            throw new InvalidDataException("The timeline actor list does not match its animation actor.");
        var ids = chunks.Where(chunk => chunk.Type is not ("TMDH" or "TMPP" or "TMAL") && chunk.Length >= 12)
            .Select(chunk => BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(chunk.Offset + 8))).ToArray();
        if (ids.Length == 0 || ids.Any(id => id < 0) || ids.Distinct().Count() != ids.Length || ids.Max() > short.MaxValue - 2)
            throw new InvalidDataException("Unsupported timeline identifiers.");
        var trackId = (short)(ids.Max() + 1);
        var entryId = (short)(trackId + 1);
        var insert = actorHeader.Offset + actorHeader.Length;
        const int addedItems = 24 + 40;
        using var output = new MemoryStream();
        output.Write(timeline.AsSpan(0, insert));
        var newTrack = checked((int)output.Position);
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write("TMTR"u8);
        writer.Write(24);
        writer.Write(trackId);
        writer.Write((short)0);
        writer.Write(0); // Entry list offset is filled after appending the IDs.
        writer.Write(1);
        writer.Write(0); // No Lua condition.
        var newEntry = checked((int)output.Position);
        writer.Write(template);
        output.Write(timeline.AsSpan(insert));
        var actorList = checked((int)output.Position);
        foreach (var track in tracks) writer.Write(track);
        writer.Write(trackId);
        var entryList = checked((int)output.Position);
        writer.Write(entryId);
        var expressionName = checked((int)output.Position);
        writer.Write(Encoding.ASCII.GetBytes(motionName + "\0"));
        // Keep each following PAP timeline's original four-byte alignment.
        while (output.Length % 4 != timeline.Length % 4) writer.Write((byte)0);
        var result = output.ToArray();
        void Int(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(offset), value);
        void Short(int offset, short value) => BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(offset), value);
        Int(4, result.Length);
        Int(8, chunks.Count + 2);
        Int(actorHeader.Offset + 8, BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(actorHeader.Offset + 8)) + addedItems);
        foreach(var library in chunks.Where(c=>c.Type=="TMPP"&&c.Length==12&&c.Offset<insert))
        {
            var offset=BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(library.Offset+8));
            if(library.Offset+8+offset>=insert)Int(library.Offset+8,offset+addedItems);
        }
        var shiftedActor = actor.Offset + addedItems;
        Int(shiftedActor + 20, actorList - shiftedActor - 8);
        Int(shiftedActor + 24, tracks.Length + 1);
        Int(newTrack + 12, entryList - newTrack - 8);
        Short(newEntry + 8, entryId);
        Short(newEntry + 10, 0);
        Int(newEntry + 12, bodyEnd);
        if (indefinite || fullAnimation == true) result[newEntry + 20] = 1; // Hold through the body timeline.
        Int(newEntry + 32, expressionName - newEntry - 8);
        if (ExpressionChunks(result).Count != chunks.Count + 2 || ExpressionString(result, newEntry, 32) != motionName
            || !ExpressionIds(result, shiftedActor, 20).SequenceEqual(tracks.Append(trackId))
            || !ExpressionIds(result, newTrack, 12).SequenceEqual([entryId]))
            throw new InvalidDataException("The attached expression failed timeline verification.");
        return result;
    }
}
