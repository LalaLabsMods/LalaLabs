using System.Text.Json.Nodes;

namespace LalaLabs;

// One copy per destination during a capture. Never continually restore offsets:
// the user must remain free to edit, undo or reset them in LivePose afterwards.
internal sealed class LivePoseTransitionTransfer
{
    private readonly HashSet<(ushort Main, ushort Secondary)> attempted = [];

    internal string? Prepare(string json, (ushort Main, ushort Secondary) destination,
        LivePoseTimelineSession session, IReadOnlySet<string> allowed, IReadOnlySet<string>? rendered = null)
    {
        if (!session.Observe(destination) || attempted.Contains(destination)) return null;
        var target = LivePoseCapture.Read(json, destination.Main, destination.Secondary, allowed, allowFrozen:true, renderedBones:rendered);
        var source = LivePoseCapture.ReadSession(json, session.Timelines, allowed, allowFrozen:true, renderedBones:rendered);
        // Never overwrite an existing destination pose or carry unsupported edits.
        // Frozen data also contains native playback timestamps: do not replay it.
        if (!target.Valid || target.Frozen || target.Rotations.Length != 0 || target.IgnoredFaceBones != 0
            || !source.Valid || source.Rotations.Length == 0) return null;
        var root = JsonNode.Parse(json)!.AsObject();
        var entries = root["BodyPoses"] as JsonArray;
        if (entries is null) return null;
        var pairs = session.Timelines.ToHashSet();
        var wanted = source.Rotations.Select(r => r.Bone).ToHashSet(StringComparer.Ordinal);
        var copied = new Dictionary<string,JsonNode>(StringComparer.Ordinal);
        foreach (var entry in entries.OfType<JsonObject>())
        {
            var main = entry["TimelineId"]!.GetValue<int>();
            var secondary = entry["SecondaryTimelineId"]?.GetValue<int>() ?? 0;
            if (main is < 0 or > ushort.MaxValue || secondary is < 0 or > ushort.MaxValue) continue;
            var pair = ((ushort)main,(ushort)secondary);
            if (!pairs.Contains(pair) || pair == destination) continue;
            foreach (var bone in (entry["Pose"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var name = bone["BonePoseInfoId"]?["BoneName"]?.GetValue<string>();
                if (name is null || !wanted.Contains(name) || copied.ContainsKey(name)) continue;
                // Validate this exact entry, avoiding a neutral duplicate masking
                // the matching non-neutral offset on another timeline alias.
                var single = new JsonObject { ["BodyPoses"] = new JsonArray(new JsonObject {
                    ["TimelineId"]=destination.Main,["SecondaryTimelineId"]=destination.Secondary,
                    ["Pose"]=new JsonArray(bone.DeepClone()) }) };
                if (LivePoseCapture.Read(single.ToJsonString(),destination.Main,destination.Secondary,allowed) is {Valid:true,Rotations.Length:1})
                    copied.Add(name,bone.DeepClone());
            }
        }
        if (copied.Count != wanted.Count) return null;
        // Move only this capture's body offsets, rather than leaving a stale
        // second copy behind. Later edits/Reset Pose must affect the one active
        // set, and must not conflict with or revive the old startup offsets.
        foreach (var entry in entries.OfType<JsonObject>())
        {
            if (!pairs.Any(p => p.Main == entry["TimelineId"]?.GetValue<int>()
                && p.Secondary == (entry["SecondaryTimelineId"]?.GetValue<int>() ?? 0))) continue;
            if (entry["Pose"] is not JsonArray bones) continue;
            for (var i = bones.Count - 1; i >= 0; i--)
                if (bones[i]?["BonePoseInfoId"]?["BoneName"]?.GetValue<string>() is {} name && copied.ContainsKey(name)) bones.RemoveAt(i);
        }
        var existing = entries.OfType<JsonObject>().SingleOrDefault(e => e["TimelineId"]?.GetValue<int>() == destination.Main
            && (e["SecondaryTimelineId"]?.GetValue<int>() ?? 0) == destination.Secondary);
        var pose = new JsonArray(copied.Values.ToArray());
        if (existing is null) entries.Add(new JsonObject {
            ["TimelineId"]=destination.Main,["SecondaryTimelineId"]=destination.Secondary,["Pose"]=pose });
        else existing["Pose"] = pose;
        attempted.Add(destination);
        // SetPose replaces the whole character pose. Keep the latest face,
        // minion, playback and unrelated body settings intact in this payload.
        return root.ToJsonString();
    }
}
