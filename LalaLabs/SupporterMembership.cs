using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class SupporterMembership(string directory, HttpClient? testClient = null) : IDisposable
{
    private static readonly Uri Endpoint = new("https://example.invalid/v1/membership/");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client = testClient ?? new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4096 };
    private readonly SemaphoreSlim gate = new(1);
    private readonly string path = Path.Combine(directory, "supporter-membership.json");
    private State? state;
    private bool loaded;
    private Snapshot latest = new(false, null, null, null);
    internal sealed record Snapshot(bool Linked, DateTimeOffset? ExpiresUtc, DateTimeOffset? CheckedUtc, string? Error, bool Pending = false)
    {
        public bool Active => Linked && ExpiresUtc > DateTimeOffset.UtcNow;
    }
    private sealed record State(Guid InstallationId, string Credential, Snapshot Snapshot);
    private sealed record Reply(bool Linked, bool Active, DateTimeOffset? ExpiresUtc, string? Error, bool Pending);
    internal Snapshot Latest => Volatile.Read(ref latest);

    internal async Task Run(CancellationToken token)
    {
        try
        {
            await Refresh(token).ConfigureAwait(false);
            while (true)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
                var snapshot = Latest;
                var interval = snapshot.Pending ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(30);
                if ((snapshot.Linked || snapshot.Pending) && (snapshot.CheckedUtc is null || DateTimeOffset.UtcNow - snapshot.CheckedUtc >= interval))
                    await Refresh(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { Publish(Latest with { Error = "Membership checks could not start. Use Refresh to try again." }); }
    }

    internal Task Refresh(CancellationToken token) => Request("status", null, token);
    internal Task Claim(string identifier, CancellationToken token) => Request("claim", identifier.Trim(), token);
    internal Task Release(CancellationToken token) => Request("release", null, token);

    private async Task Request(string action, string? identifier, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Load();
            if (action == "claim" && (string.IsNullOrWhiteSpace(identifier) || identifier.Length > 320))
                throw new InvalidOperationException("Enter your full Ko-fi email address or transaction ID.");
            if (state is null)
            {
                if (action != "claim") return;
                state = new(InstallationIdentity.Load(directory), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), Latest);
                Save(state); // Preserve the credential before sending: a lost reply must remain recoverable.
            }
            using var response = await client.PostAsJsonAsync(new Uri(Endpoint, action), new
            { installationId = state.InstallationId.ToString("N"), credential = state.Credential, identifier }, WebJson, token).ConfigureAwait(false);
            var result = await response.Content.ReadFromJsonAsync<Reply>(WebJson, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The membership service returned an invalid reply.");
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && result.Error == "not_linked" && action != "claim")
                { Store(new(false, null, DateTimeOffset.UtcNow, null)); return; }
                throw new InvalidOperationException(result.Error switch
                {
                    "already_linked" => "This membership is linked to another installation. Release it there first, or contact support if that installation is lost.",
                    "installation_linked" => "Release the current membership link before connecting another one.",
                    "not_found" => "No subscription payment was found for those details. Check them, or wait for Ko-fi to send the payment notification.",
                    "expired" => "No subscription payment was received within the last 35 days.",
                    "rate_limited" => "Too many verification requests. Wait a minute and try again.",
                    "setup_required" => "Membership verification is not configured yet. Please try again later.",
                    _ => "Membership verification could not be completed. Please try again.",
                });
            }
            if (result.Linked && (result.ExpiresUtc is null || result.Active != (result.ExpiresUtc > DateTimeOffset.UtcNow)))
                throw new InvalidDataException("The membership service returned an invalid expiry.");
            Store(new(result.Linked, result.ExpiresUtc, DateTimeOffset.UtcNow, null, result.Pending));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Publish(Latest with { Error = ex is InvalidOperationException ? ex.Message : "Could not check membership. Check your connection and try again." });
        }
        finally { gate.Release(); }
    }

    private void Load()
    {
        if (loaded) return;
        if (File.Exists(path))
        {
            var saved = JsonSerializer.Deserialize<State>(File.ReadAllText(path), JsonData.Options);
            if (saved is null || saved.InstallationId == Guid.Empty || saved.Snapshot is null || saved.Credential is not { Length: 64 }
                || saved.Credential.Any(character => !Uri.IsHexDigit(character)))
                throw new InvalidDataException("Invalid membership connection.");
            state = saved;
            Publish(saved.Snapshot with { Error = null });
        }
        loaded = true;
    }
    private void Store(Snapshot snapshot)
    {
        var updated = state! with { Snapshot = snapshot };
        Save(updated);
        state = updated;
        Publish(snapshot);
    }
    private void Save(State saved)
    {
        Directory.CreateDirectory(directory);
        Storage.AtomicText(path, JsonSerializer.Serialize(saved, JsonData.Options));
    }
    private void Publish(Snapshot snapshot) => Volatile.Write(ref latest, snapshot);
    public void Dispose() { if (testClient is null) client.Dispose(); }
}
