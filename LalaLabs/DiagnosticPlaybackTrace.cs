using System.Text.Json.Nodes;
using LalaTrainer.Runtime;

namespace LalaLabs;

internal sealed partial class DiagnosticRuntimeEvidence
{
    internal static JsonObject TraceBodyControls(nint actor, PlaybackTrace trace, NativeRead? reader = null)
    {
        var read = reader ?? new NativeRead();
        read.ResetBudget(2,600);
        var result = new JsonObject();
        var controls = new JsonArray();
        result["Controls"] = controls;
        try
        {
            var draw = read.Pointer(actor, "GameObject", "DrawObject");
            var skeleton = read.Pointer(draw, "CharacterBase", "Skeleton");
            var count = read.UShort(read.Field(skeleton, "Skeleton", "PartialSkeletonCount"));
            if (count is < 1 or > 16) throw new InvalidDataException();
            var body = read.Pointer(skeleton, "Skeleton", "PartialSkeletons");
            for (var slot = 0; slot < 2; slot++)
            {
                var animated = read.Ptr(read.Field(body, "PartialSkeleton", "_havokAnimatedSkeletons") + slot * 8);
                if (animated == 0) continue;
                var array = read.Array(read.Field(animated, "hkaAnimatedSkeleton", "AnimationControls"), 8, 128);
                for (var i = 0; i < array.Length / 8; i++)
                {
                    if(read.BudgetExhausted) { result["BudgetLimited"]=true;return result; }
                    if (controls.Count >= 16) { result["ControlsTruncated"] = true; break; }
                    var node = new JsonObject { ["Slot"] = slot, ["Index"] = i };
                    controls.Add(node);
                    try
                    {
                        var control = (nint)BitConverter.ToInt64(array, i * 8);
                        var binding = read.Pointer(control, "hkaDefaultAnimationControl", "Binding");
                        var animation = read.Pointer(binding, "hkaAnimationBinding", "Animation");
                        node["ControlId"] = trace.Identity(control);
                        node["AnimationId"] = trace.Identity(animation);
                        node["Tracks"] = read.Int(read.Field(animation, "hkaAnimation", "NumberOfTransformTracks"));
                        node["Duration"] = Finite(read.Float(read.Field(animation, "hkaAnimation", "Duration")));
                        foreach (var field in new[] { "LocalTime", "Weight", "MasterWeight", "PlaybackSpeed" })
                            node[field] = Finite(read.Float(read.Field(control, "hkaDefaultAnimationControl", field)));
                        var listeners = read.Array(read.Field(control, "hkaDefaultAnimationControl", "DefaultListeners"), 8, 64);
                        for (var j = 0; j < Math.Min(8, listeners.Length / 8); j++)
                        {
                            if(read.BudgetExhausted) { result["BudgetLimited"]=true;return result; }
                            try
                            {
                                var candidate = (nint)BitConverter.ToInt64(listeners, j * 8)
                                    - read.Field(0, "AnimationController", "hkaDefaultAnimationControlListener");
                                if (read.Pointer(candidate, "AnimationController", "HavokAnimationControl") != control) continue;
                                var pap = read.Pointer(candidate, "AnimationController", "PapResourceHandle");
                                if (pap == 0) continue;
                                var container = read.Pointer(pap, "PartialAnimationPackResourceHandle", "HavokAnimationContainer");
                                var bindings = read.Array(read.Field(container, "hkaAnimationContainer", "Bindings"), 8, 4096);
                                if (!Enumerable.Range(0, bindings.Length / 8).Any(k => (nint)BitConverter.ToInt64(bindings, k * 8) == binding)) continue;
                                node["ResourcePathHash"] = PathHash(read.ResourcePath(pap));
                                node["LoadState"] = read.Byte(read.Field(pap, "ResourceHandle", "LoadState"));
                                break;
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException) { }
                        }
                        if (node["ResourcePathHash"] is null) node["ResourceIdentityUnavailable"] = true;
                        if (binding != read.Pointer(control, "hkaDefaultAnimationControl", "Binding")
                            || animation != read.Pointer(binding, "hkaAnimationBinding", "Animation"))
                            throw new InvalidDataException();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    { node["Unavailable"] = "Control changed or guarded native read unavailable"; }
                }
            }
            if (draw != read.Pointer(actor, "GameObject", "DrawObject")
                || skeleton != read.Pointer(draw, "CharacterBase", "Skeleton")) throw new InvalidDataException();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { result["Unavailable"] = "Character changed or guarded native read unavailable"; }
        return result;
    }

    private static JsonNode? Finite(float value) => float.IsFinite(value) ? JsonValue.Create(value) : null;
}
