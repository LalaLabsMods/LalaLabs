using System.Text.Json;
using System.Text.Json.Nodes;
using System.Numerics;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class LivePoseSkeletonMapping
{
    private sealed record Route(string RigIdentity, Dictionary<string,string> Bones);
    private readonly Dictionary<string,Route> routes = new(StringComparer.Ordinal);
    internal readonly HashSet<string> Allowed = new(StringComparer.Ordinal);
    internal readonly HashSet<string> RenderedNames = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string,YasMotionTransfer.FaceRig> sources = new Dictionary<string,YasMotionTransfer.FaceRig>();
    private string contentIdentity = "";
    internal static string Identity(YasMotionTransfer.FaceRig rig) => ModScanner.Hash(JsonSerializer.SerializeToUtf8Bytes(new { rig.Names, rig.Parents, rig.Rest }));

    internal static LivePoseSkeletonMapping Build(JsonObject snapshot, IReadOnlyDictionary<string,YasMotionTransfer.FaceRig> clips)
    {
        var result = new LivePoseSkeletonMapping();
        result.sources = new Dictionary<string,YasMotionTransfer.FaceRig>(clips);
        var rigs = snapshot["Rigs"]?.AsArray().OfType<JsonObject>().ToDictionary(r=>r["Id"]!.GetValue<int>())
            ?? throw new UserNoticeException("The loaded body skeleton could not be read.");
        if (snapshot["BodyRigId"]?.GetValue<int>() is not {} bodyId || !rigs.TryGetValue(bodyId,out var body))
            throw new UserNoticeException("The loaded main body skeleton is unavailable.");
        string[] Names(JsonObject r)=>r["Names"]!.Deserialize<string[]>()!;
        int[] Parents(JsonObject r)=>r["Parents"]!.Deserialize<int[]>()!;
        float[][] Rest(JsonObject r)=>r["ReferenceTransforms"]!.Deserialize<float[][]>()!;
        var names=Names(body);var parents=Parents(body);var rest=Rest(body);
        result.RenderedNames.UnionWith(names);
        if(names.Length is <1 or >1024 || names.Distinct(StringComparer.Ordinal).Count()!=names.Length
            || parents.Length!=names.Length || rest.Length!=names.Length || rest.Any(p=>p.Length!=12||p.Any(v=>!float.IsFinite(v)))
            || parents.Where((p,i)=>p < -1 || p>=i).Any()) throw new UserNoticeException("The loaded body skeleton is ambiguous or invalid.");
        bool Rotation(float[] a,float[] b)
        {
            var qa=new Quaternion(a[4],a[5],a[6],a[7]);var qb=new Quaternion(b[4],b[5],b[6],b[7]);
            return qa.LengthSquared()>.0001f && qb.LengthSquared()>.0001f
                && Math.Abs(Quaternion.Dot(Quaternion.Normalize(qa),Quaternion.Normalize(qb)))>.99999f;
        }
        foreach(var(hash,source)in clips)
        {
            var candidates=new Dictionary<int,HashSet<int>>();
            var named=new HashSet<int>();
            void Add(int target,int origin)
            {if(target<0||target>=names.Length||origin<0||origin>=source.Names.Length)return;if(!candidates.TryGetValue(target,out var set))candidates[target]=set=[];set.Add(origin);}
            // Preserve the established body-bone path: a uniquely named bone
            // exists in both the loaded main body and the PAP's verified rig.
            // Normal retargeting changes rest axes/hierarchy between races; those
            // differences must not exclude previously supported named bones.
            // Native-mapper proof below is for additional, differently named bones.
            for(var t=0;t<names.Length;t++)
            {
                var s=Array.IndexOf(source.Names,names[t]);if(s<0)continue;
                if(Array.LastIndexOf(source.Names,names[t])==s){Add(t,s);named.Add(t);}
            }
            foreach(var mapper in (snapshot["Mappers"] as JsonArray??[]).OfType<JsonObject>())
            {
                if(mapper["TargetRigId"]?.GetValue<int>()!=bodyId || mapper["SourceRigId"]?.GetValue<int>() is not {} id
                    || !rigs.TryGetValue(id,out var from) || !Names(from).SequenceEqual(source.Names)
                    || !Parents(from).SequenceEqual(source.Parents))continue;
                var fromRest=Rest(from);
                if(fromRest.Length!=source.Rest.Length||fromRest.Where((p,i)=>p.Length!=12||p.Where((v,c)=>!float.IsFinite(v)
                    || c is not (3 or 11) && Math.Abs(v-source.Rest[i][c])>.001f).Any()).Any())continue;
                var mappings=mapper["Mappings"] as JsonObject;
                if(mappings is null || (mappings["Chains"] as JsonArray??[]).Count!=0)continue;
                var entries=(mappings["Simple"] as JsonArray??[]).OfType<JsonObject>().ToArray();
                // Capture stores native indices as Int16 JsonValues; saved JSON
                // may instead contain Int32/JsonElement values. Deserialize the
                // integer value rather than requiring one exact backing type.
                var pairs=entries.Select(e=>(S:e["SourceBone"]!.Deserialize<int>(),T:e["TargetBone"]!.Deserialize<int>(),Pose:e["Transform"]!.Deserialize<float[]>()!)).ToArray();
                if(pairs.Any(p=>p.S<0||p.S>=source.Names.Length||p.T<0||p.T>=names.Length||p.Pose.Length!=12||p.Pose.Any(v=>!float.IsFinite(v)))
                    || pairs.Select(p=>p.S).Distinct().Count()!=pairs.Length || pairs.Select(p=>p.T).Distinct().Count()!=pairs.Length)continue;
                var verified=new HashSet<int>();
                foreach(var p in pairs.OrderBy(p=>p.T))
                {
                    var sp=source.Parents[p.S];var tp=parents[p.T];
                    if(!Rotation(p.Pose,[0,0,0,0,0,0,0,1,1,1,1,0])||!Rotation(rest[p.T],source.Rest[p.S])
                        || p.Pose.Skip(8).Take(3).Any(v=>Math.Abs(v-1)>.0001f)
                        || (sp<0||tp<0 ? sp!=tp : !verified.Contains(tp)||!pairs.Any(q=>q.S==sp&&q.T==tp)))continue;
                    verified.Add(p.T);
                    if(!named.Contains(p.T))Add(p.T,p.S);
                }
            }
            var mapped=candidates.Where(p=>p.Value.Count==1&&!LivePoseCapture.IsFace(names[p.Key]))
                .ToDictionary(p=>names[p.Key],p=>source.Names[p.Value.Single()],StringComparer.Ordinal);
            result.routes[hash]=new(Identity(source),mapped);result.Allowed.UnionWith(mapped.Keys);
        }
        if(result.Allowed.Count==0)throw new UserNoticeException("No main-body bones have a verified rotation mapping to this animation's skeleton.");
        result.contentIdentity = ModScanner.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Names=names, Parents=parents,
            Rest=rest.Select(p=>p.Where((_,c)=>c is not (3 or 11)).Select(v=>Math.Round((double)v,5)).ToArray()).ToArray(),
            Routes=result.routes.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new
            { Clip=p.Key,p.Value.RigIdentity,Bones=p.Value.Bones.OrderBy(b=>b.Key,StringComparer.Ordinal).ToArray() }).ToArray()
        }));
        return result;
    }

    internal bool MatchesLoadedSkeleton(JsonObject snapshot)
    {
        try { return Build(snapshot,sources).contentIdentity == contentIdentity; }
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or ArgumentException or JsonException){return false;}
    }

    internal Dictionary<string,T> Translate<T>(string hash,YasMotionTransfer.FaceRig rig,
        IReadOnlyDictionary<string,T> rotations,out string[] found)
    {
        if(!routes.TryGetValue(hash,out var route)||route.RigIdentity!=Identity(rig))
            throw new UserNoticeException("The animation skeleton changed. Reopen LivePose adjustments.");
        found=rotations.Keys.Where(route.Bones.ContainsKey).ToArray();
        if(found.Select(n=>route.Bones[n]).Distinct(StringComparer.Ordinal).Count()!=found.Length)
            throw new UserNoticeException("Multiple rendered bones map to the same animation bone. Capture them separately.");
        return found.ToDictionary(n=>route.Bones[n],n=>rotations[n],StringComparer.Ordinal);
    }
}
