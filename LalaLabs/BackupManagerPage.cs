using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed class BackupManager(ModEntry? mod,ModEntry[] installed)
    {
        internal ModEntry? Mod=mod;
        internal readonly ModEntry[] Installed=installed;
        internal readonly BackupManagerPresentation Presentation=new(installed);
        internal BackupManagerPresentation.Recovery? Recovery;
        internal readonly Dictionary<string,(float Width,float Size,string Text)> TextCache=new(StringComparer.Ordinal);
        internal Backups.ManagedBackup[] Entries=[];
        internal string? Id;
        internal Backups.RecoveryPlan? Plan;
        internal Task<Backups.ManagedBackup[]>? Inventory;
        internal Task<Backups.RecoveryPlan>? Inspection;
        internal Task<BackupManagerPresentation.Recovery>? PresentationWork;
        internal Task<int>? Action;
        internal Task<bool>? Reload;
        internal ModEntry? ReloadTarget;
        internal bool ReloadFailed;
        internal HashSet<string> Selected=new(StringComparer.Ordinal);
        internal readonly bool AllMods=mod is null;
        internal bool Confirm;
        internal bool Reconnect;
        internal string? Error;
        internal string? OperationError;
        internal string? Info;
        internal string Search="";
        internal int Page;
        internal bool Locate;
        internal int Tab=mod is null?2:0;
        internal int DrawnTab=-1;
        internal int DrawnPage=-1;
        internal readonly HashSet<string> Details=new(StringComparer.Ordinal);
        internal bool ConflictsOnly;
        internal bool Busy=>Inventory is not null||Inspection is not null||PresentationWork is not null||Action is not null||Reload is not null;
    }
    private BackupManager? backupManager;
    private void OpenBackupManager(ModEntry? mod=null)
    {
        if(stage is not null||testing is not null||LivePoseBusy||modBatch is not null||expressQueue is not null
            ||settingsWrite is not null||feedbackWrite is {IsCompleted:false}||diskWork is {IsCompleted:false}||backupOperation is {IsCompleted:false})
            throw new UserNoticeException("Finish the current operation before managing backups.");
        if(mod is not null)RequirePenumbraReady(mod);
        EndTest();
        var root=PenumbraStatus==Readiness.Ready?penumbra.Directory():"";
        var installed=PenumbraStatus==Readiness.Ready?penumbra.Mods().Select(p=>new ModEntry(p.Value,Path.Combine(root,p.Key),p.Key,DateTime.MinValue))
            .OrderBy(m=>m.Name,StringComparer.CurrentCultureIgnoreCase).ToArray():[];
        var state=backupManager=new(mod,installed);
        state.Inventory=RunDisk(()=>backups.ManagedInventory(OperationToken,mod));
    }
    private void InspectManagedBackup(BackupManager state,string id)
    {
        if(state.Mod is not {} mod)return;
        state.Id=id;state.Plan=null;state.Recovery=null;state.Selected.Clear();state.Details.Clear();state.Error=state.OperationError;state.Confirm=false;state.Page=0;state.ConflictsOnly=false;
        state.Inspection=RunDisk(()=>backups.InspectRecovery(id,mod,OperationToken));
    }
    private void PollBackupManager(BackupManager state)
    {
        if(state.Inventory is {IsCompleted:true} inventory)
        {
            state.Inventory=null;
            try
            {
                state.Entries=inventory.GetAwaiter().GetResult();
                state.Presentation.SetEntries(state.Entries);
                if(state.Mod is {} mod)
                {
                    var id=state.Presentation.Find(state.Id)?.Backup.Id??state.Presentation.Find(ModScanner.Identity(mod.Directory))?.Backup.Id
                        ??state.Presentation.Visible(mod,false,"").FirstOrDefault()?.Backup.Id;
                    if(id is not null)InspectManagedBackup(state,id);
                }
            }
            catch(Exception ex){state.Error=ex.GetBaseException().Message;}
        }
        if(state.Inspection is {IsCompleted:true} inspection)
        {
            state.Inspection=null;
            try
            {
                var result=inspection.GetAwaiter().GetResult();state.Plan=result;
                state.ReloadFailed=result.Backup.ReloadRequired;
                if(state.ReloadFailed){state.ReloadTarget=result.Mod;state.Info="The mod needs to be reloaded in Penumbra before testing. Use Retry Penumbra reload below.";}
                // Resolve game-sheet names here, then build groups, file labels
                // and selection arrays on the background worker.
                var byTargets=new Dictionary<string,string>(StringComparer.Ordinal);
                var names=new Dictionary<AnimationCase,string>();
                foreach(var entry in result.Animations??[])
                {
                    var a=entry.Animation;var key=(a.IsLipSync?"lip:":"")+string.Join('|',a.IsLipSync&&a.LipSyncBodyTargets is {Count:>0} bodyTargets?bodyTargets:a.TargetKeys);
                    if(!byTargets.TryGetValue(key,out var name))byTargets[key]=name=emotes.Find(a).Name;
                    names[a]=name;
                }
                state.PresentationWork=RunDisk(()=>{var display=new BackupManagerPresentation.Recovery(result);display.GroupAnimations(a=>names[a]);return display;});
            }
            catch(Exception ex){state.Error=ex.GetBaseException().Message;}
        }
        if(state.PresentationWork is {IsCompleted:true} presentation)
        {
            state.PresentationWork=null;
            try{state.Recovery=presentation.GetAwaiter().GetResult();state.TextCache.Clear();}
            catch(Exception ex){state.Error=ex.GetBaseException().Message;}
        }
        if(state.Action is {IsCompleted:true} action)
        {
            state.Action=null;
            try
            {
                var count=action.GetAwaiter().GetResult();
                state.Info=count<0?"Backup reconnected. You can now reopen the mod or restore its available changes.":count==0?"Interrupted restore recovered. Review the restore choices again.":$"Restored {count} changes. Other edits and unresolved backups were kept.";
                // Saved review is stale after restoration. Do not allow testing it.
                if(count>=0&&state.Mod?.Key==selected?.Key){review=null;plan?.Writer.Dispose();plan=null;screen=Screen.Browse;}
                if(count<0)
                {if(state.Mod is {} connected)state.Id=ModScanner.Identity(connected.Directory);}
                else {state.Selected.Clear();state.Plan=null;state.Recovery=null;}
                RefreshBackupInventory();
            }
            catch(Exception ex)
            {state.OperationError=state.Error=ex.GetBaseException().Message;state.Plan=null;state.Recovery=null;state.Selected.Clear();}
        }
        if(state.Reload is {IsCompleted:true} reload)
        {
            state.Reload=null;
            try
            {
                if(reload.GetAwaiter().GetResult())
                {
                    if(state.ReloadFailed)state.Info="Penumbra reloaded successfully. You can now reopen the mod or review its restore choices.";
                    state.ReloadFailed=false;state.Error=state.OperationError=null;
                }
            }
            catch(Exception ex){state.ReloadFailed=true;state.Info="Files were restored, but Penumbra could not reload them. Retry the reload before testing.";state.OperationError=state.Error=ex.GetBaseException().Message;}
            state.Inventory=RunDisk(()=>backups.ManagedInventory(OperationToken,state.AllMods?null:state.Mod));
            if(screen==Screen.Browse&&browserLoad is null)StartBrowserLoad(forceRecheck:false,minimumScanSeconds:0);
        }
    }
}
