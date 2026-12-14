using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class OptionDuplication
{
    internal const string LipDuplicateReason="Duplicate the main animation instead to keep its lip sync connected.";
    internal static string? Unavailable(Review review,ReviewTest test)
        =>test.Animations.Any(a=>a.IsLipSync)?LipDuplicateReason:Unavailable(review,test.Option);
    internal static (bool Attached,string? CopyReason) LipSyncScope(Review review,ReviewTest test,bool fullOption)
    {
        var bodies=fullOption?test.Option.Animations.Where(a=>!a.IsLipSync):test.Versions.Where(a=>!a.IsLipSync);
        var targets=bodies.SelectMany(a=>a.TargetKeys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var linked=review.Rows.Where(r=>r.Animation.IsLipSync&&r.Animation.LipSyncBodyTargets?.Any(targets.Contains)==true
            &&ModOptionConditions.CanCombine(review.Session,test.Option,r.Option)).ToArray();
        var local=linked.Where(r=>r.Option.Id==test.Option.Id).Select(r=>r.Animation).ToArray();
        // Several option values can replace the same dance. Their alternative
        // facial rows are not extra providers for the selected value's own lips.
        linked=linked.Where(r=>r.Option.Id==test.Option.Id||!local.Any(a=>
            (a.Gender==r.Animation.Gender||a.Gender==LalafellGender.Shared||r.Animation.Gender==LalafellGender.Shared)
            &&r.Animation.LipSyncBodyTargets!.Where(targets.Contains).All(k=>a.LipSyncBodyTargets!.Contains(k,StringComparer.OrdinalIgnoreCase)))).ToArray();
        return(linked.Length>0,linked.Any(r=>r.Option.Id!=test.Option.Id)
            ?"This lip sync is supplied by another option. The duplicate will keep using it; an independent lip-sync copy is not available for this arrangement yet.":null);
    }
    private static JsonObject Group(Review review, TestOption option)
    {
        if (option.NodePath.Length < 2 || option.NodePath[^2] != "Options")
            throw new UserNoticeException("Duplicate requires a Single or Multi option group. Move always-active content into an option group in Penumbra first.");
        JsonNode node = review.Session.Documents[option.Document].Root;
        foreach(var part in option.NodePath[..^2]) node = node is JsonArray array ? array[int.Parse(part)]! : node[part]!;
        if (node is not JsonObject group || group["Type"]?.ToString() is not ("Single" or "Multi") || group["Options"] is not JsonArray)
            throw new UserNoticeException("This Penumbra group uses special combination rules. Duplicate its options in Penumbra instead.");
        return group;
    }

    internal static string? Unavailable(Review review, TestOption option)
    {
        try
        {
            var group = Group(review, option);
            return group["Type"]?.ToString() == "Multi" && ((JsonArray)group["Options"]!).Count >= 32
                ? "This Multi group has reached Penumbra's limit of 32 values." : null;
        }
        catch(UserNoticeException ex) { return ex.Message; }
    }

    internal static string? NameIssue(Review review, TestOption option, string name)
    {
        name=name.Trim();
        if(name.Length is <1 or >120 || name.Any(char.IsControl)) return "Enter a name of 1–120 characters without line breaks.";
        return ((JsonArray)Group(review,option)["Options"]!).OfType<JsonObject>()
            .Any(node=>string.Equals(node["Name"]?.ToString(),name,StringComparison.OrdinalIgnoreCase))
            ? "An option with this name already exists in this group." : null;
    }

    internal static string SuggestName(Review review,TestOption option)
    {
        var source=ModScanner.OptionNode(review.Session,option)["Name"]?.ToString()??"Animation";
        source=new string(source.Where(c=>!char.IsControl(c)).ToArray()).Trim();
        if(source.Length==0)source="Animation";
        source=source.Length>95?source[..95]:source;
        var name=source+" — Copy";
        for(var n=2;NameIssue(review,option,name) is not null;n++) name=$"{source} — Copy {n}";
        return name;
    }

    internal static Conversion Create(Review current, ReviewTest test, string name, bool fullOption,
        IReadOnlyDictionary<string,string>? originals, CancellationToken token,bool duplicateLipSync=true)
    {
        token.ThrowIfCancellationRequested();
        if(Unavailable(current,test) is {} unavailable) throw new UserNoticeException(unavailable);
        if(duplicateLipSync&&LipSyncScope(current,test,fullOption).CopyReason is {} lipReason)throw new UserNoticeException(lipReason);
        if(NameIssue(current,test.Option,name) is {} issue) throw new UserNoticeException(issue);
        if(!PlaybackRedirects.DocumentsMatch(current.Session.Directory,current.Session.Documents
            .ToDictionary(d=>d.Path,d=>d.DiskHash,StringComparer.OrdinalIgnoreCase),token))
            throw new UserNoticeException("The mod changed. Reopen it before creating a duplicate.");
        var review=ExpressStore.Copy(current);
        var source=review.Session.Options.Single(o=>o.Id==test.Option.Id);
        var group=Group(review,source);
        var values=(JsonArray)group["Options"]!;
        var node=(JsonObject)ModScanner.OptionNode(review.Session,source).DeepClone();
        var option=ExpressStore.Copy(source);
        var ids=test.Versions.Select(a=>a.Id).ToHashSet();
        // Include linked lip tracks/body clips within the value. Other groups
        // keep their original settings and continue to supply their own assets.
        var targets=test.Versions.SelectMany(a=>a.TargetKeys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var a in source.Animations)
            if(a.IsLipSync && a.LipSyncBodyTargets?.Any(targets.Contains)==true) ids.Add(a.Id);
        foreach(var a in test.Versions.Where(a=>a.IsLipSync))
            foreach(var body in source.Animations.Where(b=>b.TargetKeys.Any(key=>a.LipSyncBodyTargets?.Contains(key,StringComparer.OrdinalIgnoreCase)==true))) ids.Add(body.Id);
        var faceDependencies=source.Animations.Where(a=>ids.Contains(a.Id)).SelectMany(a=>a.ValidatedFacialCues)
            .SelectMany(cue=>cue.Resources).Select(resource=>ModScanner.Normalize(resource.GamePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var customLibraries=source.Animations.Where(a=>ids.Contains(a.Id)).Select(a=>a.AttachedCustomExpression?.Library).OfType<string>().ToArray();
        faceDependencies.UnionWith(ModScanner.Files(review.Session,source).Select(p=>p.Key)
            .Where(key=>customLibraries.Any(library=>key.EndsWith("/"+library+".pap",StringComparison.OrdinalIgnoreCase))));
        foreach(var a in source.Animations)
            if(a.TargetKeys.Concat(a.Candidates.SelectMany(c=>c.SourceKeys)).Any(key=>faceDependencies.Contains(ModScanner.Normalize(key))))ids.Add(a.Id);
        if(!fullOption) option.Animations.RemoveAll(a=>!ids.Contains(a.Id));
        var keys=option.Animations.SelectMany(a=>a.TargetKeys.Concat(a.Candidates.SelectMany(c=>c.SourceKeys)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        keys.UnionWith(faceDependencies);
        bool Keep(string key)=>fullOption || !ModScanner.Pap(key) || keys.Contains(key);
        foreach(var field in new[]{"Files","FileSwaps"})
            if(node[field] is JsonObject redirects)
                foreach(var key in redirects.Select(p=>p.Key).Where(k=>!Keep(k)).ToArray()) redirects.Remove(key);
        var files=(JsonObject)node["Files"]!;
        var sharedLipKeys=duplicateLipSync?new HashSet<string>(StringComparer.OrdinalIgnoreCase):option.Animations.Where(a=>a.IsLipSync)
            .SelectMany(a=>a.TargetKeys.Concat(a.Candidates.SelectMany(c=>c.SourceKeys)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baseline=(originals??ModScanner.Files(current.Session,test.Option).ToDictionary(p=>p.Key,p=>p.Value!.GetValue<string>()))
            .Where(p=>Keep(p.Key)).ToDictionary(p=>p.Key,p=>p.Value,StringComparer.OrdinalIgnoreCase);
        var writer=new AutomaticConversion(review.Session,token);
        try
        {
            PlaybackRedirects.VerifyAnimations(current.Session,test.Option,
                test.Option.Animations.Where(a=>fullOption || ids.Contains(a.Id)).Where(ReviewTest.HasPlaybackMapping),new(StringComparer.OrdinalIgnoreCase),token);
            var scope=Guid.NewGuid();
            var copies=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            string Copy(string path)
            {
                var normalized=path.Replace('\\','/');
                if(!copies.TryGetValue(normalized,out var copied)) copies[normalized]=copied=writer.CopyOptionAsset(path,scope);
                return copied;
            }
            // Copy before rewriting so aliases still refer to the same private
            // resource inside this value, never to the source value's files.
            foreach(var pair in files.ToArray())
            {
                if(sharedLipKeys.Contains(pair.Key))_=writer.ReadPreparedAsset(pair.Value!.GetValue<string>());
                else files[pair.Key]=Copy(pair.Value!.GetValue<string>());
            }
            foreach(var a in option.Animations)
            {
                if(!duplicateLipSync&&a.IsLipSync)continue;
                foreach(var c in a.Candidates)
                    if(c.SourceFiles is not null) foreach(var key in c.SourceFiles.Keys.ToArray()) c.SourceFiles[key]=Copy(c.SourceFiles[key]);
                if(a.FaceSources is not null) a.FaceSources=a.FaceSources.Select(s=>s with{LocalPath=Copy(s.LocalPath)}).ToList();
                if(a.ExpressionBasePaths is not null) foreach(var key in a.ExpressionBasePaths.Keys.ToArray()) a.ExpressionBasePaths[key]=Copy(a.ExpressionBasePaths[key]);
                if(a.DisabledLalafell is {} disabled) foreach(var key in disabled.Redirects.Keys.ToArray()) disabled.Redirects[key]=Copy(disabled.Redirects[key]);
                if(a.BoneFilter is {} filter)
                {
                    foreach(var key in filter.Baselines.Keys.ToArray())
                    {
                        var baselineSource=filter.Baselines[key];
                        if(ModScanner.Hash(writer.ReadPreparedAsset(baselineSource.Path))!=baselineSource.Hash)
                            throw new UserNoticeException("A bone-filter baseline changed. Reopen the mod before duplicating it.");
                        filter.Baselines[key]=baselineSource with{Path=Copy(baselineSource.Path)};
                    }
                    foreach(var key in filter.Outputs.Keys.ToArray()) filter.Outputs[key]=Copy(filter.Outputs[key]);
                }
                a.VfxDetectionSource=null;
            }
            foreach(var key in baseline.Keys.ToArray())if(!sharedLipKeys.Contains(key))baseline[key]=Copy(baseline[key]);
            option.Id=review.Session.Options.Select(o=>o.Id).DefaultIfEmpty().Max()+1;
            option.NodePath=[..source.NodePath[..^1],values.Count.ToString()];
            option.Label=$"{group["Name"]} / {name.Trim()}";
            option.GeneratedKeys=option.Animations.SelectMany(a=>a.GeneratedKeys).Distinct().ToList();
            node["Name"]=name.Trim();
            node["Id"]=Guid.NewGuid().ToString();
            values.Add(node);
            review.Session.Options.Add(option);
            review.DuplicateOriginalRedirects[option.Id]=baseline;
            var history=ExpressStore.Copy(current.History.Single(h=>h.OptionId==source.Id));
            history.OptionId=option.Id;
            var retained=option.Animations.Select(a=>a.Id).ToHashSet();
            history.Animations.RemoveAll(a=>!retained.Contains(a.AnimationId));
            foreach(var attempt in history.Attempts) attempt.Sources.RemoveAll(a=>!retained.Contains(a.AnimationId));
            history.Attempts.RemoveAll(a=>a.Sources.Count==0);
            review.History.Add(history);
            review.SafetyBlockedCount=review.Rows.Where(r=>r.Animation.SafetyBlocked)
                .Select(r=>(r.Option.Id,Key:string.Join('|',r.Animation.TargetKeys.Select(ModScanner.LalaKey).Order(StringComparer.Ordinal))))
                .Distinct().Count();
            return new(review,writer);
        }
        catch { writer.Dispose();throw; }
    }
}
