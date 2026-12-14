using System.Text.Json.Nodes;

namespace LalaTrainer.Core;

public static partial class PapInspector
{
    private static JsonObject? SummonNonFiniteTransforms(object?[] poses, int[] indices, SummonBoneIds ids, CancellationToken token)
    {
        if (indices.Length == 0 || poses.Length % indices.Length != 0)
            return new JsonObject { ["Status"] = "UnresolvedTrackDimensions", ["LocationsAvailable"] = false };
        var frames = poses.Length / indices.Length;
        var nan = new int[12]; var positive = new int[12]; var negative = new int[12]; var finite = new int[12];
        var min = Enumerable.Repeat(float.PositiveInfinity, 12).ToArray();
        var max = Enumerable.Repeat(float.NegativeInfinity, 12).ToArray();
        var affectedBones = new HashSet<int>(); var affectedFrames = new HashSet<int>();
        var samples = new JsonArray(); var total = 0; var padding = 0;
        string Group(int component) => component is 3 or 11 ? "Padding" : component < 3 ? "Position" : component < 8 ? "Rotation" : "Scale";
        string Axis(int component) => component switch { 0 or 4 or 8 => "X", 1 or 5 or 9 => "Y", 2 or 6 or 10 => "Z", _ => "W" };
        for (var frame = 0; frame < frames; frame++)
        {
            if ((frame & 255) == 0) token.ThrowIfCancellationRequested();
            for (var track = 0; track < indices.Length; track++)
            {
                if (poses[frame * indices.Length + track] is not float[] { Length: 12 } pose) throw new InvalidDataException();
                for (var component = 0; component < 12; component++)
                {
                    var value = pose[component];
                    if (float.IsFinite(value))
                    { finite[component]++; min[component] = Math.Min(min[component], value); max[component] = Math.Max(max[component], value); continue; }
                    total++; affectedBones.Add(indices[track]); affectedFrames.Add(frame);
                    var kind = float.IsNaN(value) ? "NaN" : value > 0 ? "PositiveInfinity" : "NegativeInfinity";
                    if (float.IsNaN(value)) nan[component]++; else if (value > 0) positive[component]++; else negative[component]++;
                    if (component is 3 or 11) padding++;
                    // Counts cover the whole clip; examples are bounded to keep reports small.
                    if (samples.Count >= 64) continue;
                    var first = Math.Max(0, frame - 2); var last = Math.Min(frames - 1, frame + 2);
                    var nearbyCount = 0; var nearbyMin = float.PositiveInfinity; var nearbyMax = float.NegativeInfinity;
                    for (var neighbor = first; neighbor <= last; neighbor++)
                    {
                        if (neighbor == frame) continue;
                        if (poses[neighbor * indices.Length + track] is not float[] { Length: 12 } other) throw new InvalidDataException();
                        var nearby = other[component]; if (!float.IsFinite(nearby)) continue;
                        nearbyCount++; nearbyMin = Math.Min(nearbyMin, nearby); nearbyMax = Math.Max(nearbyMax, nearby);
                    }
                    samples.Add(new JsonObject
                    {
                        ["Frame"] = frame, ["Track"] = track, ["Bone"] = ids.Index(indices[track]),
                        ["ComponentIndex"] = component, ["ComponentGroup"] = Group(component), ["Axis"] = Axis(component),
                        ["Kind"] = kind, ["IsPaddingComponent"] = component is 3 or 11,
                        ["NearbyFiniteValues"] = new JsonObject
                        {
                            ["FirstFrame"] = first, ["LastFrame"] = last, ["Count"] = nearbyCount,
                            ["Minimum"] = nearbyCount > 0 ? nearbyMin : (float?)null,
                            ["Maximum"] = nearbyCount > 0 ? nearbyMax : (float?)null,
                        },
                    });
                }
            }
        }
        if (total == 0) return null;
        var components = new JsonArray();
        for (var component = 0; component < 12; component++)
            components.Add(new JsonObject
            {
                ["ComponentIndex"] = component, ["ComponentGroup"] = Group(component), ["Axis"] = Axis(component),
                ["NaNCount"] = nan[component], ["PositiveInfinityCount"] = positive[component], ["NegativeInfinityCount"] = negative[component],
                ["FiniteCount"] = finite[component], ["FiniteMinimum"] = finite[component] > 0 ? min[component] : (float?)null,
                ["FiniteMaximum"] = finite[component] > 0 ? max[component] : (float?)null,
            });
        return new JsonObject
        {
            ["Status"] = "CountedAllStoredTransforms", ["LocationsAvailable"] = true,
            ["FrameCount"] = frames, ["TrackCount"] = indices.Length, ["TotalCount"] = total,
            ["PaddingCount"] = padding, ["MotionComponentCount"] = total - padding, ["OnlyPaddingAffected"] = padding == total,
            ["AffectedBoneCount"] = affectedBones.Count, ["AffectedFrameCount"] = affectedFrames.Count,
            ["Components"] = components, ["Examples"] = samples, ["ExampleLimit"] = 64, ["ExamplesTruncated"] = total > samples.Count,
        };
    }
}
