using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    // Standard opening uses the same PreparationRecheck service through its
    // staged loading page. Bulk/Express call it on their existing scan worker.
    private Review RecheckSavedPreparation(ModEntry mod,Review existing,CancellationToken token,int modCount=1)
    {
        facialConversion.ForPreparation(token).CheckVanillaTargets(existing);
        if(!PreparationRecheck.Needed(existing))return existing;
        var candidates=existing.Rows.Where(r=>PreparationRecheck.Due(r.Animation))
            .Select(r=>(r.Option.Id,r.Animation.Id)).ToHashSet();
        var prepared=PreparationRecheck.Prepare(existing,token,RetargetPredictivePap,facialConversion,ReportScanProgress);
        using var writer=prepared.Writer;
        backups.Prepare(mod,prepared,token,modCount);
        var changed=writer.Write(()=>RequirePenumbraReady(mod));
        backups.SaveReview(mod,prepared.Review);
        if(changed)ReloadOnFramework(mod).GetAwaiter().GetResult();
        foreach(var (option,animation) in prepared.Review.Rows)
            if(candidates.Contains((option.Id,animation.Id))&&ReviewTest.HasPlaybackMapping(animation))
                prepared.Review.RecheckedPreparations.Add((option.Id,animation.Id));
        return prepared.Review;
    }
}
