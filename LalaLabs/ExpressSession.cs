using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class ExpressStore
{
    internal bool HasRecovery=>File.Exists(FilePath)||File.Exists(Path.Combine(config,"express-queue.json"));
    private bool recoveryNeedsRepair;
    internal Action? BeforeRecoveryFlush {get;init;}
    // This ledger contains only actual installed edits and their results. It has
    // no scan scope, pending queue or resume UI. Registration records avoid a full
    // queue/mod rewrite on every click while retaining interrupted-write recovery.
    private void RegisterRecoveryEdit(ExpressQueue queue)
    {
        lock(journalGate)
        {
            var pending=queue.Transaction??throw new IOException("Missing Express transaction.");
            var (mod,item)=Find(queue,pending.Item);
            Directory.CreateDirectory(config);
            if(!File.Exists(FilePath))
                Storage.AtomicText(FilePath,JsonSerializer.Serialize(new ExpressQueue{Root=queue.Root,
                    JournalId=queue.JournalId,JournalSequence=queue.JournalSequence},JsonData.Options));
            else if(JsonData.Parse(File.ReadAllText(FilePath))["JournalId"]?.GetValue<string>()!=queue.JournalId)
                throw new UserNoticeException("An earlier Express write still needs recovery. Finish it before making another change.");
            if(!recoveryMods.Contains(mod.Mod.Key))
            {
                Append(queue,new(){Kind="RegisterMod",Item=item.Id,Mod=new(){Mod=mod.Mod,Review=pending.Before,Items=[Copy(pending.Previous)]}});
                recoveryMods.Add(mod.Mod.Key);
            }
            else if(!recoveryItems.Contains(item.Id))
                Append(queue,new(){Kind="RegisterItem",Item=item.Id,ModKey=mod.Mod.Key,State=Copy(pending.Previous)});
            recoveryItems.Add(item.Id);
        }
    }

    internal void EndSession()
    {
        lock(journalGate)
        {
            if(!sessionOnly)throw new InvalidOperationException("Only a temporary Express session can be ended.");
            if(recoveryNeedsRepair)throw new UserNoticeException("Express recovery storage needs checking. Restore free disk space, then reload LalaLabs before finishing this session.");
            if(File.Exists(FilePath)&&JsonData.Parse(File.ReadAllText(FilePath))["JournalId"]?.GetValue<string>()==sessionSnapshot?.JournalId)
            {File.Delete(JournalPath);File.Delete(FilePath);}
            sessionSnapshot=null;recoveryMods.Clear();recoveryItems.Clear();recoveryBegins.Clear();
            ClearUnreferencedCheckpoints();
        }
    }

    internal void RecoverInstalledEdits(Backups backups,Action<ModEntry> requireReady,string root)
    {
        if(!sessionOnly)throw new InvalidOperationException("Recovery requires a temporary Express session.");
        if(sessionSnapshot is not null)throw new UserNoticeException("Finish the current Express session before starting another.");
        // Read old resumable queues once for migration, then discard their scope.
        foreach(var store in new[]{new ExpressStore(config),new ExpressStore(config,recoveryLedger:true)})
        {
            var recordedAt=new[]{store.FilePath,store.JournalPath}.Where(File.Exists).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            var recovered=store.Load(root,requireReady,publishRecoveredReviews:false);
            if(recovered is null)continue;
            if(!string.Equals(root,recovered.Root,StringComparison.OrdinalIgnoreCase))
                throw new UserNoticeException("The previous Express changes belong to another Penumbra folder. Switch back to recover them first.");
            foreach(var mod in recovered.Mods.Where(m=>m.Error is null&&!m.Mod.IsMissing()))
            {
                requireReady(mod.Mod);
                // A normal-mode or external edit wins over an older recovery snapshot.
                if(!DocumentsEqual(mod.Review))continue;
                var current=backups.LoadReview(mod.Mod);
                if(current is not null&&backups.ReviewSavedAfter(mod.Mod,recordedAt)&&DocumentsEqual(current))continue;
                backups.SaveReview(mod.Mod,mod.Review);
            }
            File.Delete(store.JournalPath);File.Delete(store.FilePath);
            while(store.PendingReloads.TryDequeue(out var pending))PendingReloads.Enqueue(pending);
        }
        ClearUnreferencedCheckpoints();
    }
    private void ClearUnreferencedCheckpoints()
    {
        if(File.Exists(Path.Combine(config,"express-queue.json"))||File.Exists(Path.Combine(config,"express-edit-recovery.json"))
            ||!Directory.Exists(CheckpointDirectory))return;
        if((File.GetAttributes(CheckpointDirectory)&FileAttributes.ReparsePoint)!=0)return;
        foreach(var path in Directory.EnumerateFiles(CheckpointDirectory,"*.json"))
        {
            var stem=Path.GetFileNameWithoutExtension(path);
            if(stem.Length==64&&stem.All(Uri.IsHexDigit)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)File.Delete(path);
        }
    }
}
