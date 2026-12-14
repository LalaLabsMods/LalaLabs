using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record VfxImportSource(int Option,string Path,string Name);

internal static class VfxAttachmentConversion
{
    private static string CleanSourcePath(string path)=>path.Replace("/attach_","/source_",StringComparison.Ordinal);
    internal static void Reapply(Conversion conversion,CancellationToken token)
    {
        foreach(var (option,animation) in conversion.Review.Rows)
        {
            if(animation.AddedVfx is not {} state || animation.DisabledLalafell is not null || !ReviewTest.HasPlaybackMapping(animation))continue;
            // Leave earlier attachments available in the editor for recovery.
            // Playback blocks them until replacement/removal repairs the aliases.
            if(state.FormatVersion<1)continue;
            var files=ModScanner.Files(conversion.Review.Session,option);
            var output=new Dictionary<string,byte[]>();var changed=false;
            foreach(var key in animation.TargetKeys)
            {
                token.ThrowIfCancellationRequested();var bytes=conversion.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                output[key]=PapInspector.AttachLibraryVfx(bytes,state);changed|=!output[key].AsSpan().SequenceEqual(bytes);
            }
            if(state.Active && files[CleanSourcePath(state.Path)] is {} raw)
            {
                var frames=output.Values.Select(PapInspector.VfxAttachmentFrames).ToArray();
                var final=VfxEffectAdapter.Prepare(conversion.Writer.ReadPreparedAsset(raw.GetValue<string>()),frames.Contains(-1)?-1:frames.Max(),remapAttachments:false);
                files[state.Path]=conversion.Writer.PrepareVfxAsset(final);
            }
            if(!changed)continue;
            conversion.Writer.PrepareAssets(option,animation,conversion.Review.History.Single(h=>h.OptionId==option.Id),output,"AttachVfx",preserveBody:true);
            if(animation.BlockReason is not null)throw new UserNoticeException("The VFX attachment did not pass validation. Nothing was applied.");
            ManualLipConversion.RebaseFilteredBody(conversion,option,animation,token,facialChange:false);
        }
    }

    internal static Conversion Change(Review current,ReviewTest test,VfxLibraryPayload? effect,CancellationToken token,VfxLibraryPayload? legacyRepair=null)
    {
        var review=ExpressStore.Copy(current);var result=new Conversion(review,new AutomaticConversion(review.Session,token));
        try
        {
            var rows=BoneFilterConversion.TailTargets(current,test,"VFX attachment");
            if(rows.Length==0)throw new UserNoticeException("Select a prepared body animation.");
            foreach(var row in rows)
            {
                var originalOption=current.Session.Options.Single(o=>o.Id==row.Option);
                var original=originalOption.Animations.Single(a=>a.Id==row.Animation);
                if(!ExpressionConversion.IsBody(original) || original.SafetyBlocked || original.BlockReason is not null || original.DisabledLalafell is not null)
                    throw new UserNoticeException("Select a prepared body animation.");
                PlaybackRedirects.VerifyFiles(current.Session,originalOption,[original],token);
                var option=review.Session.Options.Single(o=>o.Id==row.Option);var animation=option.Animations.Single(a=>a.Id==row.Animation);
                var files=ModScanner.Files(review.Session,option);var previous=animation.AddedVfx;
                if(effect is null && previous is not {Active:true})continue;
                var path=effect is null ? previous!.Path : "vfx/lalalabs/attach_"+Guid.NewGuid().ToString("N")+".avfx";
                var state=new AddedVfxState{LibraryId=effect?.Entry.Id??previous!.LibraryId,Name=effect?.Entry.Name??previous!.Name,Path=path,Active=effect is not null,FormatVersion=1,
                    PreviousPaths=previous is null ? [] : previous.PreviousPaths.Append(previous.Path).Where(p=>p!=path).Distinct().ToList()};
                var replacements=new Dictionary<string,byte[]>();var maxFrames=1;
                foreach(var key in animation.TargetKeys)
                {
                    token.ThrowIfCancellationRequested();var bytes=result.Writer.ReadPreparedAsset(files[key]!.GetValue<string>());
                    var frames=PapInspector.VfxAttachmentFrames(bytes);
                    maxFrames=maxFrames==-1 || frames==-1 ? -1:Math.Max(maxFrames,frames);
                    replacements[key]=PapInspector.AttachLibraryVfx(bytes,state);
                }
                var payload=effect ?? (previous is {FormatVersion:0}?legacyRepair:null);
                if(previous is {FormatVersion:0} && payload is null)
                    throw new UserNoticeException("This attachment needs to be replaced with the corrected VFX build before it can be removed safely.");
                if(payload is not null)
                {
                    var aliases=payload.Custom.Keys.ToDictionary(k=>k,k=>"vfx/lalalabs/lib_"+Guid.NewGuid().ToString("N")+Path.GetExtension(k).ToLowerInvariant(),StringComparer.OrdinalIgnoreCase);
                    foreach(var (resource,bytes) in payload.Custom)
                    {
                        token.ThrowIfCancellationRequested();var extension=Path.GetExtension(resource).ToLowerInvariant();
                        // AVFX stores variable-length paths; model/material formats
                        // do not. Refuse imports that would need binary guessing.
                        if(extension!=".avfx" && VfxLibraryStore.References(bytes).Any(aliases.ContainsKey))
                            throw new UserNoticeException("This effect has custom model or material links that cannot be copied safely yet.");
                        var content=extension==".avfx"?VfxEffectAdapter.RemapPaths(VfxEffectAdapter.StripAudio(bytes),aliases):bytes;
                        files[aliases[resource]]=result.Writer.PrepareVfxLibraryAsset(content,extension);
                    }
                    var clean=VfxEffectAdapter.RemapPaths(VfxEffectAdapter.StripAudio(payload.Main),aliases);
                    if(payload.Entry.Included)clean=VfxEffectAdapter.RemapAttachments(clean);
                    // A portable clean source travels with exports too. It
                    // prevents a re-import from inheriting this dance's deadline.
                    files[CleanSourcePath(path)]=result.Writer.PrepareVfxAsset(clean);
                    var main=VfxEffectAdapter.Prepare(clean,maxFrames,remapAttachments:false);
                    files[path]=result.Writer.PrepareVfxAsset(main);
                    if(previous is {FormatVersion:0})
                    {
                        // The game can preload effects even from disabled cues.
                        // Keep legacy aliases valid after disabling their tracks,
                        // instead of leaving malformed files reachable in the PAP.
                        foreach(var old in previous.PreviousPaths.Append(previous.Path).Distinct())files[old]=files[path]!.DeepClone();
                    }
                }
                animation.AddedVfx=state;
                result.Writer.PrepareAssets(option,animation,review.History.Single(h=>h.OptionId==option.Id),replacements,effect is null?"RemoveAddedVfx":"AttachVfx",preserveBody:true);
                if(animation.SafetyBlocked || animation.BlockReason is not null)throw new UserNoticeException("The VFX attachment did not pass validation. Nothing was applied.");
                ManualLipConversion.RebaseFilteredBody(result,option,animation,token,facialChange:false);
                animation.Feedback=AnimationFeedback.NotTested;animation.Status=effect is null?"Added VFX removed":"VFX ready to test";animation.VfxDetectionSource=null;
            }
            VfxConversion.Detect(result,token);return result;
        }
        catch{result.Writer.Dispose();throw;}
    }

    internal static VfxImportSource[] Sources(Review review)=>review.Rows
        .SelectMany(r=>(r.Animation.VfxEffects??[]).Where(p=>p.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))
            .Select(p=>new VfxImportSource(r.Option.Id,p,Path.GetFileNameWithoutExtension(p)+" · "+r.Option.Label)))
        .DistinctBy(r=>(r.Option,r.Path)).ToArray();

    internal static VfxLibraryEntry Import(Review review,VfxImportSource source,VfxLibraryStore store,string name,string icon,string category,
        Func<string,byte[]?> native,CancellationToken token)
    {
        var option=review.Session.Options.Single(o=>o.Id==source.Option);
        if(review.Rows.Any(r=>r.Animation.AddedVfx is {FormatVersion:0} old && (old.Path==source.Path||old.PreviousPaths.Contains(source.Path))))
            throw new UserNoticeException("Replace this earlier VFX attachment with the corrected build before saving it to your library.");
        void VerifyDocuments()
        {
            if(!PlaybackRedirects.DocumentsMatch(review.Session.Directory,review.Session.Documents.ToDictionary(d=>d.Path,d=>d.DiskHash,StringComparer.OrdinalIgnoreCase),token))
                throw new UserNoticeException("The mod settings changed. Reopen the mod before saving this effect.");
        }
        VerifyDocuments();
        var files=ModScanner.Files(review.Session,option);var node=ModScanner.OptionNode(review.Session,option);
        using var reader=new AutomaticConversion(review.Session,token);
        var all=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        IEnumerable<KeyValuePair<string,JsonNode?>> Redirects(JsonNode? root,string type)
        {
            if(root is JsonObject obj)
            {
                if(obj[type] is JsonObject values)foreach(var pair in values)yield return pair;
                foreach(var (key,child) in obj)if(key!=type)foreach(var pair in Redirects(child,type))yield return pair;
            }
            else if(root is JsonArray array)foreach(var child in array)foreach(var pair in Redirects(child,type))yield return pair;
        }
        string? Unique(string path,string type)
        {
            var local=node[type]?[path]?.GetValue<string>();if(local is not null)return local;
            var matches=review.Session.Documents.SelectMany(d=>Redirects(d.Root,type)).Where(p=>p.Key.Equals(path,StringComparison.OrdinalIgnoreCase))
                .Select(p=>p.Value!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(matches.Length>1)throw new UserNoticeException("This effect uses different files in several options. Save it from an option with an unambiguous effect first.");
            return matches.SingleOrDefault();
        }
        byte[] Resolve(string path,HashSet<string>? trail=null)
        {
            token.ThrowIfCancellationRequested();trail??=new(StringComparer.OrdinalIgnoreCase);
            if(trail.Count>16 || !trail.Add(path))throw new IOException("Cyclic VFX resource redirects.");
            if(all.TryGetValue(path,out var existing))return existing;
            if(Unique(path,"Files") is {} relative)
            {
                var data=reader.ReadPreparedAsset(relative);if((total+=data.Length)>128L*1024*1024)throw new UserNoticeException("This effect is too large to import.");
                if(path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))data=VfxEffectAdapter.StripAudio(data);
                all[path]=data;return data;
            }
            if(Unique(path,"FileSwaps") is {} swap){var data=Resolve(swap,trail);all[path]=data;return data;}
            var nativeBytes=native(path)??throw new UserNoticeException("A required effect file is unavailable: "+path);
            if(nativeBytes.Length>32*1024*1024 || (total+=nativeBytes.Length)>128L*1024*1024)throw new UserNoticeException("This effect's resources exceed the library size limit.");
            if(path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))all[path]=nativeBytes=VfxEffectAdapter.StripAudio(nativeBytes);
            return nativeBytes;
        }
        var cleanPath=source.Path.StartsWith("vfx/lalalabs/attach_",StringComparison.Ordinal) && files[CleanSourcePath(source.Path)] is not null
            ? CleanSourcePath(source.Path) : source.Path;
        var main=Resolve(cleanPath);var queue=new Queue<byte[]>();queue.Enqueue(main);
        while(queue.TryDequeue(out var bytes))foreach(var path in VfxLibraryStore.References(bytes))
        {
            if(!visited.Add(path))continue;if(visited.Count>2048)throw new UserNoticeException("This effect has too many linked files.");
            var asset=Resolve(path);if(path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))queue.Enqueue(asset);
        }
        // Also verifies that the lifecycle can be safely attached before saving.
        _=VfxEffectAdapter.Prepare(main,18000,remapAttachments:false);
        reader.VerifyReadSources();VerifyDocuments();
        return store.SaveImport(name,icon,category,main,all);
    }
}
