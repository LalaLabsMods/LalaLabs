using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class SupportDiagnostics
{
    internal static string ResourceRoutePathHash(string path) => ModScanner.Hash(System.Text.Encoding.UTF8.GetBytes(path.Replace('\\','/').ToLowerInvariant()));
    internal static void AddResourceRouteEvidence(JsonObject character,ModSession session,int optionId,CancellationToken token=default)
    {
        var snapshots=new[]{character}.Concat((character["TestPlaybackHistory"] as JsonArray ?? []).OfType<JsonObject>()).ToArray();
        var resources=snapshots.SelectMany(s=>(s["RuntimePlayback"]?["Partials"] as JsonArray ?? []).OfType<JsonObject>())
            .SelectMany(p=>(p["Controls"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(c=>c["PapResource"] as JsonObject).OfType<JsonObject>().ToArray();
        var wanted=resources.Select(r=>r["PathHash"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var routes=new Dictionary<string,List<(int Option,string GamePath)>>(StringComparer.Ordinal);
        var visited=0;var truncated=false;
        var root=Path.GetFullPath(session.Directory);
        var prefix=root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        foreach(var option in session.Options)
        {
            foreach(var pair in ModScanner.Files(session,option))
            {
                token.ThrowIfCancellationRequested();
                if(++visited>100000){truncated=true;break;}
                if(!ModScanner.Pap(pair.Key) || pair.Value is not JsonValue value || !value.TryGetValue<string>(out var relative))continue;
                string full;
                try{full=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));}
                catch(Exception ex)when(ex is ArgumentException or NotSupportedException){continue;}
                if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                var hash=ResourceRoutePathHash(full);
                if(!wanted.Contains(hash))continue;
                if(!routes.TryGetValue(hash,out var list))routes[hash]=list=[];
                if(list.Count<256)list.Add((option.Id,ModScanner.Normalize(pair.Key)));
            }
            if(truncated)break;
        }
        foreach(var snapshot in snapshots)
        {
            var expected=(snapshot["PenumbraResolvedTargets"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
            foreach(var control in (snapshot["RuntimePlayback"]?["Partials"] as JsonArray ?? []).OfType<JsonObject>()
                .SelectMany(p=>(p["Controls"] as JsonArray ?? []).OfType<JsonObject>()))
            {
                if(control["PapResource"] is not JsonObject resource)continue;
                var hash=resource["PathHash"]?.GetValue<string>();
                var matching=hash is not null && routes.TryGetValue(hash,out var list)?list:[];
                var evidence=new JsonObject
                {
                    ["RedirectAliases"]=new JsonArray(matching.Distinct().Select(r=>(JsonNode)new JsonObject
                    { ["OptionId"]=r.Option,["SelectedOption"]=r.Option==optionId,["GamePath"]=r.GamePath,
                        ["SelectedTestTarget"]=expected.Any(e=>e["GamePath"]?.GetValue<string>()==r.GamePath) }).ToArray()),
                    ["MatchesSelectedResolvedPath"]=hash is not null && expected.Any(e=>e["ResolvedPathHash"]?.GetValue<string>()==hash),
                    ["ScanTruncated"]=truncated,
                    ["Evidence"]="Loaded resource path hash compared with in-memory mod redirect mappings. No local files read. Aliases identify possible request paths, not proof of which alias the game requested.",
                };
                control["ResourceRouteEvidence"]=evidence;
            }
        }
    }
}
