using System.Diagnostics;
using Dalamud.Plugin.Ipc.Exceptions;

namespace LalaLabs;

public sealed partial class Plugin
{
    private enum Readiness { Checking, Unavailable, FolderInaccessible, VersionFailed, Ready }
    private sealed record LocalPenumbraCheck(int Revision, Version? Version, string? Directory, bool ApiCompatible, bool FolderAccessible);

    private static readonly Version LalaLabsVersion = typeof(Plugin).Assembly.GetName().Version!;
    private int penumbraRevision;
    private long nextPenumbraCheck;
    private Version? lastCheckedPenumbraVersion;
    private LocalPenumbraCheck? localPenumbra;
    private Task<LocalPenumbraCheck>? penumbraCheck;
    private Task? forcedPolicyRefresh;

    private Readiness PenumbraStatus => GetPenumbraStatus(out _);

    private Readiness GetPenumbraStatus(out string? reason)
    {
        reason = null;
        var local = Volatile.Read(ref localPenumbra);
        if (local is null || local.Revision != Volatile.Read(ref penumbraRevision)
            || Volatile.Read(ref forcedPolicyRefresh) is { IsCompleted: false }) return Readiness.Checking;
        if (local.Version is null) return Readiness.Unavailable;
        if (!local.FolderAccessible && local.ApiCompatible) return Readiness.FolderInaccessible;
        if (!local.ApiCompatible)
        {
            reason = "This Penumbra version does not provide the IPC LalaLabs needs.";
            return Readiness.VersionFailed;
        }
        if (!compatibilityPolicy.Initialized) return Readiness.Checking;
        reason = compatibilityPolicy.Block(LalaLabsVersion, local.Version);
        return reason is null ? Readiness.Ready : Readiness.VersionFailed;
    }

    private void RequirePenumbraReady(ModEntry? mod = null)
    {
        var status = GetPenumbraStatus(out var reason);
        if (status != Readiness.Ready)
            throw new LalaTrainer.Core.UserNoticeException(reason ?? "Check the Penumbra status before continuing.");
        var local = Volatile.Read(ref localPenumbra);
        if (mod is not null && !string.Equals(Path.GetDirectoryName(mod.Directory), local?.Directory, StringComparison.OrdinalIgnoreCase))
            throw new LalaTrainer.Core.UserNoticeException("The Penumbra mods folder changed. Choose the mod again.");
    }

    private void InvalidatePenumbraStatus() => Interlocked.Increment(ref penumbraRevision);
    private void OnPenumbraDirectoryChanged(string _, bool __) {InvalidateQuickMods();InvalidatePenumbraStatus();}

    private void RefreshPenumbraStatus()
    {
        InvalidatePenumbraStatus();
        Volatile.Write(ref forcedPolicyRefresh, RequestPolicy(force: true));
    }

    private Task? trackedPolicyRequest;
    private Task? RequestPolicy(bool force)
    {
        var request = compatibilityPolicy.Refresh(force,
            ex => log.Debug(ex, "LalaLabs could not refresh the compatibility policy"), lifetime.Token);
        if (request is not null && !ReferenceEquals(request, trackedPolicyRequest))
            trackedPolicyRequest = backgroundWork.Start(() => request);
        return request;
    }

    private void UpdatePenumbraStatus()
    {
        RequestPolicy(force: false);
        if (!visible && stage is null && !penumbra.HasTemporaryTest) return;

        var revision = Volatile.Read(ref penumbraRevision);
        if (penumbraCheck is { } pending)
        {
            if (!pending.IsCompleted) return;
            penumbraCheck = null;
            if (pending.IsCanceled) return;
            var result = pending.GetAwaiter().GetResult();
            if (result.Revision == revision)
            {
                if (result.Version is { } version)
                {
                    if (lastCheckedPenumbraVersion is { } previous && previous != version)
                        Volatile.Write(ref forcedPolicyRefresh, RequestPolicy(force: true));
                    lastCheckedPenumbraVersion = version;
                }
                Volatile.Write(ref localPenumbra, result);
                nextPenumbraCheck = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            }
        }

        var known = localPenumbra;
        if (known?.Revision == revision && Stopwatch.GetTimestamp() < nextPenumbraCheck) return;
        penumbraCheck = backgroundWork.Start(() => CheckPenumbra(revision, known?.Revision == revision && known.Version is not null ? known : null, lifetime.Token));
    }

    private async Task<LocalPenumbraCheck> CheckPenumbra(int revision, LocalPenumbraCheck? known, CancellationToken token)
    {
        try
        {
            var current = known ?? await framework.RunOnTick(() =>
            {
                var version = penumbra.InstalledVersion();
                if (version is null) return new LocalPenumbraCheck(revision, null, null, false, false);
                var compatible = false;
                string? directory = null;
                try { compatible = penumbra.CheckApi(); }
                catch (IpcError) { }
                try { directory = penumbra.Directory(); }
                catch (Exception ex) when (ex is IpcError or ArgumentException or IOException or NotSupportedException) { }
                return new LocalPenumbraCheck(revision, version, directory, compatible, false);
            }, cancellationToken: token).ConfigureAwait(false);
            if (current.Directory is null) return current;

            return await Task.Run(() =>
            {
                try
                {
                    using var entries = Directory.EnumerateFileSystemEntries(current.Directory, "*",
                        new EnumerationOptions { IgnoreInaccessible = false }).GetEnumerator();
                    entries.MoveNext();
                    return current with { FolderAccessible = true };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return current with { FolderAccessible = false };
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            log.Debug(ex, "LalaLabs could not check Penumbra readiness");
            return new LocalPenumbraCheck(revision, null, null, false, false);
        }
    }
}
