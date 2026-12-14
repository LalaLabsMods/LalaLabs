using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void ChangeAnimationAudio(ReviewTest test,bool restore)
    {
        ActivateBatchOption(test.Option);
        var current=review!;RequirePenumbraReady(selected!);EndTest();
        var linkedFollowUp = LinkedFollowUp(test, (applied, peer, primary) => AudioMuteConversion.Change(applied, peer, restore, OperationToken));
        screen=Screen.Convert;
        StartStage(restore?"Restoring animation audio…":"Checking animation audio…",.15f,RunDisk(()=>
        {
            try{return AudioMuteConversion.Change(current,test,restore,OperationToken);}
            catch(InvalidDataException ex){throw new UserNoticeException(ex.Message,ex);}
        }),conversion=>Apply(conversion,retry:true,reapplyAdjustments:false,
            afterApply:linkedFollowUp ?? (_=>Notify(restore?"Animation audio restored.":"Supported animation audio muted."))),Screen.Review);
    }
}
