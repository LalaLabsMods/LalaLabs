using System.Security.Cryptography;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class BackupStorage
{
    private string MigrationPath => Path.Combine(config, "backup-migration.json");
    private const string RecoveryMessage = "An interrupted backup move needs recovery. Open Settings and retry backup recovery before continuing.";
    internal sealed record MigrationFile(string Relative, string Hash);
    internal sealed record Migration(string Id, bool Pmp, string Source, string Target, string Stage, Locations Before, MigrationFile[] Files);

    private static string HashFile(string path, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        return HashStream(input, token);
    }
    private static string HashStream(Stream input, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        int count;
        while ((count = input.Read(buffer)) != 0) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, count); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static string[] TreeFiles(string root)
    {
        var files = new List<string>();
        void Visit(string folder)
        {
            RejectLinks(folder);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked backup files cannot be moved.");
                if (Directory.Exists(path)) Visit(path); else files.Add(path);
            }
        }
        if (Directory.Exists(root)) Visit(root);
        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static string Member(string root, string relative)
    {
        var path = Full(Path.Combine(root, relative));
        if (!Within(path, root) || path.Equals(root, StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(relative))
            throw new IOException("Invalid backup migration member.");
        return path;
    }
    private static void RemoveEmptyTree(string root)
    {
        if (!Directory.Exists(root)) return;
        RejectLinks(root);
        foreach (var child in Directory.EnumerateDirectories(root)) RemoveEmptyTree(child);
        if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root, false);
    }
    private void SaveMigration(Migration migration)
    {
        Directory.CreateDirectory(config);
        Storage.AtomicText(MigrationPath, JsonSerializer.Serialize(migration));
    }
    private void ValidateMigration(Migration migration)
    {
        if (!Guid.TryParseExact(migration.Id, "N", out _) || migration.Before is null || migration.Files is null
            || !Path.IsPathFullyQualified(migration.Source) || !Path.IsPathFullyQualified(migration.Target)
            || !Full(migration.Stage).Equals(Full(migration.Target) + ".lalalabs-migration-" + migration.Id, StringComparison.OrdinalIgnoreCase)
            || Overlaps(Full(migration.Source), Full(migration.Target))
            || (Overlaps(config, Full(migration.Stage)) && !Full(migration.Target).Equals(Default(migration.Pmp), StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Invalid backup migration recovery record. No files were removed.");
        var recordedSource = (migration.Pmp ? migration.Before.Pmp : migration.Before.Animations) ?? Default(migration.Pmp);
        if (!Full(recordedSource).Equals(Full(migration.Source), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Backup migration source does not match its original settings.");
        foreach (var file in migration.Files)
        {
            if (file is null) throw new IOException("Invalid migration verification record.");
            _ = Member(migration.Source, file.Relative); _ = Member(migration.Target, file.Relative);
            if (file.Hash is not { Length: 64 } || !file.Hash.All(Uri.IsHexDigit)) throw new IOException("Invalid migration verification record.");
        }
        if (migration.Files.Select(f => f.Relative).Distinct(StringComparer.OrdinalIgnoreCase).Count() != migration.Files.Length)
            throw new IOException("Duplicate migration members.");
        RejectLinks(migration.Source); RejectLinks(migration.Target); RejectLinks(migration.Stage);
    }
    private static void VerifyTree(Migration migration, string root, CancellationToken token)
    {
        RejectLinks(root);
        if (!Directory.Exists(root)) throw new IOException("The backup destination is unavailable. Original files were retained; reconnect the drive and retry recovery.");
        foreach (var file in migration.Files)
            if (HashFile(Member(root, file.Relative), token) != file.Hash)
                throw new IOException("Backup verification failed. Original files were retained; check the destination and retry recovery.");
    }
    private static bool CleanupOriginals(Migration migration)
    {
        var kept = false;
        foreach (var file in migration.Files)
        {
            var source = Member(migration.Source, file.Relative);
            if (!File.Exists(source)) continue;
            try
            {
                RejectLinks(migration.Target); RejectLinks(Path.GetDirectoryName(source)!);
                // Deny destination replacement/writes while verifying and removing
                // this original. A disconnected drive or changed copy keeps it.
                using var destination = new FileStream(Member(migration.Target, file.Relative), FileMode.Open, FileAccess.Read, FileShare.Read);
                if (HashStream(destination, CancellationToken.None) != file.Hash || HashFile(source, CancellationToken.None) != file.Hash)
                { kept = true; continue; }
                File.Delete(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept = true; }
        }
        try { RemoveEmptyTree(migration.Source); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { kept = true; }
        return kept;
    }
    private void RecoverMigration(CancellationToken token)
    {
        using var input = File.OpenRead(MigrationPath);
        if (input.Length > 32 * 1024 * 1024) throw new IOException("Backup migration record exceeds its size limit.");
        var migration = JsonSerializer.Deserialize<Migration>(input) ?? throw new IOException("Backup migration record could not be read.");
        input.Dispose();
        ValidateMigration(migration);
        var active = DirectoryFor(migration.Pmp);
        if (active.Equals(Full(migration.Target), StringComparison.OrdinalIgnoreCase))
        {
            VerifyTree(migration, migration.Target, token);
            if (CleanupOriginals(migration)) throw new IOException("Some original copies could not be verified for cleanup. They were retained; reconnect the source drive and retry.");
        }
        else if (active.Equals(Full(migration.Source), StringComparison.OrdinalIgnoreCase))
        {
            // Before commit the source remains authoritative. Delete only copies
            // owned by this record; never remove an externally changed target file.
            foreach (var file in migration.Files)
            {
                token.ThrowIfCancellationRequested();
                var target = Member(migration.Target, file.Relative);
                if (File.Exists(target) && HashFile(target, token) == file.Hash
                    && File.Exists(Member(migration.Source, file.Relative)) && HashFile(Member(migration.Source, file.Relative), token) == file.Hash)
                    File.Delete(target);
            }
            RemoveEmptyTree(migration.Target);
        }
        else throw new IOException("Backup folder settings do not match the interrupted move. No recovery files were removed.");
        // Stage is a unique sibling owned by the durable journal, not a user folder.
        foreach (var file in TreeFiles(migration.Stage)) { token.ThrowIfCancellationRequested(); File.Delete(file); }
        RemoveEmptyTree(migration.Stage);
        File.Delete(MigrationPath);
    }
    internal string Recover(CancellationToken token)
    {
        using var held = EnterExclusive();
        ReloadLocations();
        if (Error is { } error) throw new UserNoticeException(error);
        if (!File.Exists(MigrationPath)) return "Backup folder settings are ready.";
        try
        {
            RecoverMigration(token);
            gate.Error = null;
            return "Interrupted backup move recovered. Backup folders are ready.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        { gate.Error = RecoveryMessage + " " + ex.Message; throw new UserNoticeException(gate.Error, ex); }
    }
    internal string Move(bool pmp, string destination, string? modRoot, CancellationToken token,
        Func<string?>? currentModRoot = null, Action<string>? checkpoint = null)
    {
        using var held = EnterExclusive();
        ReloadLocations();
        if (Error is { } error) throw new UserNoticeException(error);
        if (File.Exists(MigrationPath)) Recover(token);
        var source = DirectoryFor(pmp);
        var target = Full(destination);
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase)) return "This backup folder is already selected.";
        void ValidateTarget(string? root)
        {
            if (target.Equals(Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase) || Overlaps(source, target)
                || Overlaps(DirectoryFor(!pmp), target)
                || (Overlaps(config, target) && !target.Equals(Default(pmp), StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(root) && Overlaps(Full(root), target)))
                throw new IOException("Choose a separate, empty folder outside the mod and other backup folders.");
        }
        ValidateTarget(modRoot);
        RejectLinks(source); RejectLinks(target);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) throw new IOException("Choose an empty destination folder. Existing files will not be overwritten.");
        RequireAvailable(pmp);
        var id = Guid.NewGuid().ToString("N");
        var migration = new Migration(id, pmp, source, target, target + ".lalalabs-migration-" + id,
            new() { Animations = locations.Animations, Pmp = locations.Pmp }, []);
        var committed = false;
        try
        {
            token.ThrowIfCancellationRequested();
            SaveMigration(migration);
            Directory.CreateDirectory(migration.Stage);
            RejectLinks(migration.Stage);
            var files = new List<MigrationFile>();
            foreach (var path in TreeFiles(source))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(source, path);
                var output = Member(migration.Stage, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using (var copy = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[128 * 1024]; int count;
                    while ((count = input.Read(buffer)) != 0) { token.ThrowIfCancellationRequested(); copy.Write(buffer, 0, count); }
                    copy.Flush(true);
                }
                input.Position = 0;
                var hash = HashStream(input, token);
                if (HashFile(output, token) != hash) throw new IOException("Backup copy verification failed. The old location is unchanged.");
                files.Add(new(relative, hash));
            }
            migration = migration with { Files = files.ToArray() };
            SaveMigration(migration);
            checkpoint?.Invoke("Copied");
            foreach (var file in migration.Files)
                if (HashFile(Member(source, file.Relative), token) != file.Hash) throw new IOException("A backup changed during the move. The old location is unchanged.");
            if (TreeFiles(source).Length != migration.Files.Length) throw new IOException("Backup files changed during the move.");
            VerifyTree(migration, migration.Stage, token);
            ValidateTarget(currentModRoot is null ? modRoot : currentModRoot());
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(target)) Directory.Delete(target, false);
            Directory.Move(migration.Stage, target);
            checkpoint?.Invoke("Published");
            VerifyTree(migration, target, token);
            ValidateTarget(currentModRoot is null ? modRoot : currentModRoot());
            token.ThrowIfCancellationRequested();
            var next = new Locations { Animations = locations.Animations, Pmp = locations.Pmp };
            if (pmp) next.Pmp = target.Equals(Default(true), StringComparison.OrdinalIgnoreCase) ? null : target;
            else next.Animations = target.Equals(Default(false), StringComparison.OrdinalIgnoreCase) ? null : target;
            Storage.AtomicText(settingsPath, JsonSerializer.Serialize(next));
            locations = next;
            committed = true;
            checkpoint?.Invoke("Committed");
            var kept = CleanupOriginals(migration);
            if (!kept) File.Delete(MigrationPath);
            else gate.Error = RecoveryMessage;
            return kept ? "Backup folder changed. Original copies were retained because cleanup could not be verified. Retry backup recovery in Settings."
                : "Backup folder changed. Existing backups were moved and verified.";
        }
        catch
        {
            if (!committed && File.Exists(MigrationPath))
                try { RecoverMigration(CancellationToken.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { gate.Error = RecoveryMessage; }
            else if (committed) gate.Error = RecoveryMessage;
            throw;
        }
    }
}
