using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class CompatibilityPolicy(string directory, Func<bool>? ownsCache = null)
{
    private static readonly Uri Endpoint = new("https://example.invalid/v1/compatibility");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private const int MaxBytes = 64 * 1024;
    private const long RefreshMinutes = 30;
    private readonly string path = Path.Combine(directory, "compatibility-policy.json");
    private Rule[] rules = [];
    private volatile bool initialized;
    private bool loadedCache;
    private long nextRefresh;
    private Task? request;

    private sealed record Document(int Schema, Rule[] Rules);
    private sealed record Rule(string Id, Filter LalaLabs, Filter Penumbra, string Message);
    private sealed record Filter(bool All, Version? Eq, Version? Gt, Version? Gte, Version? Lt, Version? Lte)
    {
        public bool Valid()
        {
            Version?[] limits = [Eq, Gt, Gte, Lt, Lte];
            var count = limits.Count(limit => limit is not null);
            if (All) return count == 0;
            if (count == 0 || Eq is not null && count != 1 || Gt is not null && Gte is not null || Lt is not null && Lte is not null)
                return false;
            var lower = Gt ?? Gte;
            var upper = Lt ?? Lte;
            return lower is null || upper is null || lower < upper || lower == upper && Gte is not null && Lte is not null;
        }

        public Filter Normalized() => new(All, Normalize(Eq), Normalize(Gt), Normalize(Gte), Normalize(Lt), Normalize(Lte));

        public bool Matches(Version value) => All || (Eq is null || value == Eq)
            && (Gt is null || value > Gt) && (Gte is null || value >= Gte)
            && (Lt is null || value < Lt) && (Lte is null || value <= Lte);
    }

    public bool Initialized => initialized;

    public string? Block(Version lalaLabs, Version penumbra)
    {
        lalaLabs = Normalize(lalaLabs)!;
        penumbra = Normalize(penumbra)!;
        return Volatile.Read(ref rules)
            .FirstOrDefault(rule => rule.LalaLabs.Matches(lalaLabs) && rule.Penumbra.Matches(penumbra))?.Message;
    }

    // Scheduling is owned by the render thread. Processing and cache I/O run on a worker.
    public Task? Refresh(bool force, Action<Exception> onError, CancellationToken token)
    {
        if (request is { IsCompleted: false }) return request;
        if (!force && Stopwatch.GetTimestamp() < nextRefresh) return null;
        nextRefresh = Stopwatch.GetTimestamp() + RefreshMinutes * 60 * Stopwatch.Frequency;
        return request = Task.Run(() => Download(onError, token), token);
    }

    private async Task Download(Action<Exception> onError, CancellationToken token)
    {
        if (!loadedCache)
        {
            loadedCache = true;
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length <= MaxBytes)
                    Volatile.Write(ref rules, Parse(File.ReadAllText(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { onError(ex); }
        }
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(5),
                MaxResponseContentBufferSize = MaxBytes,
            };
            var json = await client.GetStringAsync(Endpoint, token).ConfigureAwait(false);
            PublishDownloaded(json, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException
            or OperationCanceledException or InvalidOperationException) { onError(ex); }
        finally { initialized = true; }
    }

    internal void PublishDownloaded(string json, CancellationToken token)
    {
        var parsed = Parse(json);
        token.ThrowIfCancellationRequested();
        if (ownsCache?.Invoke() == false) return;
        Volatile.Write(ref rules, parsed);
        Directory.CreateDirectory(directory);
        Storage.AtomicText(path, json);
    }

    // Invalid data never replaces the last known policy.
    private static Rule[] Parse(string json)
    {
        var policy = JsonSerializer.Deserialize<Document>(json, Json);
        if (policy is not { Schema: 1, Rules.Length: <= 64 }) throw new JsonException("Invalid compatibility policy.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < policy.Rules.Length; i++)
        {
            var rule = policy.Rules[i];
            if (rule is null || rule.Id is not { Length: > 0 and <= 64 }
                || rule.Id.Any(character => character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
                || !ids.Add(rule.Id) || rule.Message is not { Length: > 0 and <= 300 } || string.IsNullOrWhiteSpace(rule.Message)
                || rule.LalaLabs is null || rule.Penumbra is null)
                throw new JsonException("Invalid compatibility rule.");
            rule = rule with { LalaLabs = rule.LalaLabs.Normalized(), Penumbra = rule.Penumbra.Normalized() };
            if (!rule.LalaLabs.Valid() || !rule.Penumbra.Valid()) throw new JsonException("Invalid compatibility filter.");
            policy.Rules[i] = rule;
        }
        return policy.Rules;
    }

    private static Version? Normalize(Version? version) => version is null or { Revision: >= 0 } ? version
        : new(version.Major, version.Minor, Math.Max(0, version.Build), 0);
}
