using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private Task? backupOperation;

    // Both disk completion and the framework reload belong to registered work,
    // not to the panel. Hiding the UI cannot strand a completed disk restore.
    private Task<bool> ReloadManagedAsync(ModEntry mod)=>backgroundWork.Start(async()=>
    {
        var token=lifetime.Token;
        var ticket=await Task.Run(()=>backups.PendingReloadTicket(mod),token).ConfigureAwait(false);
        await ReloadOnFramework(mod,restored:true).ConfigureAwait(false);
        await Task.Run(()=>backups.CompleteManagedReload(mod,ticket),token).ConfigureAwait(false);
        return true;
    });

    private void StartManagedBackupAction(BackupManager state,ModEntry mod,Func<int> work)
    {
        state.OperationError=state.Error=state.Info=null;
        var action=state.Action=RunDisk(work,writes:true);
        state.ReloadTarget=mod;
        state.Reload=backgroundWork.Start(()=>BackupOperation.Complete(action,async()=>{await ReloadManagedAsync(mod).ConfigureAwait(false);}));
        backupOperation=diskWork=state.Reload;diskWorkIsWriting=true;
    }

    private void RetryManagedReload(BackupManager state,ModEntry mod)
    {
        state.OperationError=state.Error=null;
        state.ReloadTarget=mod;state.Reload=ReloadManagedAsync(mod);
        backupOperation=diskWork=state.Reload;diskWorkIsWriting=true;
    }

    private Backups.SavedInstall InspectSavedInstallWithReload(ModEntry mod,CancellationToken token)
    {
        var saved=backups.InspectInstall(mod,token);
        if(saved.State!=SavedInstallState.ReloadPending)return saved;
        ReloadManagedAsync(mod).GetAwaiter().GetResult();
        return backups.InspectInstall(mod,token);
    }
}
