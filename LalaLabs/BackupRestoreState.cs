using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Backups
{
    private sealed record PendingReload(string Directory,string Ticket);
    private string PendingReloadPath(ModEntry mod)=>Path.Combine(Folder(mod),"pending-reload.json");
    private string ModTransactionPath(ModEntry mod)=>Path.Combine(Folder(mod),"restore-transaction.json");

    private (string Id,string Path,RestoreTransaction Data)? PendingTransaction(ModEntry mod)
    {
        (string Id,string Path,RestoreTransaction Data)? found=null;
        var identity=ModScanner.Identity(mod.Directory);
        foreach(var pending in PendingTransactions())
        {
            var ownsFolder=pending.Id.StartsWith(identity,StringComparison.OrdinalIgnoreCase);
            var ownsDirectory=pending.Directory is {} directory&&Path.GetFullPath(directory).Equals(Path.GetFullPath(mod.Directory),StringComparison.OrdinalIgnoreCase);
            if(pending.Error is {} error)
            {
                if(ownsFolder||ownsDirectory)throw new UserNoticeException("This mod has an unreadable interrupted-restore record. Keep its backups and review the recovery issue in Manage backups. "+error);
                continue;
            }
            if(!ownsDirectory)continue;
            if(found is not null)throw new UserNoticeException("Multiple interrupted restores exist for this mod. Keep its backups and review the recovery records before continuing.");
            found=(pending.Id,pending.Path,pending.Data!);
        }
        return found;
    }

    private sealed record PendingRecord(string Id,string Path,string? Directory,RestoreTransaction? Data,string? Error);
    private IEnumerable<PendingRecord> PendingTransactions()
    {
        if(!Directory.Exists(ConversionsDirectory))yield break;
        foreach(var folder in BackupFolders(true))
        {
            var path=Path.Combine(folder,"restore-transaction.json");
            if(!File.Exists(path))continue;
            RestoreTransaction? data=null;string? error=null;string? directory=null;
            try
            {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked recovery data cannot be read.");
                data=JsonSerializer.Deserialize<RestoreTransaction>(File.ReadAllBytes(path),JsonData.Options)
                    ??throw new IOException("The restore recovery record is invalid.");
                if(!Path.IsPathFullyQualified(data.Directory)||data.Writes is null||data.Writes.Any(w=>w is null||w.Before is null||w.After is null))
                    throw new IOException("The restore recovery record is incomplete.");
                directory=Path.GetFullPath(data.Directory);
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
            {
                error=ex.Message;data=null;
                // Legacy archives can identify their owner through metadata.
                // An unassignable record stays visible under its own backup ID.
                try
                {
                    var journalPath=Path.Combine(folder,"backup.json");
                    if((File.GetAttributes(journalPath)&FileAttributes.ReparsePoint)==0)
                    {
                        using var journal=JsonDocument.Parse(File.ReadAllBytes(journalPath));
                        if(journal.RootElement.TryGetProperty("ModDirectory",out var d)&&d.ValueKind==JsonValueKind.String&&Path.IsPathFullyQualified(d.GetString()!))directory=Path.GetFullPath(d.GetString()!);
                    }
                }
                catch(Exception metadata)when(metadata is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or NotSupportedException){}
            }
            yield return new(Path.GetFileName(folder),path,directory,data,error);
        }
    }

    private void RequireNoPendingRestore(ModEntry mod)
    {
        if(HasPendingRestore(mod))throw new UserNoticeException("Recover the interrupted restore before changing this mod.");
        if(PendingReloadTicket(mod) is not null)throw new UserNoticeException("Reload the restored mod in Manage backups before changing it.");
    }

    private void RecordPendingReload(ModEntry mod)
    {
        Directory.CreateDirectory(Folder(mod));
        Storage.AtomicText(PendingReloadPath(mod),JsonSerializer.Serialize(new PendingReload(mod.Directory,Guid.NewGuid().ToString("N")),JsonData.Options));
    }

    internal string? PendingReloadTicket(ModEntry mod)
    {
        using var lease=StorageLocations.Enter();
        var path=PendingReloadPath(mod);
        if(!File.Exists(path))return null;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked reload data cannot be read.");
        var pending=JsonSerializer.Deserialize<PendingReload>(File.ReadAllBytes(path),JsonData.Options)
            ??throw new IOException("The pending reload record is invalid.");
        if(!Path.GetFullPath(pending.Directory).Equals(Path.GetFullPath(mod.Directory),StringComparison.OrdinalIgnoreCase))
            throw new IOException("The pending reload belongs to another mod folder.");
        return pending.Ticket;
    }

    internal void CompleteManagedReload(ModEntry mod,string? ticket)
    {
        using var lease=StorageLocations.Enter();
        var current=PendingReloadTicket(mod);
        if(current!=ticket)throw new UserNoticeException("Another restore started during reload. Reload the latest changes again.");
        if(current is not null)File.Delete(PendingReloadPath(mod));
    }
}
