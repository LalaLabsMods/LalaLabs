using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class Backups
{
    internal sealed record ManagedBackup(string Id,string Name,string? Directory,DateTime CreatedUtc,bool Archived,bool Pending,string? Error=null,bool DateEstimated=false,
        int AnimationCount=0,int FileCount=0,bool ReloadRequired=false);
    internal sealed record RecoveryAnimation(string Id,string Option,AnimationCase Animation,string[] ChangeIds,DateTime? SavedUtc=null);
    internal sealed record RecoveryDocument(string Name,string Hash,JsonObject Root);
    internal sealed record RecoveryPlan(ManagedBackup Backup,ModEntry Mod,string Fingerprint,BackupMerge.Change[] Changes,RecoveryDocument[] Documents,int Evidence,
        Dictionary<string,string> VerifiedAssets,RecoveryAnimation[]? Animations=null);
    private sealed record RestoreWrite(string Name,byte[] Before,byte[] After);
    private sealed record RestoreReceipt(string Directory,Dictionary<string,string> Documents);
    private sealed record RestoreTransaction(string Directory,RestoreWrite[] Writes,RestoreReceipt? Receipt=null,byte[]? PriorReceipt=null,string? BackupId=null);
    private string ManagedReceiptPath(ModEntry mod)=>Path.Combine(Folder(mod),"managed-restore.json");
    private bool ManagedReceiptMatches(ModEntry mod,CancellationToken token)
    {
        var path=ManagedReceiptPath(mod);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked restore data cannot be read.");
        var receipt=JsonSerializer.Deserialize<RestoreReceipt>(File.ReadAllBytes(path),JsonData.Options);
        return receipt is not null&&Path.GetFullPath(receipt.Directory).Equals(Path.GetFullPath(mod.Directory),StringComparison.OrdinalIgnoreCase)
            &&PlaybackRedirects.DocumentsMatch(mod.Directory,receipt.Documents,token);
    }

    private string ManagedFolder(string id)
    {
        if(!IsBackupFolder(id,true))throw new IOException("Invalid backup identifier.");
        var folder=Path.Combine(ConversionsDirectory,id);
        foreach(var path in new[]{ConversionsDirectory,folder,Path.Combine(folder,"backup.json")})
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backups cannot be opened.");
        return folder;
    }
    private (Journal Journal,Review? Review) ManagedRead(string id)
    {
        var folder=ManagedFolder(id);
        var journal=JsonSerializer.Deserialize<Journal>(File.ReadAllBytes(Path.Combine(folder,"backup.json")),JsonData.Options)
            ??throw new InvalidDataException("The restore backup could not be read.");
        Review? saved=null;var reviewPath=Path.Combine(folder,"review.json");
        if(File.Exists(reviewPath))
        {
            if((File.GetAttributes(reviewPath)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backup data cannot be opened.");
            saved=JsonSerializer.Deserialize<Review>(File.ReadAllBytes(reviewPath),JsonData.Options);
        }
        return(journal,saved);
    }
    internal ManagedBackup[] ManagedInventory(CancellationToken token,ModEntry? scope=null)
    {
        using var lease=StorageLocations.Enter();StorageLocations.RequireAvailable(false);
        var result=new List<ManagedBackup>();
        var pendingRecords=PendingTransactions().ToArray();
        var pendingDirectories=pendingRecords.Where(p=>p.Directory is not null).Select(p=>p.Directory!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var identity=scope is null?null:ModScanner.Identity(scope.Directory);
        foreach(var folder in BackupFolders(true))
        {
            token.ThrowIfCancellationRequested();var id=Path.GetFileName(folder);
            if(identity is not null&&!id.StartsWith(identity,StringComparison.OrdinalIgnoreCase))continue;
            if(!File.Exists(Path.Combine(folder,"backup.json")))continue;
            try
            {
                // Inventory needs metadata, not decoded original/applied byte
                // arrays or full animation/diagnostic object graphs.
                using var stream=File.OpenRead(Path.Combine(ManagedFolder(id),"backup.json"));
                using var document=JsonDocument.Parse(stream);var journal=document.RootElement;
                if(journal.ValueKind!=JsonValueKind.Object)throw new JsonException("The backup metadata is invalid.");
                string? Text(JsonElement node,string key)=>node.TryGetProperty(key,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
                var name=Text(journal,"ModName");var directory=Text(journal,"ModDirectory");
                var count=journal.TryGetProperty("AnimationCount",out var number)&&number.ValueKind==JsonValueKind.Number&&number.TryGetInt32(out var n)?n:0;
                if(name is null||directory is null)
                {
                    var reviewPath=Path.Combine(folder,"review.json");
                    if(File.Exists(reviewPath))
                    {
                        if((File.GetAttributes(reviewPath)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backup data cannot be opened.");
                        using var reviewStream=File.OpenRead(reviewPath);using var saved=JsonDocument.Parse(reviewStream);
                        if(saved.RootElement.ValueKind==JsonValueKind.Object&&saved.RootElement.TryGetProperty("Session",out var session)&&session.ValueKind==JsonValueKind.Object)
                        {name??=Text(session,"DisplayName");directory??=Text(session,"Directory");}
                    }
                }
                DateTime? created=journal.TryGetProperty("CreatedUtc",out var date)&&date.ValueKind==JsonValueKind.String&&date.TryGetDateTime(out var d)?d:null;
                var pending=journal.TryGetProperty("RestorePending",out var pendingValue)&&pendingValue.ValueKind==JsonValueKind.True;
                var files=journal.TryGetProperty("Files",out var f)&&f.ValueKind==JsonValueKind.Array?f.GetArrayLength():0;
                var recoveryError=pendingRecords.FirstOrDefault(p=>p.Error is not null&&(p.Id==id||directory is not null&&p.Directory is {} owner&&Path.GetFullPath(directory).Equals(owner,StringComparison.OrdinalIgnoreCase)))?.Error;
                result.Add(new(id,name??"Previous backup",directory,created??File.GetCreationTimeUtc(Path.Combine(folder,"backup.json")),id.Length>64,
                    File.Exists(Path.Combine(folder,"restore-transaction.json"))||pending||directory is not null&&pendingDirectories.Contains(Path.GetFullPath(directory)),Error:recoveryError is null?null:"Interrupted restore record could not be read: "+recoveryError,DateEstimated:created is null,AnimationCount:count,FileCount:files));
            }
            catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException)
            {result.Add(new(id,"Unreadable backup",null,Directory.GetCreationTimeUtc(folder),id.Length>64,false,ex.Message));}
        }
        foreach(var pending in pendingRecords.Where(p=>p.Error is not null&&!result.Any(b=>b.Id==p.Id)))
        {
            if(identity is not null&&!pending.Id.StartsWith(identity,StringComparison.OrdinalIgnoreCase)
                &&(pending.Directory is null||!pending.Directory.Equals(Path.GetFullPath(scope!.Directory),StringComparison.OrdinalIgnoreCase)))continue;
            result.Add(new(pending.Id,"Unreadable restore recovery",pending.Directory,DateTime.MinValue,pending.Id.Length>64,true,
                "Interrupted restore record could not be read: "+pending.Error,DateEstimated:true));
        }
        return result.OrderByDescending(b=>b.CreatedUtc).ToArray();
    }
    internal RecoveryPlan InspectRecovery(string id,ModEntry mod,CancellationToken token,IReadOnlySet<string>? selection=null)
    {
        using var lease=StorageLocations.Enter();StorageLocations.RequireAvailable(false);
        if(PendingTransaction(mod) is not null||!id.Equals(ModScanner.Identity(mod.Directory),StringComparison.OrdinalIgnoreCase)&&HasPendingRestore(mod))
            throw new UserNoticeException("Recover the current interrupted restore before opening an older backup for this mod.");
        var(journal,saved)=ManagedRead(id);
        if(journal.ModDirectory is {} priorDirectory&&!Path.GetFullPath(priorDirectory).Equals(Path.GetFullPath(mod.Directory),StringComparison.OrdinalIgnoreCase)
            &&PendingTransaction(mod with{Directory=priorDirectory}) is not null)
            throw new UserNoticeException("This backup belongs to an interrupted restore. Recover it in its original mod folder first.");
        if((File.GetAttributes(mod.Directory)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked mod folders cannot be restored.");
        if(File.Exists(Path.Combine(ManagedFolder(id),"restore-transaction.json")))
            throw new UserNoticeException("An interrupted restore needs recovery. Use Recover interrupted restore first.");
        var changes=new List<BackupMerge.Change>();var documents=new List<RecoveryDocument>();var evidence=0;
        var animations=new List<RecoveryAnimation>();
        var verifiedAssets=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var generated=journal.Generated.GroupBy(p=>ModScanner.Normalize(p.Key),StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var currentPaths=ModScanner.RedirectDocuments(mod.Directory).ToArray();
        var claimedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? AssetConflict(JsonNode? before,JsonNode? node,string pointer)
        {
            // A confirmed selective restore only needs to hold and re-hash
            // assets referenced by its selected mappings. The full inspection
            // still checks every entry when presenting the choices.
            if(selection is not null&&!selection.Contains(pointer))return null;
            if(pointer.Contains("/Files/",StringComparison.Ordinal)&&before is JsonValue originalValue&&originalValue.TryGetValue<string>(out var originalPath))
            {
                try{_=SampleCollector.ResolveLocalAsset(mod.Directory,originalPath,Path.GetExtension(originalPath));}
                catch(IOException){return "An original file is missing, linked or outside this mod. Use a full mod backup to recover it.";}
                catch(UnauthorizedAccessException){return "The original file cannot be accessed.";}
            }
            if(node is not JsonValue value||!value.TryGetValue<string>(out var relative))return null;
            if(!generated.TryGetValue(ModScanner.Normalize(relative),out var records))return null;
            if(records.Select(p=>p.Value).Distinct(StringComparer.Ordinal).Count()!=1)return "Conflicting generated-file records need review. The mapping will be kept.";
            var expected=records[0].Value;
            var path=GeneratedPath(mod,records[0].Key);
            if(!File.Exists(path))return null; // A missing output can still be removed from redirects.
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||PlaybackRedirects.HashFile(path,token)!=expected)
                return "The generated animation was edited; its file and mapping will be kept.";
            evidence++;
            verifiedAssets[path]=expected;
            return null;
        }
        foreach(var file in journal.Files)
        {
            token.ThrowIfCancellationRequested();
            var applied=file.Applied;
            if(applied is null && saved?.Session.Documents.FirstOrDefault(d=>Path.GetFileName(d.Path).Equals(file.Name,StringComparison.OrdinalIgnoreCase)) is {} doc)
                applied=Encoding.UTF8.GetBytes(doc.Root.ToJsonString(JsonData.Options));
            if(applied is null){changes.Add(new(file.Name,file.Name,false,"This older backup has no applied snapshot for selective recovery.",false));continue;}
            var original=JsonData.Parse(Encoding.UTF8.GetString(file.Bytes));
            var expected=JsonData.Parse(Encoding.UTF8.GetString(applied));
            var path=Path.Combine(mod.Directory,file.Name);
            if(!File.Exists(path))
            {
                var candidates=currentPaths.Where(p=>!claimedPaths.Contains(p)).Where(p=>
                {
                    var root=JsonData.Parse(Encoding.UTF8.GetString(ModScanner.ReadDocument(ModFile(mod,Path.GetFileName(p)))));
                    return BackupMerge.Canonical(root)==BackupMerge.Canonical(expected);
                }).ToArray();
                if(candidates.Length!=1){changes.Add(new(file.Name,file.Name,false,"The settings file is missing or cannot be matched uniquely after renaming.",false));continue;}
                path=candidates[0];
            }
            if(!claimedPaths.Add(path)){changes.Add(new(file.Name,file.Name,false,"Two backup documents match the same settings file.",false));continue;}
            path=ModFile(mod,Path.GetFileName(path));var bytes=ModScanner.ReadDocument(path);var hash=ModScanner.Hash(bytes);
            var current=JsonData.Parse(Encoding.UTF8.GetString(bytes));
            var aliases=new Dictionary<string,string>(StringComparer.Ordinal);
            var appliedPaths=file.AppliedOptionPaths??saved?.Session.Options.Where(o=>Path.GetFileName(saved.Session.Documents[o.Document].Path)==file.Name)
                .ToDictionary(o=>o.Id,o=>o.NodePath);
            if(file.OptionPaths is not null&&appliedPaths is not null)
                foreach(var pair in appliedPaths)
                    if(file.OptionPaths.TryGetValue(pair.Key,out var originalPath))
                        aliases[file.Name+"/"+string.Join('/',originalPath)]=file.Name+"/"+string.Join('/',pair.Value);
            var result=BackupMerge.Plan(original,expected,current,file.Name,selection,AssetConflict,aliases);
            if(JsonNode.DeepEquals(current,expected)&&!JsonNode.DeepEquals(original,expected))evidence++;
            changes.AddRange(result.Changes);
            if(saved is not null&&appliedPaths is not null)
            foreach(var option in saved.Session.Options.Where(o=>appliedPaths.ContainsKey(o.Id)))
            {
                var optionPath=string.Join('/',appliedPaths[option.Id]);
                var prefix=file.Name+(optionPath.Length==0?"":"/"+optionPath)+"/Files/";
                foreach(var animation in option.Animations)
                {
                    var ids=result.Changes.Where(c=>animation.TargetKeys.Any(key=>c.Id==prefix+key.Replace("~","~0").Replace("/","~1")))
                        .Select(c=>c.Id).ToArray();
                    if(ids.Length>0)animations.Add(new(file.Name+":"+option.Id+":"+animation.Id,option.Label,animation,ids,file.AppliedUtc));
                }
            }
            if(!JsonNode.DeepEquals(current,result.Root))documents.Add(new(Path.GetFileName(path),hash,result.Root));
        }
        // Fingerprint covers the journal, review and all current tracked documents.
        var fingerprint=ModScanner.Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{
            Journal=ModScanner.Hash(File.ReadAllBytes(Path.Combine(ManagedFolder(id),"backup.json"))),
            Review=saved is null?null:ModScanner.Hash(JsonSerializer.SerializeToUtf8Bytes(saved,SnapshotJson.Options)),
            Files=currentPaths.Order(StringComparer.OrdinalIgnoreCase).Select(p=>new{Name=Path.GetFileName(p),Hash=ModScanner.Hash(ModScanner.ReadDocument(ModFile(mod,Path.GetFileName(p))))}).ToArray()
        })));
        var backup=new ManagedBackup(id,journal.ModName??saved?.Session.DisplayName??"Previous backup",journal.ModDirectory??saved?.Session.Directory,
            journal.CreatedUtc??Directory.GetCreationTimeUtc(ManagedFolder(id)),id.Length>64,journal.RestorePending,DateEstimated:journal.CreatedUtc is null,ReloadRequired:PendingReloadTicket(mod) is not null);
        return new(backup,mod,fingerprint,[..changes],[..documents],evidence,verifiedAssets,[..animations]);
    }

    internal void RestoreAvailable(ModEntry mod,CancellationToken token)
    {
        using var lease=StorageLocations.Enter();StorageLocations.RequireAvailable(false);
        var state=InspectInstall(mod,token).State;
        if(state is SavedInstallState.ManagedRestored or SavedInstallState.ReloadPending)return;
        var id=ModScanner.Identity(mod.Directory);
        if(HasPendingRestore(mod)){RecoverInterruptedRestore(id,mod,token);return;}
        var plan=InspectRecovery(id,mod,token);
        var selected=plan.Changes.Where(c=>c.Available).Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        if(selected.Count>0){RestoreSelected(plan,selected,token);return;}
        if(plan.Changes.Any(c=>!c.Restored))
            throw new UserNoticeException("The remaining changes conflict with other edits. Use Manage backups beside the mod name to review them.");
        // All preparation may have been blocked before any mapping was written.
        // Reset that saved preparation state without touching installed files.
        if(InspectRecovery(id,mod,token).Fingerprint!=plan.Fingerprint)
            throw new UserNoticeException("The mod or backup changed. Reopen it before restoring.");
        var receipt=new RestoreReceipt(mod.Directory,ModScanner.RedirectDocuments(mod.Directory)
            .ToDictionary(p=>p,p=>ModScanner.Hash(ModScanner.ReadDocument(ModFile(mod,Path.GetFileName(p)))),StringComparer.OrdinalIgnoreCase));
        Storage.AtomicText(ManagedReceiptPath(mod),JsonSerializer.Serialize(receipt,JsonData.Options));
        RecordPendingReload(mod);
    }

    internal int RestoreSelected(RecoveryPlan approved,IReadOnlySet<string> selection,CancellationToken token,bool recovering=false)
    {
        using var lease=StorageLocations.Enter();StorageLocations.RequireAvailable(false);
        var plan=InspectRecovery(approved.Backup.Id,approved.Mod,token,selection);
        if(plan.Backup.Pending&&!recovering)throw new UserNoticeException("Recover the interrupted restore before restoring other changes.");
        if(PendingReloadTicket(plan.Mod) is not null&&!recovering)throw new UserNoticeException("Reload the previous restored changes before restoring more items.");
        if(plan.Fingerprint!=approved.Fingerprint)throw new UserNoticeException("The mod or backup changed. Review the updated restore choices first.");
        var accepted=plan.Changes.Where(c=>selection.Contains(c.Id)&&c.Available).ToArray();
        if(accepted.Length==0)throw new UserNoticeException("No selected changes can be safely restored.");
        var knownDirectory=plan.Backup.Directory;
        if(knownDirectory is null||!Path.GetFullPath(knownDirectory).Equals(Path.GetFullPath(plan.Mod.Directory),StringComparison.OrdinalIgnoreCase))
        {
            if(knownDirectory is not null&&Directory.Exists(knownDirectory))throw new UserNoticeException("The original mod folder still exists. Choose its backup rather than linking a second copy.");
            if(plan.Evidence<1)throw new UserNoticeException("The selected mod does not contain uniquely matching LalaLabs changes.");
        }
        Directory.CreateDirectory(Folder(plan.Mod));
        var transactionPath=ModTransactionPath(plan.Mod);
        var heldAssets=new List<FileStream>();
        try
        {
        foreach(var (path,expected) in plan.VerifiedAssets)
        {
            var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);heldAssets.Add(stream);
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))!=expected)
                throw new IOException("A generated file changed during restore preparation. Review it again.");
        }
        var writes=plan.Documents.Select(d=>
        {
            var before=ModScanner.ReadDocument(ModFile(plan.Mod,d.Name));
            if(ModScanner.Hash(before)!=d.Hash)throw new IOException("The mod changed while preparing restoration. Review it again.");
            return new RestoreWrite(d.Name,before,Encoding.UTF8.GetBytes(d.Root.ToJsonString(JsonData.Options)));
        }).ToArray();
        var receiptPath=ManagedReceiptPath(plan.Mod);
        var receipt=new RestoreReceipt(plan.Mod.Directory,ModScanner.RedirectDocuments(plan.Mod.Directory)
            .ToDictionary(p=>p,p=>ModScanner.Hash(ModScanner.ReadDocument(ModFile(plan.Mod,Path.GetFileName(p)))),StringComparer.OrdinalIgnoreCase));
        foreach(var write in writes)receipt.Documents[Path.Combine(plan.Mod.Directory,write.Name)]=ModScanner.Hash(write.After);
        var priorReceipt=File.Exists(receiptPath)?File.ReadAllBytes(receiptPath):null;
        Storage.AtomicText(transactionPath,JsonSerializer.Serialize(new RestoreTransaction(plan.Mod.Directory,writes,receipt,priorReceipt,plan.Backup.Id),JsonData.Options));
        try
        {
            foreach(var write in writes)
            {
                token.ThrowIfCancellationRequested();
                Storage.AtomicBytes(ModFile(plan.Mod,write.Name),write.After,ModScanner.Hash(write.Before));
            }
            Directory.CreateDirectory(Folder(plan.Mod));
            Storage.AtomicText(receiptPath,JsonSerializer.Serialize(receipt,JsonData.Options));
            RecordPendingReload(plan.Mod);
            File.Delete(transactionPath);
        }
        catch
        {
            RecoverManagedRestore(plan.Backup.Id,plan.Mod,CancellationToken.None);
            throw;
        }
        // Keep previous records and edited/generated files. They may be needed
        // by another option or unresolved change. Never delete user assets here.
        return accepted.Length;
        }
        finally{foreach(var stream in heldAssets)stream.Dispose();}
    }
    internal void RecoverManagedRestore(string id,ModEntry mod,CancellationToken token)
    {
        using var lease=StorageLocations.Enter();
        var pending=PendingTransaction(mod);if(pending is null)return;
        var path=pending.Value.Path;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked recovery data cannot be read.");
        var transaction=JsonSerializer.Deserialize<RestoreTransaction>(File.ReadAllBytes(path),JsonData.Options)
            ??throw new IOException("The restore recovery record is invalid.");
        if(!Path.GetFullPath(transaction.Directory).Equals(Path.GetFullPath(mod.Directory),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Recover this interrupted restore in its original mod folder.");
        foreach(var write in transaction.Writes)
        {
            token.ThrowIfCancellationRequested();var target=ModFile(mod,write.Name);
            var hash=ModScanner.Hash(File.ReadAllBytes(target));
            if(hash!=ModScanner.Hash(write.Before)&&hash!=ModScanner.Hash(write.After))throw new IOException("A file changed after the interrupted restore. Recovery will preserve it.");
        }
        foreach(var write in transaction.Writes.Reverse())
        {
            var target=ModFile(mod,write.Name);var hash=ModScanner.Hash(File.ReadAllBytes(target));
            if(hash!=ModScanner.Hash(write.Before))Storage.AtomicBytes(target,write.Before,ModScanner.Hash(write.After));
        }
        if(transaction.Receipt is not null)
        {
            var receiptPath=ManagedReceiptPath(mod);
            if(transaction.PriorReceipt is {} prior)Storage.AtomicBytes(receiptPath,prior);
            else File.Delete(receiptPath);
        }
        RecordPendingReload(mod);
        File.Delete(path);
    }

    internal int RecoverInterruptedRestore(string id,ModEntry mod,CancellationToken token)
    {
        using var lease=StorageLocations.Enter();
        if(PendingTransaction(mod) is not null)
        {RecoverManagedRestore(id,mod,token);return 0;}
        var(journal,_)=ManagedRead(id);
        if(!journal.RestorePending)throw new UserNoticeException("There is no interrupted restore to recover.");
        if(id!=ModScanner.Identity(mod.Directory))throw new UserNoticeException("Recover this older restore in its original installation.");
        var plan=InspectRecovery(id,mod,token);
        if(plan.Changes.Any(c=>!c.Available&&!c.Restored))throw new UserNoticeException("This interrupted restore has conflicting edits. Review its backups before recovering it.");
        var available=plan.Changes.Where(c=>c.Available).Select(c=>c.Id).ToHashSet(StringComparer.Ordinal);
        var count=available.Count>0?RestoreSelected(plan,available,token,recovering:true):0;
        if(available.Count==0)
        {
            var receipt=new RestoreReceipt(mod.Directory,ModScanner.RedirectDocuments(mod.Directory)
                .ToDictionary(p=>p,p=>ModScanner.Hash(ModScanner.ReadDocument(ModFile(mod,Path.GetFileName(p)))),StringComparer.OrdinalIgnoreCase));
            Storage.AtomicText(ManagedReceiptPath(mod),JsonSerializer.Serialize(receipt,JsonData.Options));
            RecordPendingReload(mod);
        }
        journal.RestorePending=false;
        Storage.AtomicText(Path.Combine(ManagedFolder(id),"backup.json"),JsonSerializer.Serialize(journal,JsonData.Options));
        return count;
    }

    internal void ReconnectBackup(string id,ModEntry mod,string fingerprint,CancellationToken token)
    {
        using var lease=StorageLocations.Enter();
        var plan=InspectRecovery(id,mod,token);
        if(plan.Fingerprint!=fingerprint||plan.Evidence==0)throw new UserNoticeException("No uniquely matching conversion changes were found in this mod.");
        if(plan.Backup.Directory is {} prior&&Directory.Exists(prior)&&!Path.GetFullPath(prior).Equals(Path.GetFullPath(mod.Directory),StringComparison.OrdinalIgnoreCase))
            throw new UserNoticeException("The original folder still exists. This may be another copy of the mod; it will not be linked automatically.");
        var destination=Folder(mod);var source=ManagedFolder(id);
        if(source.Equals(destination,StringComparison.OrdinalIgnoreCase))return;
        if(Directory.Exists(destination))throw new UserNoticeException("This mod already has conversion records. Manage the previous backup separately.");
        // Copy the backup first; preserve the archived source throughout.
        var stage=destination+".reconnect-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(stage);
        try
        {
        foreach(var name in new[]{"backup.json","review.json"})
        {
            var input=Path.Combine(source,name);if(!File.Exists(input))continue;
            if((File.GetAttributes(input)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backup data cannot be reconnected.");
            Storage.AtomicBytes(Path.Combine(stage,name),File.ReadAllBytes(input));
        }
        var(journal,saved)=ManagedRead(id);
        var priorDirectory=journal.ModDirectory??saved?.Session.Directory;
        var sourceReceipt=Path.Combine(source,"managed-restore.json");
        if(File.Exists(sourceReceipt))
        {
            if((File.GetAttributes(sourceReceipt)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked restore data cannot be reconnected.");
            var receipt=JsonSerializer.Deserialize<RestoreReceipt>(File.ReadAllBytes(sourceReceipt),JsonData.Options)
                ??throw new IOException("The restore receipt is invalid.");
            if(priorDirectory is null||!Path.GetFullPath(receipt.Directory).Equals(Path.GetFullPath(priorDirectory),StringComparison.OrdinalIgnoreCase))
                throw new IOException("The restore receipt belongs to a different mod folder.");
            var documents=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in receipt.Documents)
            {
                if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(entry.Key)),Path.GetFullPath(priorDirectory),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A restore receipt document is outside the original mod folder.");
                var target=ModFile(mod,Path.GetFileName(entry.Key));
                if(!documents.TryAdd(target,entry.Value))throw new IOException("The restore receipt contains duplicate documents.");
            }
            if(!PlaybackRedirects.DocumentsMatch(mod.Directory,documents,token))throw new UserNoticeException("The mod changed after restoration. Review it individually before reconnecting its backup.");
            Storage.AtomicText(Path.Combine(stage,"managed-restore.json"),JsonSerializer.Serialize(new RestoreReceipt(mod.Directory,documents),JsonData.Options));
        }
        var sourceReload=Path.Combine(source,"pending-reload.json");
        if(File.Exists(sourceReload))
        {
            if((File.GetAttributes(sourceReload)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked reload data cannot be reconnected.");
            var pending=JsonSerializer.Deserialize<PendingReload>(File.ReadAllBytes(sourceReload),JsonData.Options)
                ??throw new IOException("The pending reload record is invalid.");
            if(priorDirectory is null||!Path.GetFullPath(pending.Directory).Equals(Path.GetFullPath(priorDirectory),StringComparison.OrdinalIgnoreCase))
                throw new IOException("The pending reload belongs to a different mod folder.");
            Storage.AtomicText(Path.Combine(stage,"pending-reload.json"),JsonSerializer.Serialize(new PendingReload(mod.Directory,Guid.NewGuid().ToString("N")),JsonData.Options));
        }
        journal.ModName=mod.Name;journal.ModDirectory=mod.Directory;
        Storage.AtomicText(Path.Combine(stage,"backup.json"),JsonSerializer.Serialize(journal,JsonData.Options));
        if(saved is not null)
        {
            saved.Session.Directory=mod.Directory;saved.Session.DisplayName=mod.Name;
            foreach(var doc in saved.Session.Documents)doc.Path=Path.Combine(mod.Directory,Path.GetFileName(doc.Path));
            Storage.AtomicText(Path.Combine(stage,"review.json"),JsonSerializer.Serialize(saved,SnapshotJson.Options));
        }
        token.ThrowIfCancellationRequested();
        if(InspectRecovery(id,mod,token).Fingerprint!=fingerprint)throw new UserNoticeException("The mod or backup changed during reconnection. No active record was replaced.");
        Directory.Move(stage,destination);
        if(id.Length==64)Directory.Move(source,source+"-"+Guid.NewGuid().ToString("N"));
        }
        finally
        {
            // The staging path is fixed beneath the validated backup root;
            // delete only the files we created, never recurse into directories.
            if(Directory.Exists(stage))
            {
                foreach(var name in new[]{"backup.json","review.json","managed-restore.json","pending-reload.json"})File.Delete(Path.Combine(stage,name));
                if(!Directory.EnumerateFileSystemEntries(stage).Any())Directory.Delete(stage);
            }
        }
    }

    private bool TryRefreshRenamedReview(ModEntry mod,Review review,CancellationToken token)
    {
        var copy=ExpressStore.Copy(review);
        var currentPaths=ModScanner.RedirectDocuments(mod.Directory).ToArray();
        if(currentPaths.Length!=copy.Session.Documents.Count)return false;
        var claimed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var renamed=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var presentationChanged=false;
        var matchesCache=new BackupMerge.MatchCache();
        foreach(var doc in copy.Session.Documents)
        {
            token.ThrowIfCancellationRequested();var path=doc.Path;
            if(!File.Exists(path))
            {
                var matches=currentPaths.Where(p=>!claimed.Contains(p)&&BackupMerge.Canonical(JsonData.Parse(Encoding.UTF8.GetString(ModScanner.ReadDocument(ModFile(mod,Path.GetFileName(p))))))==BackupMerge.Canonical(doc.Root)).ToArray();
                if(matches.Length!=1)return false;path=matches[0];
            }
            if(!claimed.Add(path))return false;
            renamed[Path.GetFileName(doc.Path)]=Path.GetFileName(path);
            var bytes=ModScanner.ReadDocument(ModFile(mod,Path.GetFileName(path)));
            var current=JsonData.Parse(Encoding.UTF8.GetString(bytes));
            if(BackupMerge.Canonical(doc.Root)!=BackupMerge.Canonical(current))return false;
            presentationChanged|=!JsonNode.DeepEquals(doc.Root,current)||!doc.Path.Equals(path,StringComparison.OrdinalIgnoreCase);
            var options=copy.Session.Options.Where(o=>copy.Session.Documents[o.Document]==doc).ToArray();
            foreach(var option in options)
            {
                var nodePath=option.NodePath.ToArray();JsonNode? old=doc.Root;JsonNode? next=current;
                for(var p=0;p<nodePath.Length;p++)
                {
                    if(old is JsonArray oa&&next is JsonArray na)
                    {var index=int.Parse(nodePath[p]);var match=BackupMerge.Match(na,oa[index],cache:matchesCache);if(match<0)return false;old=oa[index];next=na[match];nodePath[p]=match.ToString();}
                    else{old=BackupMerge.At(old,[nodePath[p]]);next=BackupMerge.At(next,[nodePath[p]]);}
                }
                option.NodePath=nodePath;
                if(next is JsonObject node)
                {
                    var label=node["Name"]?.ToString();
                    var container=Array.FindLastIndex(nodePath,p=>p is "Options" or "DataContainers");
                    var group=container>=0?BackupMerge.At(current,nodePath.Take(container)) as JsonObject:null;
                    option.Label=label is null?option.Label:group?["Name"] is {} groupName?groupName+" / "+label:label;
                }
            }
            doc.Root=current;doc.DiskHash=ModScanner.Hash(bytes);doc.Path=path;
        }
        try
        {
            var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var option in copy.Session.Options)PlaybackRedirects.VerifyAnimations(copy.Session,option,option.Animations.Where(ReviewTest.HasPlaybackMapping),hashes,token);
        }
        catch(Exception ex)when(ex is IOException or InvalidOperationException){return false;}
        var journal=Read(mod);
        if(journal is not null)
        {
            journal.RequiresSelectiveRestore|=presentationChanged;
            for(var i=0;i<journal.Files.Count;i++)
            {
                var file=journal.Files[i];var name=renamed.GetValueOrDefault(file.Name)??file.Name;
                if(copy.Session.Documents.FirstOrDefault(d=>Path.GetFileName(d.Path)==name) is {} d&&!file.ExpectedHashes.Contains(d.DiskHash))file.ExpectedHashes.Add(d.DiskHash);
                journal.Files[i]=file with{Name=name,OptionPaths=file.OptionPaths??review.Session.Options
                    .Where(o=>Path.GetFileName(review.Session.Documents[o.Document].Path)==file.Name).ToDictionary(o=>o.Id,o=>o.NodePath.ToArray())};
            }
            SaveJournal(mod,journal);
        }
        copy.Session.DisplayName=mod.Name;SaveReview(mod,copy);return true;
    }
}
