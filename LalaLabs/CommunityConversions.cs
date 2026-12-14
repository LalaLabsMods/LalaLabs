using System.Net.Http.Json;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class CommunityConversions(string configDirectory, Func<HttpMessageHandler>? handlerFactory = null)
{
    private static readonly Uri Endpoint = new("https://example.invalid/v1/count");
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly string path = Path.Combine(configDirectory, "community-conversions.json");
    private Snapshot? snapshot;

    public sealed record Snapshot(long Total, DateTimeOffset UpdatedUtc, long? Online = null);
    private sealed record State(Guid InstallationId, int Baseline, int Confirmed, DateTimeOffset? AttemptedUtc, Snapshot? Community);
    private sealed record Submission(string InstallationId, int Total);
    private sealed record Reply(long Total, int? Accepted, long? Online);

    public Snapshot? Latest => Volatile.Read(ref snapshot);

    public async Task Run(ConversionHistory history, Action<Exception> onError, CancellationToken token)
    {
        var state = Read();
        Volatile.Write(ref snapshot, state?.Community);
        var baseline = history.Load(token);
        state ??= new State(InstallationIdentity.Load(configDirectory), baseline, 0, null, null);
        // Check in immediately on startup, then every 30 minutes while the plugin is running.
        state = state with { AttemptedUtc = null };
        using var client = new HttpClient(handlerFactory?.Invoke() ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
        }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4096 };

        while (!token.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            var untilNext = state.AttemptedUtc is { } attempted ? attempted + Interval - now : TimeSpan.Zero;
            if (untilNext > TimeSpan.Zero)
                await Task.Delay(untilNext > Interval ? Interval : untilNext, token).ConfigureAwait(false);

            try
            {
                state = state with { AttemptedUtc = DateTimeOffset.UtcNow };
                // Persist the installation ID, baseline and attempt before sending anything.
                Save(state, token);
                var contributed = Math.Max(0, history.Count - state.Baseline);
                using var response = await client.PostAsJsonAsync(Endpoint,
                    new Submission(state.InstallationId.ToString("N"), Math.Max(contributed, state.Confirmed)), WebJson, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var reply = await response.Content.ReadFromJsonAsync<Reply>(WebJson, token).ConfigureAwait(false);
                if (reply is null || reply.Total < 0 || reply.Online is < 0
                    || reply.Accepted is not { } accepted || accepted < Math.Max(contributed, state.Confirmed))
                    throw new InvalidDataException("The community count response was invalid.");

                var updated = state with
                {
                    Confirmed = reply.Accepted!.Value,
                    Community = new Snapshot(reply.Total, DateTimeOffset.UtcNow, reply.Online),
                };
                Save(updated, token);
                state = updated;
                Volatile.Write(ref snapshot, state.Community);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                onError(ex);
            }
        }
    }

    private State? Read()
    {
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path), JsonData.Options);
            return state is { Baseline: >= 0, Confirmed: >= 0 } && state.InstallationId != Guid.Empty ? state : null;
        }
        catch (JsonException) { return null; }
    }

    private void Save(State value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(configDirectory);
        Storage.AtomicText(path, JsonSerializer.Serialize(value, JsonData.Options));
    }
}
