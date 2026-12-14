using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

// Three-way JSON recovery: only values still owned by our applied snapshot may
// be reverted. Names, unrelated values and user-added options are preserved.
internal static class BackupMerge
{
    internal sealed record Change(string Id, string Label, bool Available, string? Reason, bool Restored);
    internal sealed record Result(JsonObject Root, Change[] Changes);
    internal sealed class MatchCache
    {
        private readonly Dictionary<JsonNode,string> canonical=new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<JsonNode,HashSet<string>> keys=new(ReferenceEqualityComparer.Instance);
        internal string Canon(JsonNode? node)
        {
            if(node is null)return "null";
            if(!canonical.TryGetValue(node,out var result))canonical[node]=result=Canonical(node);
            return result;
        }
        internal HashSet<string> KeysFor(JsonNode? node)
        {
            if(node is null)return [];
            if(!keys.TryGetValue(node,out var result))keys[node]=result=Keys(node).ToHashSet(StringComparer.Ordinal);
            return result;
        }
    }
    internal static string Canonical(JsonNode? node, string field = "")
    {
        // Penumbra rewrites redirect separators/casing when saving settings.
        // Normalize only path maps, never arbitrary strings or option values.
        if(node is JsonObject paths&&field is "Files" or "FileSwaps")
            return "{"+string.Join(',',paths.OrderBy(p=>ModScanner.Normalize(p.Key),StringComparer.Ordinal)
                .Select(p=>System.Text.Json.JsonSerializer.Serialize(ModScanner.Normalize(p.Key))+":"+
                    (p.Value is JsonValue v&&v.TryGetValue<string>(out var path)
                        ?System.Text.Json.JsonSerializer.Serialize(ModScanner.Normalize(path)):Canonical(p.Value))))+"}";
        if (node is JsonObject obj)
            return "{" + string.Join(',', obj.Where(p => p.Key is not ("Name" or "Description" or "Author" or "Version" or "Website" or "Image" or "LastWrite"))
                .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => System.Text.Json.JsonSerializer.Serialize(p.Key) + ":" + Canonical(p.Value, p.Key))) + "}";
        if (node is JsonArray array)
        {
            var parts = array.Select(n => Canonical(n)).ToArray();
            if (field is "Options" or "Groups" or "DataContainers") Array.Sort(parts, StringComparer.Ordinal);
            return "[" + string.Join(',', parts) + "]";
        }
        return node?.ToJsonString() ?? "null";
    }

    private static bool SameValue(JsonNode? a,JsonNode? b,string id) =>
        JsonNode.DeepEquals(a,b)||((id.Contains("/Files/",StringComparison.Ordinal)||id.Contains("/FileSwaps/",StringComparison.Ordinal))
            &&a is JsonValue av&&b is JsonValue bv&&av.TryGetValue<string>(out var ap)&&bv.TryGetValue<string>(out var bp)
            &&ModScanner.Normalize(ap)==ModScanner.Normalize(bp));

    internal static JsonNode? At(JsonNode? node, IEnumerable<string> path)
    {
        foreach (var part in path)
            node = node is JsonObject obj ? obj[part] : node is JsonArray arr && int.TryParse(part, out var i) && i >= 0 && i < arr.Count ? arr[i] : null;
        return node;
    }

    // First prefer exact content; labels are hints only and never sufficient
    // without structural evidence. Identical options remain ambiguous.
    internal static int Match(JsonArray array, JsonNode? expected, JsonNode? original = null, bool trustedLabels = false,MatchCache? cache=null)
    {
        cache??=new();
        var expectedCanonical=cache.Canon(expected);
        var exact = Enumerable.Range(0,array.Count).Where(i => cache.Canon(array[i]) == expectedCanonical).ToArray();
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1) return -1;
        var expectedKeys = cache.KeysFor(expected).Concat(cache.KeysFor(original)).Distinct(StringComparer.Ordinal).ToArray();
        if (expectedKeys.Length == 0) return -1;
        var scored = Enumerable.Range(0,array.Count).Select(i =>
        {
            var keys = cache.KeysFor(array[i]);
            var overlap = expectedKeys.Count(keys.Contains);
            var sameName = trustedLabels && array[i] is JsonObject a && expected is JsonObject b && a["Name"] is not null && a["Name"]!.ToString() == b["Name"]?.ToString();
            return (Index:i, Score:overlap == 0 ? 0 : overlap * 4 + (sameName ? 1 : 0));
        }).OrderByDescending(p => p.Score).ToArray();
        return scored.Length > 0 && scored[0].Score > 0 && (scored.Length == 1 || scored[0].Score > scored[1].Score) ? scored[0].Index : -1;
    }
    private static IEnumerable<string> Keys(JsonNode? node)
    {
        if (node is JsonObject obj)
            foreach (var (key,value) in obj)
                if (key is "Files" or "FileSwaps" && value is JsonObject files)
                    foreach (var p in files) yield return key + ":" + ModScanner.Normalize(p.Key);
                else foreach (var k in Keys(value)) yield return k;
        else if (node is JsonArray arr) foreach (var item in arr) foreach(var k in Keys(item)) yield return k;
    }

    internal static Result Plan(JsonObject original, JsonObject applied, JsonObject current, string document,
        IReadOnlySet<string>? selected = null, Func<JsonNode?,JsonNode?,string,string?>? assetConflict = null,
        IReadOnlyDictionary<string,string>? originalToApplied = null)
    {
        var output = (JsonObject)current.DeepClone();
        var changes = new List<Change>();
        var cache=new MatchCache();
        void Visit(JsonNode? before, JsonNode? after, JsonNode? now, string id, string oldId, string label, Action<JsonNode?> replace)
        {
            if (JsonNode.DeepEquals(before,after)) return;
            if (before is JsonObject bo && after is JsonObject ao && now is JsonObject co)
            {
                if(new[]{"Options","Groups","DataContainers"}.Any(key=>
                    (bo[key] is JsonArray oldArray?oldArray.Count:0)!=(ao[key] is JsonArray newArray?newArray.Count:0)))
                {
                    changes.Add(new(id,label,false,"This backup changes option structure. Automatic partial recovery cannot safely restore its selection rules; use the original mod or a full PMP backup.",false));
                    return;
                }
                foreach (var key in bo.Select(p=>p.Key).Union(ao.Select(p=>p.Key)).ToArray())
                {
                    // These belong to the user's mod presentation, even if a
                    // later conversion snapshot captured a renamed label.
                    if(key is "Name" or "Description" or "Author" or "Version" or "Website" or "Image" or "LastWrite")continue;
                    // Missing and explicit JSON null are distinct properties.
                    var hasBefore=bo.ContainsKey(key);var hasAfter=ao.ContainsKey(key);
                    if(hasBefore==hasAfter && JsonNode.DeepEquals(bo[key],ao[key]))continue;
                    var nextId=id+"/"+key.Replace("~","~0").Replace("/","~1");
                    Visit(bo[key],ao[key],co[key],nextId,oldId+"/"+key.Replace("~","~0").Replace("/","~1"),label+" / "+key,value=>
                    {if(!hasBefore)co.Remove(key);else co[key]=value?.DeepClone();});
                }
                return;
            }
            if (before is JsonArray ba && after is JsonArray aa && now is JsonArray ca
                && (id.EndsWith("/Options") || id.EndsWith("/Groups") || id.EndsWith("/DataContainers")))
            {
                if(ba.Count!=aa.Count)
                {changes.Add(new(id,label,false,"The saved option structure changed and needs whole-mod recovery.",false));return;}
                // Resolve against the untouched array first. Two saved options
                // must never claim the same installed option, even if only one
                // was selected for restoration.
                var matches=new List<(int Original,int Applied,int Current)>();
                for(var i=0;i<ba.Count;i++)
                {
                    var origin=oldId+"/"+i;
                    var mapped=originalToApplied?.Where(p=>p.Key==origin||p.Key.StartsWith(origin+"/",StringComparison.Ordinal))
                        .Select(p=>p.Value.StartsWith(id+"/",StringComparison.Ordinal)?p.Value[(id.Length+1)..].Split('/')[0]:"")
                        .Distinct().ToArray()??[];
                    var ai=mapped.Length==1&&int.TryParse(mapped[0],out var mappedIndex)&&mappedIndex>=0&&mappedIndex<aa.Count
                        ?mappedIndex:Match(aa,ba[i],trustedLabels:true,cache:cache);
                    if(ai<0)
                    {changes.Add(new(id+"/old-"+i,label+" / previous option",false,"The original option cannot be identified uniquely.",false));continue;}
                    var ci=Match(ca,aa[ai],ba[i],cache:cache);
                    if(ci<0)
                    {
                        var restoredMatches=Enumerable.Range(0,ca.Count).Where(n=>cache.Canon(ca[n])==cache.Canon(ba[i])).ToArray();
                        if(restoredMatches.Length==1)ci=restoredMatches[0];
                    }
                    matches.Add((i,ai,ci));
                }
                var appliedClaims=matches.GroupBy(m=>m.Applied).ToDictionary(g=>g.Key,g=>g.Count());
                var currentClaims=matches.Where(m=>m.Current>=0).GroupBy(m=>m.Current).ToDictionary(g=>g.Key,g=>g.Count());
                foreach(var (i,ai,ci) in matches)
                {
                    var origin=oldId+"/"+i;
                    var name=(aa[ai] as JsonObject)?["Name"]?.ToString() ?? "Option "+(ai+1);
                    if(appliedClaims[ai]>1||ci>=0&&currentClaims[ci]>1)
                    {changes.Add(new(id+"/"+ai,label+" / "+name,false,"Multiple saved options match this installed option. Your settings will be kept.",false));continue;}
                    if(ci<0)
                    {
                        if(!JsonNode.DeepEquals(ba[i],aa[ai]))changes.Add(new(id+"/"+ai,label+" / "+name,false,"This option was removed or matches multiple options.",false));
                        continue;
                    }
                    var target=ca[ci];
                    Visit(ba[i],aa[ai],target,id+"/"+ai,origin,label+" / "+name,v=>ca[ci]=v?.DeepClone());
                }
                return;
            }
            var restored=SameValue(now,before,id);
            var reason=restored?null:!SameValue(now,after,id)?"Changed outside LalaLabs; your edit will be kept.":assetConflict?.Invoke(before,after,id);
            changes.Add(new(id,label, !restored&&reason is null,reason,restored));
            if(!restored&&reason is null&&selected?.Contains(id)==true)replace(before?.DeepClone());
        }
        Visit(original,applied,output,document,document,document,_=>throw new InvalidDataException("Unsupported root replacement."));
        return new(output,[..changes]);
    }
}
