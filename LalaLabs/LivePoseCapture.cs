using System.Numerics;
using System.Text.Json.Nodes;

namespace LalaLabs;

// Reads the documented LivePose IPC JSON, without a dependency on its assembly.
internal static class LivePoseCapture
{
    // Keep the existing capture shape used by reset/undo; entries can now contain
    // rotation, model-space position, or both. Scale never enters a capture.
    internal sealed record Rotation(string Bone, Quaternion Offset, Vector3 Position = default)
    {
        internal float Degrees => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Offset.W), 0, 1)) * 180 / MathF.PI;
    }
    internal sealed record Snapshot(Rotation[] Rotations, int IgnoredFaceBones, string? Error, bool Frozen = false)
    {
        internal bool Valid => Error is null;
    }

    internal static bool IsReset(Snapshot snapshot) => snapshot.Valid && !snapshot.Frozen && snapshot.Rotations.Length == 0 && snapshot.IgnoredFaceBones == 0;

    internal static bool Matches(Snapshot live, Snapshot captured)
    {
        if (!live.Valid || live.Frozen || !captured.Valid || live.IgnoredFaceBones != 0 || live.Rotations.Length != captured.Rotations.Length) return false;
        var expected = captured.Rotations.ToDictionary(r => r.Bone, StringComparer.Ordinal);
        return live.Rotations.All(r => expected.TryGetValue(r.Bone, out var rotation)
            && Math.Abs(Quaternion.Dot(rotation.Offset, r.Offset)) >= .999999f
            && Vector3.DistanceSquared(rotation.Position,r.Position)<=.000000000001f);
    }

    internal static bool IsFace(string name) => name.StartsWith("j_f_", StringComparison.Ordinal)
        || name is "j_ago" or "j_eye_l" or "j_eye_r" || name.StartsWith("j_mab", StringComparison.Ordinal)
        || name.StartsWith("j_kuti", StringComparison.Ordinal) || name.StartsWith("j_ha_", StringComparison.Ordinal);

    internal static Snapshot ReadSession(string json, IEnumerable<(ushort Main, ushort Secondary)> timelines,
        IReadOnlySet<string> allowed, bool allowFrozen = false, IReadOnlySet<string>? renderedBones = null)
    {
        JsonObject root;
        try
        {
            if (json.Length > 2 * 1024 * 1024) throw new InvalidDataException("The LivePose data exceeds the capture limit.");
            root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("LivePose is not ready for this character. Open LivePose and try again.");
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        { return new([], 0, ex is InvalidDataException ? ex.Message : "LivePose returned an unsupported pose format."); }
        var rotations = new Dictionary<string, Rotation>(StringComparer.Ordinal);
        var ignored = 0;
        var frozen = false;
        foreach (var timeline in timelines.Distinct())
        {
            var snapshot = Read(root, timeline.Main, timeline.Secondary, allowed, allowFrozen, renderedBones);
            if (!snapshot.Valid) return snapshot;
            ignored += snapshot.IgnoredFaceBones;
            frozen |= snapshot.Frozen;
            foreach (var rotation in snapshot.Rotations)
            {
                if (rotations.TryGetValue(rotation.Bone, out var previous)
                    && (Math.Abs(Quaternion.Dot(previous.Offset, rotation.Offset)) < .999999f
                        || Vector3.DistanceSquared(previous.Position,rotation.Position)>.000000000001f))
                    return new([], ignored, $"The startup and loop have different LivePose adjustments for {rotation.Bone}. Reset that bone on one part before continuing.", frozen);
                rotations[rotation.Bone] = rotation;
            }
        }
        return new(rotations.OrderBy(p => p.Key).Select(p => p.Value).ToArray(), ignored, null, frozen);
    }

    internal static Snapshot Read(string json, ushort timeline, ushort secondary, IReadOnlySet<string> allowed, bool allowFrozen = false,
        IReadOnlySet<string>? renderedBones = null)
        => ReadSession(json, [(timeline, secondary)], allowed, allowFrozen, renderedBones);

    private static Snapshot Read(JsonObject root, ushort timeline, ushort secondary, IReadOnlySet<string> allowed, bool allowFrozen,
        IReadOnlySet<string>? renderedBones)
    {
        try
        {
            if (root["CursedPose"] is not null) throw new InvalidDataException("Turn off LivePose's global/cursed pose mode before capturing.");
            var speed = root["AnimationSpeedMultiplier"]?.GetValue<float>() ?? 1;
            if (!float.IsFinite(speed) || Math.Abs(speed) > .0001f && Math.Abs(speed - 1) > .0001f)
                throw new InvalidDataException("Use normal playback speed or Freeze in LivePose. Other animation speeds are not supported.");
            var frozen = root["Frozen"]?.GetValue<bool>() == true || Math.Abs(speed) <= .0001f;
            if (frozen && !allowFrozen)
                return new([], 0, "Unfreeze the animation in LivePose. Do not stop it.", true);
            var entries = (root["BodyPoses"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(p => p["TimelineId"]?.GetValue<int>() == timeline && (p["SecondaryTimelineId"]?.GetValue<int>() ?? 0) == secondary).ToArray();
            if (entries.Length > 1) throw new InvalidDataException("LivePose returned duplicate animation entries.");
            var rotations = new Dictionary<string, Rotation>(StringComparer.Ordinal);
            var ignored = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            foreach (var bone in (entry["Pose"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var id = bone["BonePoseInfoId"] as JsonObject ?? throw new InvalidDataException("Unsupported LivePose bone identifier.");
                var name = id["BoneName"]?.GetValue<string>() ?? throw new InvalidDataException("LivePose returned an unnamed bone.");
                var total = Quaternion.Identity;
                var totalPosition = Vector3.Zero;
                foreach (var stack in (bone["Stacks"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var transform = stack["Transform"] as JsonObject ?? throw new InvalidDataException("Unsupported LivePose transform.");
                    var position = Vector(transform["Position"]);
                    var scale = Vector(transform["Scale"]); // LivePose stores scale deltas: zero is neutral.
                    var q = transform["Rotation"] as JsonObject ?? throw new InvalidDataException("Unsupported LivePose rotation.");
                    var rotation = new Quaternion(Number(q, "X"), Number(q, "Y"), Number(q, "Z"), Number(q, "W"));
                    if (rotation.LengthSquared() < .0001f || Math.Abs(rotation.LengthSquared() - 1) > .02f)
                        throw new InvalidDataException("LivePose returned an invalid rotation.");
                    rotation = Quaternion.Normalize(rotation);
                    var changed = position.LengthSquared() > .00000001f || scale.LengthSquared() > .00000001f
                        || !Neutral(rotation) || stack["IK_Enabled"]?.GetValue<bool>() == true;
                    if (!changed) continue;
                    if (IsFace(name)) { ignored.Add(name); continue; }
                    var slot = id["Slot"]?.ToString() ?? "0";
                    var partial = id["Partial"]?.GetValue<int>() ?? 0;
                    if (slot is not ("0" or "Character"))
                        throw new InvalidDataException($"{name} belongs to LivePose slot '{slot}', not the main character slot. Only main-body bone rotation and position can be saved.");
                    if (partial != 0)
                        throw new InvalidDataException($"{name} belongs to skeleton section {partial}, not the main body section (0). Secondary skeleton sections cannot currently be saved.");
                    if (!allowed.Contains(name))
                    {
                        if (renderedBones?.Contains(name) == true)
                            throw new InvalidDataException($"{name} exists on your loaded body skeleton, but has no verified, unambiguous rotation mapping to this animation. Its adjustment cannot currently be saved.");
                        throw new InvalidDataException($"{name} was not found in the selected animation's verified body skeleton (slot {slot}, section {partial}). This checks the skeleton's bone names, not whether the animation has a track for this bone.");
                    }
                    if (stack["IK_Enabled"]?.GetValue<bool>() == true)
                        throw new InvalidDataException($"Disable IK on {name}. Only ordinary bone rotation and position are supported.");
                    if (scale.LengthSquared() > .00000001f)
                        throw new InvalidDataException($"Reset scale on {name}. This mode captures rotation and position only.");
                    var propagation = stack["Propogate"]?.ToString();
                    if (propagation is not ("3" or "Position, Rotation" or "Rotation, Position"))
                        throw new InvalidDataException($"Use normal Position + Rotation propagation on {name}.");
                    total = Quaternion.Normalize(total * rotation);
                    totalPosition += position;
                    if (!float.IsFinite(totalPosition.X)||!float.IsFinite(totalPosition.Y)||!float.IsFinite(totalPosition.Z))
                        throw new InvalidDataException("LivePose returned a non-finite position adjustment.");
                }
                if (!Neutral(total)||totalPosition.LengthSquared()>.00000001f)
                {
                    if (!rotations.TryAdd(name, new(name,total,totalPosition))) throw new InvalidDataException("LivePose returned duplicate bone adjustments.");
                }
            }
            return new(rotations.Values.OrderBy(r => r.Bone).ToArray(), ignored.Count, null, frozen);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException or InvalidDataException or OverflowException)
        { return new([], 0, ex is InvalidDataException ? ex.Message : "LivePose returned an unsupported pose format."); }
    }

    private static bool Neutral(Quaternion q) => Math.Abs(Quaternion.Dot(q, Quaternion.Identity)) > .9999999f;
    private static float Number(JsonObject obj, string key)
    {
        var n = obj[key]?.GetValue<float>() ?? throw new InvalidDataException("Incomplete LivePose transform.");
        if (!float.IsFinite(n)) throw new InvalidDataException("LivePose returned a non-finite transform.");
        return n;
    }
    private static Vector3 Vector(JsonNode? node)
    {
        var obj = node as JsonObject ?? throw new InvalidDataException("Incomplete LivePose transform.");
        return new(Number(obj, "X"), Number(obj, "Y"), Number(obj, "Z"));
    }
}
