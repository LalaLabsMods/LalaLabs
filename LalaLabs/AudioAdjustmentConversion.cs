using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class AudioAdjustmentConversion
{
    internal sealed record Selection(AudioSettings Settings,bool Spatial,int Sounds,string? Reason=null);
    private static IEnumerable<JsonObject> Nodes(JsonNode? node)
    {
        if(node is JsonObject obj)
        {
            yield return obj;
            foreach(var (key,child) in obj)if(key is not ("Files" or "FileSwaps"))foreach(var item in Nodes(child))yield return item;
        }
        else if(node is JsonArray array)foreach(var child in array)foreach(var item in Nodes(child))yield return item;
    }
    private static JsonObject[] Owners(Review review,TestOption option,string path)
    {
        bool Has(JsonObject node)=>node["Files"]?[path] is not null||node["FileSwaps"]?[path] is not null;
        var own=ModScanner.OptionNode(review.Session,option);
        if(Has(own))return [own];
        return review.Session.Documents.SelectMany(d=>Nodes(d.Root)).Where(Has).ToArray();
    }
    internal static Selection Inspect(Review review,ReviewTest test,Func<string,byte[]?> native,CancellationToken token)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var reader=new AutomaticConversion(review.Session,token);
            var infos=new List<ScdAudio.Info>();
            var files=ModScanner.Files(review.Session,test.Option);
            var paps=test.PlaybackAnimations.SelectMany(a=>a.TargetKeys).Select(k=>files[k]!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach(var pap in paps)
                foreach(var path in PapInspector.AttachedAudio(reader.ReadPreparedAsset(pap)))paths.Add(path);
            foreach(var path in paths){token.ThrowIfCancellationRequested();infos.Add(ScdAudio.Inspect(Resolve(review,test.Option,reader,path,native)));}
            reader.VerifyReadSources();
            if(infos.Count==0)return new(new(1,100,true,30),false,0,"This animation has no directly attached sound file.");
            return new(infos[0].Settings,infos.All(i=>i.Spatial),paths.Count);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or UserNoticeException or ArgumentException or NotSupportedException)
        {return new(new(1,100,true,30),false,paths.Count,ex.Message);}
    }
    private static byte[] Resolve(Review review,TestOption option,AutomaticConversion reader,string path,Func<string,byte[]?> native,HashSet<string>? trail=null)
    {
        trail??=new(StringComparer.OrdinalIgnoreCase);
        if(trail.Count>16||!trail.Add(path))throw new InvalidDataException("This sound has cyclic redirects.");
        var sources=Owners(review,option,path).Select(o=>o["Files"]?[path] is {} local
            ?(Type:"Files",Value:local.GetValue<string>()):(Type:"FileSwaps",Value:o["FileSwaps"]![path]!.GetValue<string>()))
            .Distinct().ToArray();
        if(sources.Length>1)throw new UserNoticeException("Different mod options provide this sound. Its source cannot be chosen safely.");
        if(sources is [{Type:"Files"} file])return reader.ReadPreparedAsset(file.Value);
        if(sources is [{Type:"FileSwaps"} swap])
        {
            // Intersecting two different option conditions requires Penumbra's
            // resolved collection state; do not flatten those dependencies.
            if(Owners(review,option,swap.Value).Length>0)throw new UserNoticeException("This sound uses linked option redirects that cannot be adjusted safely yet.");
            return Resolve(review,option,reader,swap.Value,native,trail);
        }
        return native(path)??throw new UserNoticeException("The attached sound file could not be found.");
    }
    internal static Conversion Change(Review current,ReviewTest test,AudioSettings settings,Func<string,byte[]?> native,CancellationToken token,bool? muted=null)
    {
        var review=ExpressStore.Copy(current);var result=new Conversion(review,new AutomaticConversion(review.Session,token));
        try
        {
            var changed=false;
            var option=review.Session.Options.Single(o=>o.Id==test.Option.Id);
            foreach(var source in test.PlaybackAnimations)
            {
                token.ThrowIfCancellationRequested();PlaybackRedirects.VerifyFiles(current.Session,test.Option,[source],token);
                var animation=option.Animations.Single(a=>a.Id==source.Id);var files=ModScanner.Files(review.Session,option);
                var paps=animation.TargetKeys.ToDictionary(k=>k,k=>result.Writer.ReadPreparedAsset(files[k]!.GetValue<string>()));
                var paths=paps.Values.SelectMany(PapInspector.AttachedAudio).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(paths.Length==0)continue;
                changed=true;
                var state=new AudioAdjustmentState{Settings=settings};var redirects=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(var path in paths)
                {
                    var prior=animation.AudioAdjustment?.Sources.SingleOrDefault(s=>s.Alias.Equals(path,StringComparison.OrdinalIgnoreCase)||s.Original.Equals(path,StringComparison.OrdinalIgnoreCase));
                    var bytes=prior is null?Resolve(review,option,result.Writer,path,native):result.Writer.ReadPreparedAsset(prior.Baseline);
                    var info=ScdAudio.Inspect(bytes);
                    var effective=info.Spatial?settings:settings with{Proximity=info.Settings.Proximity,Range=info.Settings.Range};
                    var adjusted=ScdAudio.Adjust(bytes,effective);
                    // Unique per animation; never overwrite a shared song redirect.
                    var alias=prior?.Alias??"sound/lalalabs/audio_"+Guid.NewGuid().ToString("N")+".scd";
                    state.Sources.Add(new(prior?.Original??path,alias,prior?.Baseline??result.Writer.PrepareVfxLibraryAsset(bytes,".scd")));
                    var local=result.Writer.PrepareVfxLibraryAsset(adjusted,".scd");
                    var owners=Owners(review,option,path);
                    if(owners.Length==0)owners=[ModScanner.OptionNode(review.Session,option)];
                    // Put the alias beside its original sound mapping. A separate
                    // Music On/Off option must retain control over the song.
                    foreach(var owner in owners)
                    {
                        if(owner["Files"] is not JsonObject audioFiles){audioFiles=new();owner["Files"]=audioFiles;}
                        audioFiles[alias]=local;
                    }
                    redirects[path]=alias;
                }
                animation.AudioAdjustment=state;
                var keepMuted=muted??animation.MutedAudio is {Count:>0};
                var muteBaselines=new Dictionary<string,AudioMuteTimeline>();
                // Changing sound paths invalidates mute signatures. Restore/re-mute
                // around the metadata edit so Restore audio remains reversible.
                foreach(var key in paps.Keys.ToArray())
                {
                    var bytes=paps[key];
                    if(animation.MutedAudio?.TryGetValue(key,out var mute)==true)bytes=PapInspector.RestoreAudio(bytes,mute);
                    bytes=PapInspector.RedirectAudio(bytes,redirects);
                    if(keepMuted)
                    {
                        var muteResult=PapInspector.MuteAudio(bytes);bytes=muteResult.Bytes;
                        if(muteResult.Baseline is {} baseline)muteBaselines[key]=baseline;
                    }
                    paps[key]=bytes;
                }
                animation.MutedAudio=muteBaselines.Count>0?muteBaselines:null;
                result.Writer.PrepareAssets(option,animation,review.History.Single(h=>h.OptionId==option.Id),paps,"AdjustAudio",preserveBody:true);
                if(animation.SafetyBlocked||animation.BlockReason is not null)throw new UserNoticeException("The adjusted animation did not pass validation. No changes were applied.");
                ManualLipConversion.RebaseFilteredBody(result,option,animation,token,facialChange:false);
                animation.Feedback=AnimationFeedback.NotTested;animation.Status="Audio adjusted";
            }
            if(!changed)throw new UserNoticeException("This animation has no directly attached sound file.");
            result.Writer.VerifyReadSources();return result;
        }
        catch{result.Writer.Dispose();throw;}
    }
    internal static void Reapply(Conversion conversion,CancellationToken token)
    {
        foreach(var (option,animation) in conversion.Review.Rows)
        {
            if(animation.AudioAdjustment is not {} state||animation.DisabledLalafell is not null||!ReviewTest.HasPlaybackMapping(animation))continue;
            var files=ModScanner.Files(conversion.Review.Session,option);
            var paths=state.Sources.ToDictionary(s=>s.Original,s=>s.Alias,StringComparer.OrdinalIgnoreCase);
            var outputs=animation.TargetKeys.ToDictionary(k=>k,k=>PapInspector.RedirectAudio(conversion.Writer.ReadPreparedAsset(files[k]!.GetValue<string>()),paths));
            if(outputs.All(p=>ModScanner.Hash(p.Value)==animation.PreparedTargetHashes?.GetValueOrDefault(p.Key)))continue;
            token.ThrowIfCancellationRequested();
            conversion.Writer.PrepareAssets(option,animation,conversion.Review.History.Single(h=>h.OptionId==option.Id),outputs,"AdjustAudio",preserveBody:true);
            if(animation.BlockReason is not null)throw new UserNoticeException("Audio adjustments could not be reapplied safely.");
        }
    }
}
