using System.Text.Json;
using System.Text.Json.Nodes;

namespace LalaLabs;

// Native byte copies happen during capture. Expensive expansion/hashing/JSON
// happens on the diagnostic worker after the character has resumed rendering.
internal sealed class DeferredDiagnostic
{
    private readonly Dictionary<JsonObject, Dictionary<string, Func<JsonNode?>>> pending = new();
    private readonly object completionGate = new();
    internal JsonObject Root { get; set; } = new();
    internal void Put(JsonObject node, string key, Func<object?> value)
    {
        if (!pending.TryGetValue(node, out var fields)) pending[node] = fields = new();
        var computed = new Lazy<object?>(value);
        fields[key] = () => JsonSerializer.SerializeToNode(computed.Value);
    }
    internal JsonObject Clone(JsonObject node)
    {
        var copy = (JsonObject)node.DeepClone();
        if (pending.TryGetValue(node, out var fields)) pending[copy] = new(fields);
        return copy;
    }
    internal JsonObject Complete()
    {
        lock(completionGate)
        {
        foreach (var (node, fields) in pending)
            foreach (var (key, value) in fields)
                try { node[key] = value(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { node[key + "Unavailable"] = ex.Message; }
        pending.Clear();
        return Root;
        }
    }
}
