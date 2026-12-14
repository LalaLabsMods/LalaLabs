using LalaTrainer.Core;

namespace LalaLabs;

internal static class AudioMuteConversion
{
    internal static void Reapply(Conversion conversion,CancellationToken token)
    {
        foreach(var (option,animation) in conversion.Review.Rows)
        {
            if(animation.MutedAudio is not {Count:>0}||animation.DisabledLalafell is not null||!ReviewTest.HasPlaybackMapping(animation))continue;
            var files=ModScanner.Files(conversion.Review.Session,option);
            var outputs=new Dictionary<string,byte[]>();var changed=false;
            foreach(var key in animation.TargetKeys)
            {
                token.ThrowIfCancellationRequested();
                var bytes=conversion.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                var mute=PapInspector.MuteAudio(bytes);outputs[key]=mute.Bytes;
                if(mute.Baseline is {} baseline){animation.MutedAudio[key]=baseline;changed=true;}
            }
            if(!changed)continue;
            conversion.Writer.PrepareAssets(option,animation,conversion.Review.History.Single(h=>h.OptionId==option.Id),outputs,"MuteAudio",preserveBody:true);
            if(animation.BlockReason is not null)throw new UserNoticeException("The muted animation did not pass validation. No changes were applied.");
            if(animation.BoneFilter is {} filter)filter.Outputs=animation.TargetKeys.ToDictionary(key=>key,key=>files[key]!.GetValue<string>());
        }
    }
    internal static Conversion Change(Review current,ReviewTest test,bool restore,CancellationToken token)
    {
        var review=ExpressStore.Copy(current);
        var result=new Conversion(review,new AutomaticConversion(review.Session,token));
        try
        {
            var option=review.Session.Options.Single(o=>o.Id==test.Option.Id);
            var changed=false;
            foreach(var source in test.PlaybackAnimations)
            {
                token.ThrowIfCancellationRequested();
                PlaybackRedirects.VerifyFiles(current.Session,test.Option,[source],token);
                var animation=option.Animations.Single(a=>a.Id==source.Id);
                var files=ModScanner.Files(review.Session,option);
                var outputs=new Dictionary<string,byte[]>();
                var baselines=new Dictionary<string,AudioMuteTimeline>();
                foreach(var key in animation.TargetKeys)
                {
                    var bytes=result.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                    if(restore)
                    {
                        outputs[key]=animation.MutedAudio?.TryGetValue(key,out var baseline)==true
                            ? PapInspector.RestoreAudio(bytes,baseline):bytes;
                        changed|=!outputs[key].SequenceEqual(bytes);
                    }
                    else
                    {
                        var mute=PapInspector.MuteAudio(bytes);outputs[key]=mute.Bytes;
                        if(mute.Baseline is {} baseline){baselines[key]=baseline;changed=true;}
                    }
                }
                // Restore operates on the current PAP, retaining later bone edits.
                animation.MutedAudio=restore?null:baselines.Count>0?baselines:null;
                if(outputs.Any(p=>ModScanner.Hash(p.Value)!=animation.PreparedTargetHashes?.GetValueOrDefault(p.Key)))
                {
                    result.Writer.PrepareAssets(option,animation,review.History.Single(h=>h.OptionId==option.Id),outputs,
                        restore?"RestoreAudio":"MuteAudio",preserveBody:true);
                    if(animation.BoneFilter is {} filter)
                    {
                        var editedFiles=ModScanner.Files(review.Session,option);
                        filter.Outputs=animation.TargetKeys.ToDictionary(key=>key,key=>editedFiles[key]!.GetValue<string>());
                    }
                    if(animation.BlockReason is not null)throw new UserNoticeException("The edited animation did not pass validation. No audio changes were applied.");
                    animation.Status=restore?"Audio restored":"Audio muted";
                }
            }
            if(!changed)throw new UserNoticeException(restore?"No muted audio was found to restore.":"No directly attached sound was found in this animation. Audio from effects or other files is not supported yet.");
            LinkedGenderPolicy.ClearResolvedNotices(option, option.Animations.Where(a => test.Animations.Any(t => t.Id == a.Id)));
            return result;
        }
        catch{result.Writer.Dispose();throw;}
    }
}
