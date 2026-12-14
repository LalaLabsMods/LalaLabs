using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Runtime;

namespace LalaLabs;

internal sealed partial class DiagnosticCharacter
{
    internal static JsonObject Capture(nint actor, int raceSex, DeferredDiagnostic deferred,int? partialOnly=null,
        bool includeRuntime=true,JsonObject? existing=null,NativeRead? reader=null)
    {
        var result = existing ?? new JsonObject { ["CapturedUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["RenderedRaceSexId"] = raceSex,
            ["RenderedModel"] = $"c{raceSex:D4}", ["Gender"] = raceSex % 200 == 101 ? "Male" : raceSex % 200 == 1 ? "Female" : "Unknown" };
        result["Race"] = ((raceSex / 100 + 1) / 2) switch
        {
            1 => "Hyur Midlander", 2 => "Hyur Highlander", 3 => "Elezen", 4 => "Miqo'te",
            5 => "Roegadyn", 6 => "Lalafell", 7 => "Au Ra", 8 => "Hrothgar", 9 => "Viera", _ => "Unknown",
        };
        var partials = result["Skeletons"] as JsonArray;
        if(partials is null)result["Skeletons"]=partials=new JsonArray();
        try
        {
            var r = reader ?? new NativeRead();
            result["ClientStructsVersion"] = r.Version;
            var draw = r.Pointer(actor, "GameObject", "DrawObject");
            var skeleton = r.Pointer(draw, "CharacterBase", "Skeleton");
            var count = r.UShort(r.Field(skeleton, "Skeleton", "PartialSkeletonCount"));
            if (count is < 1 or > 16) throw new InvalidDataException("Unsupported partial-skeleton count.");
            var array = r.Pointer(skeleton, "Skeleton", "PartialSkeletons");
            for (var index = 0; index < count; index++)
            {
                if(partialOnly is {} selected && selected!=index)continue;
                if(r.BudgetExhausted)break;
                var partial = new JsonObject { ["Partial"] = index };
                partials.Add(partial);
                try
                {
                    var address = array + index * r.Size("PartialSkeleton");
                    var handle = r.Pointer(address, "PartialSkeleton", "SkeletonResourceHandle");
                    if (handle == 0)
                    {
                        partial["Status"] = "Unused slot: no skeleton resource";
                        continue;
                    }
                    var rig = r.Pointer(handle, "SkeletonResourceHandle", "HavokSkeleton");
                    var parents = r.Shorts(r.Field(rig, "hkaSkeleton", "ParentIndices"), 1024);
                    var bones = r.Array(r.Field(rig, "hkaSkeleton", "Bones"), r.Size("hkaBone"), 1024);
                    var reference = r.Array(r.Field(rig, "hkaSkeleton", "ReferencePose"), 48, 1024);
                    if (parents.Length == 0 || bones.Length / r.Size("hkaBone") != parents.Length || reference.Length / 48 != parents.Length)
                        throw new InvalidDataException("Skeleton dimensions changed during capture.");
                    var names = Enumerable.Range(0, parents.Length).Select(i => r.CString((nint)(BitConverter.ToInt64(bones, i * r.Size("hkaBone")) & ~1L))).ToArray();
                    deferred.Put(partial, "Names", () => names);
                    deferred.Put(partial, "Parents", () => parents);
                    deferred.Put(partial, "ReferenceTransforms", () => NativeRead.Transforms(reference));
                    var resourcePath = r.ResourcePath(handle);
                    deferred.Put(partial, "ResourcePathHash", () => DiagnosticRuntimeEvidence.PathHash(resourcePath));
                    deferred.Put(partial, "ReferencePoseHash", () => LalaTrainer.Core.ModScanner.Hash(reference));
                    deferred.Put(partial, "SkeletonFingerprint", () => LalaTrainer.Core.ModScanner.Hash(System.Text.Encoding.UTF8.GetBytes(
                        JsonSerializer.Serialize(new { Names = names, Parents = parents, Reference = NativeRead.Transforms(reference) }))));
                    partial["ResourcePath"] = resourcePath.StartsWith("chara/", StringComparison.OrdinalIgnoreCase) ? resourcePath : "[local path]";
                    partial["Status"] = "Confirmed loaded character skeleton";
                    var header = r.Field(handle, "SkeletonResourceHandle", "SkeletonData");
                    partial["CharacterId"] = r.Int(r.Field(header, "SkeletonHeader", "CharacterId"));
                    var mapperSlots = r.Field(header, "SkeletonHeader", "_skeletonMappers");
                    partial["MapperCodes"] = JsonSerializer.SerializeToNode(Enumerable.Range(0, 4).Select(i => r.Int(mapperSlots + i * 4)).ToArray());
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { partial["Status"] = "Capture failed"; partial["Unavailable"] = ex.Message; }
            }
            if(r.BudgetExhausted) { result["BudgetLimited"]=true;r.ResetBudget(1,64); }
            if (draw != r.Pointer(actor, "GameObject", "DrawObject") || skeleton != r.Pointer(draw, "CharacterBase", "Skeleton"))
                throw new InvalidDataException("Character changed while capturing skeletons.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            partials.Clear();
            result["Unavailable"] = ex.Message;
        }
        if(includeRuntime)result["RuntimePlayback"] = DiagnosticRuntimeEvidence.Capture(actor, deferred);
        return result;
    }
}
