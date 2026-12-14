using System.Collections.Concurrent;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

// One gate per plugin config, including short-lived Backups instances used by
// Express recovery. A migration cannot interleave with a restore or journal write.
internal sealed partial class BackupStorage
{
    private sealed class Shared
    {
        internal volatile Locations Locations = new();
        internal readonly ReaderWriterLockSlim Gate = new(LockRecursionPolicy.SupportsRecursion);
        internal string? Error;
    }
    private static readonly ConcurrentDictionary<string, Shared> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string config;
    private readonly string settingsPath;
    private readonly Shared gate;
    private Locations locations { get => gate.Locations; set => gate.Locations = value; }
    internal sealed class Locations
    {
        public string? Animations { get; set; }
        public string? Pmp { get; set; }
    }
    internal BackupStorage(string configDirectory)
    {
        config = Full(configDirectory);
        settingsPath = Path.Combine(config, "backup-locations.json");
        gate = Gates.GetOrAdd(config, _ => new());
        using var held = EnterExclusive();
        ReloadLocations();
        if (Error is null && File.Exists(MigrationPath)) gate.Error = RecoveryMessage;
    }
    internal string? Error => Volatile.Read(ref gate.Error);
    internal string ConfigDirectory => config;
    private Locations Read()
    {
        FileStream stream;
        try { stream = File.OpenRead(settingsPath); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        using var settingsStream = stream;
        if (stream.Length > 64 * 1024) throw new IOException("Backup folder settings exceed the supported size.");
        var result = JsonSerializer.Deserialize<Locations>(stream) ?? throw new IOException("Backup folder settings could not be read.");
        foreach (var path in new[] { result.Animations, result.Pmp }.OfType<string>())
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new IOException("Backup folder settings contain an invalid path.");
        if (result.Animations is { } animationPath) result.Animations = Full(animationPath);
        if (result.Pmp is { } pmpPath) result.Pmp = Full(pmpPath);
        var animationRoot = result.Animations ?? Default(false);
        var pmpRoot = result.Pmp ?? Default(true);
        foreach (var (root, pmp) in new[] { (animationRoot, false), (pmpRoot, true) })
            if (root.Equals(Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)
                || (Overlaps(config, root) && !root.Equals(Default(pmp), StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Backup folder settings contain an unsafe storage location.");
        if (Overlaps(animationRoot, pmpRoot)) throw new IOException("The two backup storage folders must be separate.");
        return result;
    }
    private void ReloadLocations()
    {
        try { locations = Read(); gate.Error = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        { gate.Error = "Backup folder settings could not be read. Check backup-locations.json in the plugin settings folder, then retry. " + ex.Message; }
    }
    internal string Default(bool pmp) => Path.Combine(config, pmp ? "backups" : "conversions");
    internal string DirectoryFor(bool pmp)
    {
        // Shared state keeps all Backups instances current without disk reads in UI paths.
        return Full((pmp ? locations.Pmp : locations.Animations) ?? Default(pmp));
    }
    internal IDisposable Enter()
    {
        var lease = new Lease(gate.Gate, false);
        if (Error is not { } error) return lease;
        lease.Dispose();
        throw new UserNoticeException(error);
    }
    internal IDisposable EnterExclusive() => new Lease(gate.Gate, true);
    internal void RequireAvailable(bool pmp)
    {
        var path = pmp ? locations.Pmp : locations.Animations;
        if (path is not null && !Directory.Exists(path))
            throw new IOException("The selected backup folder is unavailable. Reconnect its drive before continuing.");
    }
    private sealed class Lease : IDisposable
    {
        private readonly ReaderWriterLockSlim gate;
        private readonly bool exclusive;
        internal Lease(ReaderWriterLockSlim gate, bool exclusive)
        {
            this.gate = gate; this.exclusive = exclusive;
            if (exclusive) gate.EnterWriteLock(); else gate.EnterReadLock();
        }
        public void Dispose() { if (exclusive) gate.ExitWriteLock(); else gate.ExitReadLock(); }
    }
    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static bool Within(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static bool Overlaps(string a, string b) => Within(a, b) || Within(b, a);
    private static void RejectLinks(string path)
    {
        for (var part = new DirectoryInfo(path); part is not null; part = part.Parent)
            if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a backup folder without linked folders or junctions.");
    }
}
