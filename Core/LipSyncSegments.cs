using System.Buffers.Binary;
using System.Text;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    internal const string LipChatRecoveryScheduleNotice = "This animation isn’t compatible with ‘Continue after speaking in chat’. Turn that option off in Lip-sync settings, then apply your changes again.";
    internal sealed record LipSegments(int Frames, int Step, int Count);
    private static string SegmentName(int index) => $"cfxl_llseg_{index:D3}";
    // Keep the saved recovery schedule and every mouth sample intact. Blend the
    // expression into each independent clip rather than treating the library as
    // a single animation or rebuilding its timing from the original song.
    private static byte[] AddSegmentedLipExpression(byte[] source, YasMotionTransfer.FaceRig rig,
        int[] expressionBones, object?[] expressionPose, CancellationToken token)
    {
        SegmentLipFace(source, token); // Validate identities, count and timeline alignment first.
        var container = EditingContainer(source);
        if (container.Objects.Count != 2 + 2 * container.Bindings.Length)
            throw new InvalidDataException("This chat-recovery library has unsupported shared animation data.");
        var objects = container.Objects.Select(o => new Dictionary<string, object?>(o)).ToArray();
        for (var clip = 0; clip < container.Bindings.Length; clip++)
        {
            token.ThrowIfCancellationRequested();
            var bindingIndex = container.Bindings[clip];
            var binding = objects[bindingIndex];
            var animationIndex = Convert.ToInt32(binding["animation"]) - 1;
            var singleObjects = new[] { new Dictionary<string, object?>(objects[0]),
                new Dictionary<string, object?>(objects[1]), new Dictionary<string, object?>(binding),
                new Dictionary<string, object?>(objects[animationIndex]) };
            singleObjects[1]["bindings"] = new object?[] { 3 };
            singleObjects[1]["animations"] = new object?[] { 4 };
            singleObjects[2]["animation"] = 4;
            var hk = SerializeSummonObjects(container, singleObjects, [], token);
            var prefix = source[..26];
            BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(8), 1);
            BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(14), 26);
            BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(18), 66);
            BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(22), 66 + hk.Length);
            var header = source.AsSpan(container.Info + clip * 40, 40).ToArray();
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 0);
            var single = prefix.Concat(header).Concat(hk).Concat(SummonTimelineSlice(container, clip)).ToArray();
            var updated = EditingContainer(AddLipSyncExpression(single, rig, expressionBones, expressionPose, token));
            // The isolated one-clip PAP uses the ordinary single-clip worker.
            var updatedBinding = updated.Objects[updated.Bindings.Single()];
            objects[bindingIndex] = new(updatedBinding) { ["animation"] = binding["animation"] };
            objects[animationIndex] = new(updated.Objects[Convert.ToInt32(updatedBinding["animation"]) - 1]);
        }
        var combined = SerializeSummonObjects(container, objects, [], token);
        var result = source[..container.Havok].Concat(combined).Concat(source[container.Timeline..]).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(22), container.Havok + combined.Length);
        if (result.Length > LipSyncByteLimit) throw new InvalidDataException("The combined face exceeds the expression size limit.");
        var verified=EditingContainer(result);
        if(!source.AsSpan(container.Timeline).SequenceEqual(result.AsSpan(verified.Timeline))
            ||!container.Bindings.SequenceEqual(verified.Bindings)||verified.Objects.Count!=objects.Length)
            throw new InvalidDataException("The lip-sync expression changed its recovery schedule.");
        for(var index=0;index<objects.Length;index++)
            if(!SameSummonValue(objects[index],verified.Objects[index]))
                throw new InvalidDataException("The lip-sync expression failed clip verification.");
        SegmentLipFace(result, token);
        return result;
    }
    internal static bool HasSegmentedLipIdentity(byte[] source)
    {
        if (source.Length < 66) return false;
        int info = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(14));
        return info >= 26 && info <= source.Length - 40
            && Encoding.ASCII.GetString(source, info, 32).TrimEnd('\0') == SegmentName(0);
    }

    internal static void ValidateSegmentedLipTimelines(byte[] source)
    {
        if (!HasSegmentedLipIdentity(source)) return;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(8));
        int position = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(22));
        int alignment = position & 3;
        for (var i = 0; i < count; i++)
        {
            if (position < 26 || position > source.Length - 12 || !source.AsSpan(position, 4).SequenceEqual("TMLB"u8))
                throw new AnimationSafetyException("InvalidLipTimelinePadding", "This chat-recovery lip sync was created with invalid clip spacing. Re-prepare the lip sync before testing it.");
            int size = BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(position + 4));
            if (size < 12 || size > source.Length - position)
                throw new AnimationSafetyException("InvalidLipTimelinePadding", "The chat-recovery animation has invalid timeline boundaries. Re-prepare it before testing.");
            position += size;
            if (i < count - 1)
            {
                int padding = (4 - ((position - alignment) & 3)) & 3;
                if (position > source.Length - padding || source.AsSpan(position, padding).IndexOfAnyExcept((byte)0) >= 0)
                    throw new AnimationSafetyException("InvalidLipTimelinePadding", "This chat-recovery lip sync was created with invalid clip spacing. Re-prepare the lip sync before testing it.");
                position += padding;
            }
        }
        if (position != source.Length)
            throw new AnimationSafetyException("InvalidLipTimelinePadding", "The chat-recovery animation has unexpected trailing data. Re-prepare it before testing.");
    }

    internal static (byte[] Bytes, LipSegments Plan) SegmentLipFace(byte[] source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var container = EditingContainer(source);
        if (Encoding.ASCII.GetString(source, container.Info, 32).TrimEnd('\0') == SegmentName(0))
        {
            ValidateSegmentedLipTimelines(source);
            var inspected = InspectDiagnostic(source, AnimationEditValueLimit, true);
            if (inspected.Motions.Count != container.Bindings.Length || inspected.Motions.Count is < 1 or > 120)
                throw new InvalidDataException("The saved short lip clips cannot be verified.");
            for (var i = 0; i < inspected.Motions.Count; i++)
                if (Encoding.ASCII.GetString(source, container.Info + i * 40, 32).TrimEnd('\0') != SegmentName(i))
                    throw new InvalidDataException("The saved short lip clip identities do not match.");
            return (source, new((int)Math.Round(inspected.Motions.Sum(m => (double)m.Duration) * 30),
                (int)Math.Round(inspected.Motions[0].Duration * 30), inspected.Motions.Count));
        }
        if (container.Bindings.Length != 1 || container.Objects.Count != 4)
            throw new InvalidDataException("Chat recovery is not available for this combined facial library yet.");
        var binding = container.Objects[container.Bindings[0]];
        var motion = container.Objects[Convert.ToInt32(binding["animation"]) - 1];
        RequireIndependentFacialMotion(binding, motion);
        if (motion.GetValueOrDefault("$class") as string != "hkaInterleavedUncompressedAnimation"
            || motion.GetValueOrDefault("transforms") is not object?[] samples)
            throw new InvalidDataException("Chat recovery requires a prepared uncompressed facial animation.");
        var tracks = Convert.ToInt32(motion["numberOfTransformTracks"]);
        var duration = Convert.ToSingle(motion["duration"]);
        if (tracks < 1 || samples.Length % tracks != 0 || samples.Length / tracks < 2 || !float.IsFinite(duration) || duration <= 0)
            throw new InvalidDataException("The lip-sync frame dimensions are invalid.");
        int frames = samples.Length / tracks, intervals = frames - 1;
        if (Math.Abs(intervals / (double)duration - 30) > .02)
            throw new InvalidDataException("Chat recovery currently requires a 30-frame-per-second lip animation.");
        // Keep two-second clips for typical songs; three seconds for longer songs
        // so the library stays within the supported 128-clip limit.
        int step = Math.Max(60, (int)Math.Ceiling(intervals / 120d / 30) * 30);
        int count = (intervals + step - 1) / step;
        if (count is < 1 or > 120 || count * 40L + source.Length + 1024 * 1024 > AnimationEditByteLimit)
            throw new InvalidDataException("This lip-sync library is too large for chat recovery.");
        var plan = new LipSegments(intervals, step, count);
        var objects = new List<Dictionary<string, object?>> { new(container.Objects[0]), new(container.Objects[1]) };
        var bindings = new List<object?>(); var animations = new List<object?>();
        var timelines = new List<byte[]>();
        var timeline = SummonTimelineSlice(container, 0);
        var chunks = ExpressionChunks(timeline);
        var name = Encoding.ASCII.GetString(source, container.Info, 32).TrimEnd('\0');
        var cue = chunks.SingleOrDefault(c => c.Type == "C009" && c.Length == 24 && ExpressionString(timeline, c.Offset, 20) == name)
            ?? throw new InvalidDataException("The lip animation has no identifiable sample cue.");
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int length = Math.Min(step, intervals - i * step);
            var poses = new object?[(length + 1) * tracks];
            Array.Copy(samples, i * step * tracks, poses, 0, poses.Length);
            int b = objects.Count + 1, a = b + 1;
            objects.Add(new(binding) { ["animation"] = a });
            objects.Add(new(motion) { ["duration"] = length / 30f, ["transforms"] = poses });
            bindings.Add(b); animations.Add(a);
            using var data = new MemoryStream(); data.Write(timeline);
            int text = (int)data.Position; data.Write(Encoding.ASCII.GetBytes(SegmentName(i) + "\0"));
            while (data.Length % 4 != timeline.Length % 4) data.WriteByte(0);
            var t = data.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(4), t.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(cue.Offset + 10), 0);
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(cue.Offset + 12), length);
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(cue.Offset + 20), text - cue.Offset - 8);
            foreach (var header in chunks.Where(c => c.Type == "TMDH" && c.Length == 16))
                BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(header.Offset + 12), (ushort)length);
            timelines.Add(t);
        }
        objects[1]["bindings"] = bindings.ToArray(); objects[1]["animations"] = animations.ToArray();
        var hk = SerializeSummonObjects(container, objects, [], token);
        using var output = new MemoryStream();
        var prefix = source[..26];
        int havok = 26 + count * 40;
        BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(8), (ushort)count);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(14), 26);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(18), havok);
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(22), havok + hk.Length);
        output.Write(prefix);
        for (var i = 0; i < count; i++)
        {
            var header = source.AsSpan(container.Info, 40).ToArray(); header.AsSpan(0, 32).Clear();
            Encoding.ASCII.GetBytes(SegmentName(i)).CopyTo(header, 0);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), (short)i); output.Write(header);
        }
        output.Write(hk);
        int timelineAlignment = (int)(output.Position & 3);
        for (var i = 0; i < timelines.Count; i++)
        {
            output.Write(timelines[i]);
            // Native PAP loading aligns each following timeline relative to the
            // first timeline, even when modded Havok data ends off a 4-byte boundary.
            if (i < timelines.Count - 1)
                while (((output.Position - timelineAlignment) & 3) != 0) output.WriteByte(0);
        }
        var result = output.ToArray(); var verified = EditingContainer(result);
        ValidateSegmentedLipTimelines(result);
        if (verified.Bindings.Length != count || verified.Objects.Count != objects.Count)
            throw new InvalidDataException("The segmented lip library failed reference verification.");
        for (var i = 0; i < objects.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!SameSummonValue(objects[i], verified.Objects[i]))
                throw new InvalidDataException("The segmented lip library changed a mouth sample.");
        }
        return (result, plan);
    }

    // Changes only the matching lip scheduler track. Inactive reusable segment
    // entries allow on/off switches without accumulating clips or losing body edits.
    internal static byte[] ScheduleLipSegments(byte[] body, string library, LipSegments? plan, CancellationToken token)
    {
        int start = ExpressionTimelineOffset(body), position = start;
        using var output = new MemoryStream(); output.Write(body.AsSpan(0, start));
        for (var clip = 0; clip < BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(8)); clip++)
        {
            token.ThrowIfCancellationRequested();
            while (clip > 0 && position < body.Length && body[position] == 0) { output.WriteByte(0); position++; }
            if (position > body.Length - 12) throw new InvalidDataException("The body timeline is truncated.");
            int size = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(position + 4));
            if (size < 12 || size > body.Length - position) throw new InvalidDataException("Invalid body timeline length.");
            var t = body.AsSpan(position, size).ToArray();
            var chunks = ExpressionChunks(t);
            bool matching = chunks.Any(c => c.Type == "TMPP" && c.Length == 12 && ExpressionString(t, c.Offset, 8) == library);
            if (matching) t = ScheduleLipTimeline(t, chunks, library, plan);
            output.Write(t); position += size;
        }
        output.Write(body.AsSpan(position));
        return output.ToArray();
    }

    private static byte[] ScheduleLipTimeline(byte[] t, List<ExpressionChunk> chunks, string library, LipSegments? plan)
    {
        var scheduled = chunks.Where(c => c.Type == "TMTR" && c.Length == 24)
            .SelectMany(c => ExpressionIds(t, c.Offset, 12)).ToHashSet();
        string Name(ExpressionChunk c) => ExpressionString(t, c.Offset, 32);
        var cues = chunks.Where(c => c.Type == "C010" && c.Length == 40
            && (Name(c) == "cfxl_" + library || Name(c).StartsWith("cfxl_llseg_", StringComparison.Ordinal))).ToArray();
        var active = cues.Where(c => scheduled.Contains(BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset + 8)))).ToArray();
        if (active.Length == 0)
        {
            if (plan is not null && cues.Length > 0)
                throw new InvalidDataException("The lip-sync cue is not connected to an animation track.");
            return t;
        }
        // Ordinary routing must leave a valid continuous performance alone,
        // even when its authored schedule repeats the same lip cue.
        if (plan is null && active.All(c => Name(c) == "cfxl_" + library)) return t;
        if (active.Length > 1 && active.Any(c => Name(c) == "cfxl_" + library))
        {
            if (active.All(c => Name(c) == "cfxl_" + library)
                && active.Select(c => checked(BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(c.Offset + 10))
                    + BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(c.Offset + 12)))).Distinct().Count() == 1)
            {
                var collapsed = CollapseRepeatedLipCues(t, chunks, active);
                return ScheduleLipTimeline(collapsed, ExpressionChunks(collapsed), library, plan);
            }
            throw new InvalidDataException("Chat recovery is not available for multiple separate lip-sync performances in one timeline yet.");
        }
        var first = active.MinBy(c => BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(c.Offset + 10)))!;
        int begin = BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(first.Offset + 10));
        int end = active.Max(c => checked(BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(c.Offset + 10)) + BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(c.Offset + 12))));
        if (end <= begin || end > ushort.MaxValue || active.Any(c => BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(c.Offset + 12)) <= 0))
            throw new InvalidDataException("Chat recovery needs a finite continuous lip-sync schedule.");
        var ids = cues.Select(c => BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset + 8))).ToHashSet();
        var tracks = chunks.Where(c => c.Type == "TMTR" && c.Length == 24 && ExpressionIds(t, c.Offset, 12).Any(ids.Contains)).ToArray();
        if (tracks.Length != 1 || active.Any(c => !ExpressionIds(t, tracks[0].Offset, 12).Contains(BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset + 8)))))
            throw new InvalidDataException("Chat recovery needs one unambiguous lip-sync track.");
        int count = plan?.Count ?? 1;
        // An authored body cue can stop shortly before its facial asset ends.
        // Keep the same sample clock and omit segments wholly beyond that cue;
        // never stretch the song or schedule a clip with a negative duration.
        if (plan is not null)
        {
            if (plan.Step < 1 || plan.Count < 1 || plan.Frames < 1
                || plan.Count != (plan.Frames + (long)plan.Step - 1) / plan.Step
                || Math.Abs((long)end - begin - plan.Frames) > 60)
                throw new InvalidDataException(LipChatRecoveryScheduleNotice);
            count = Math.Min(plan.Count, checked((end - begin + plan.Step - 1) / plan.Step));
        }
        if (plan is not null && active.Length == count && Enumerable.Range(0, count).All(i =>
            active.Any(c => Name(c) == SegmentName(i)
                && BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(c.Offset + 10)) == begin + i * plan.Step))) return t;
        var reusable = cues.Where(c => c != first).OrderBy(c => c.Offset).ToList();
        int newCount = Math.Max(0, count - 1 - reusable.Count);
        if (chunks.Count + newCount > 4096) throw new InvalidDataException("The lip-sync timeline is too large.");
        // Insert at the header boundary; existing actor/track/event blocks move
        // together, so their relative pointers remain intact.
        var actors = chunks.Single(c => c.Type == "TMAL" && c.Length == 16);
        int insert = actors.Offset + actors.Length, added = newCount * 40;
        if (chunks.Where(c => c.Offset < insert).Any(c => c.Type is not ("TMDH" or "TMPP" or "TMAL")))
            throw new InvalidDataException("Unsupported lip-sync timeline headers.");
        int highest = chunks.Where(c => c.Length >= 12 && c.Type is not ("TMDH" or "TMPP" or "TMAL"))
            .Max(c => (int)BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset + 8)));
        if (highest + newCount > short.MaxValue) throw new InvalidDataException("Too many lip-sync cue identifiers.");
        using var data = new MemoryStream(); data.Write(t.AsSpan(0, insert));
        for (var i = 0; i < newCount; i++) data.Write(t.AsSpan(first.Offset, 40));
        data.Write(t.AsSpan(insert));
        var offsets = new List<int> { first.Offset + added }; offsets.AddRange(reusable.Take(count - 1).Select(c => c.Offset + added));
        for (var i = 0; i < newCount; i++) offsets.Add(insert + i * 40);
        var entries = new List<short> { BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(first.Offset + 8)) };
        entries.AddRange(reusable.Take(count - 1).Select(c => BinaryPrimitives.ReadInt16LittleEndian(t.AsSpan(c.Offset + 8))));
        for (var i = 0; i < newCount; i++) entries.Add((short)(highest + i + 1));
        var oldIds = ExpressionIds(t, tracks[0].Offset, 12);
        var combinedIds = oldIds.Where(id => !ids.Contains(id)).Concat(entries).ToArray();
        int list = (int)data.Position;
        using (var writer = new BinaryWriter(data, Encoding.UTF8, true)) foreach (var id in combinedIds) writer.Write(id);
        var names = new int[count];
        for (var i = 0; i < count; i++) { names[i] = (int)data.Position; data.Write(Encoding.ASCII.GetBytes((plan is null ? "cfxl_" + library : SegmentName(i)) + "\0")); }
        while (data.Length % 4 != t.Length % 4) data.WriteByte(0);
        var result = data.ToArray();
        void Int(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(at), value);
        Int(4, result.Length); Int(8, chunks.Count + newCount);
        foreach (var c in chunks.Where(c => c.Offset < insert && c.Type is "TMPP" or "TMAL")) Int(c.Offset + 8, BinaryPrimitives.ReadInt32LittleEndian(t.AsSpan(c.Offset + 8)) + added);
        int track = tracks[0].Offset + added; Int(track + 12, list - track - 8); Int(track + 16, combinedIds.Length);
        for (var i = 0; i < count; i++)
        {
            int at = offsets[i], frame = begin + (plan is null ? 0 : i * plan.Step);
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(at + 8), entries[i]);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(at + 10), (ushort)frame);
            Int(at + 12, i == count - 1 ? end - frame : plan!.Step);
            result[at + 20] = 0;
            result.AsSpan(at + 24, 8).Clear();
            if (plan is null) BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(at + 28), end - begin);
            Int(at + 32, names[i] - at - 8);
        }
        if (!ExpressionIds(result, track, 12).SequenceEqual(combinedIds)) throw new InvalidDataException("Lip-sync segment scheduling failed verification.");
        for (var i = 0; i < count; i++) if (ExpressionString(result, offsets[i], 32) != (plan is null ? "cfxl_" + library : SegmentName(i)))
            throw new InvalidDataException("Lip-sync segment identity verification failed.");
        return result;
    }

    // Legacy expression replacement could route a sequence of expression cues
    // to the same full-length lip motion. Equal end frames prove one overlapping
    // performance; collapse its repeated triggers before segmenting that song.
    private static byte[] CollapseRepeatedLipCues(byte[] timeline, List<ExpressionChunk> chunks, ExpressionChunk[] cues)
    {
        if (cues.Any(c => BinaryPrimitives.ReadInt32LittleEndian(timeline.AsSpan(c.Offset + 12)) <= 0))
            throw new InvalidDataException("Chat recovery needs a finite continuous lip-sync schedule.");
        var ids = cues.Select(c => BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset + 8))).ToHashSet();
        var tracks = chunks.Where(c => c.Type == "TMTR" && c.Length == 24
            && ExpressionIds(timeline, c.Offset, 12).Any(ids.Contains)).ToArray();
        if (tracks.Length == 0 || ids.Any(id => tracks.Count(c => ExpressionIds(timeline, c.Offset, 12).Contains(id)) != 1))
            throw new InvalidDataException("The repeated lip-sync cues have ambiguous track ownership.");
        var trackIds = tracks.Select(c => BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(c.Offset + 8))).ToHashSet();
        var owners = chunks.Where(c => c.Type == "TMAC" && c.Length == 28
            && ExpressionIds(timeline, c.Offset, 20).Any(trackIds.Contains)).ToArray();
        if (owners.Length != 1 || !trackIds.IsSubsetOf(ExpressionIds(timeline, owners[0].Offset, 20)))
            throw new InvalidDataException("The repeated lip-sync cues do not belong to one animation actor.");
        var first = cues.MinBy(c => BinaryPrimitives.ReadUInt16LittleEndian(timeline.AsSpan(c.Offset + 10)))!;
        var firstId = BinaryPrimitives.ReadInt16LittleEndian(timeline.AsSpan(first.Offset + 8));
        var firstTrack = tracks.Single(c => ExpressionIds(timeline, c.Offset, 12).Contains(firstId));
        using var output = new MemoryStream(); output.Write(timeline);
        var patches = new List<(int At, int List, short[] Ids)>();
        foreach (var track in tracks)
        {
            var remaining = ExpressionIds(timeline, track.Offset, 12).Where(id => !ids.Contains(id));
            var retained = (track == firstTrack ? remaining.Append(firstId) : remaining).ToArray();
            patches.Add((track.Offset, checked((int)output.Position), retained));
            foreach (var id in retained) output.Write(BitConverter.GetBytes(id));
        }
        while (output.Length % 4 != timeline.Length % 4) output.WriteByte(0);
        var result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length);
        foreach (var patch in patches)
        {
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(patch.At + 12), patch.Ids.Length == 0 ? 0 : patch.List - patch.At - 8);
            BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(patch.At + 16), patch.Ids.Length);
        }
        return result;
    }
}
