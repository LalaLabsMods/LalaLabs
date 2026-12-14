using System.Diagnostics;
using System.Text.Json.Nodes;

namespace LalaLabs;

// One trace per test. Worker requests and framework samples share a monotonic clock.
internal sealed class PlaybackTrace(Func<double>? clock = null,bool enabled = true)
{
    private readonly object gate = new();
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly JsonArray requests = [], samples = [];
    private readonly Dictionary<nint, int> identities = [];
    private double? samplingStarted;
    private double lastSample = double.NegativeInfinity;
    private bool stopped;
    private int droppedRequests;
    private double Seconds => clock?.Invoke() ?? Stopwatch.GetElapsedTime(started).TotalSeconds;

    internal void Request(string action, string? detail = null)
    {
        if (!enabled) return;
        lock (gate)
        {
            if (stopped) return;
            if (requests.Count >= 128) { droppedRequests++; return; }
            requests.Add(new JsonObject { ["Seconds"] = Seconds, ["Action"] = action, ["Detail"] = detail });
        }
    }

    internal bool ReserveSample()
    {
        if (!enabled) return false;
        lock (gate)
        {
            var now = Seconds;
            samplingStarted ??= now;
            if (stopped || now - samplingStarted >= 30 || samples.Count >= 120 || now - lastSample < .25) return false;
            lastSample = now;
            return true;
        }
    }

    internal int Identity(nint address)
    {
        if(!enabled)return 0;
        lock (gate)
        {
            if (identities.TryGetValue(address, out var id)) return id;
            if (identities.Count >= 4096) return 0;
            identities[address] = id = identities.Count + 1;
            return id;
        }
    }

    internal void Sample(JsonObject sample)
    {
        if(!enabled)return;
        lock (gate)
        {
            if (stopped || samples.Count >= 120) return;
            sample["Seconds"] = lastSample;
            samples.Add(sample);
        }
    }

    internal void Stop() { lock (gate) stopped = true; }

    internal JsonObject Snapshot()
    {
        lock (gate) return new JsonObject
        {
            ["SchemaVersion"] = 1,
            ["StartedUtcApproximate"] = DateTimeOffset.UtcNow.AddSeconds(-Seconds).ToString("O"),
            ["Requests"] = requests.DeepClone(), ["Samples"] = samples.DeepClone(),
            ["DroppedRequests"] = droppedRequests,
            ["SamplingLimitSeconds"] = 30, ["MaximumSamples"] = 120, ["MinimumSampleIntervalSeconds"] = .25,
            ["Evidence"] = "Requests are LalaLabs test-workflow actions only; manual inputs, game decisions and other plugins are not intercepted. Samples observe body controls after preparation, for at most 30 seconds. IDs are trace-local observations, not permanent identities; addresses may be reused. Resource paths are hash-only. No rig, bone or motion buffers are copied by this trace."
        };
    }
}
