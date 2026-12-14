using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;
using LalaTrainer.Runtime;

namespace LalaLabs;

// All reads use version/offset-checked OS memory copies. No addresses are exported.
internal sealed partial class DiagnosticRuntimeEvidence(DeferredDiagnostic deferred,NativeRead? reader=null)
{
    private readonly NativeRead r = reader ?? new();
    private readonly Dictionary<nint, int> rigs = [];
    private readonly Dictionary<nint, int> mappers = [];
    private readonly Dictionary<nint, JsonObject> resources = [];
    private readonly JsonArray rigData = [], mapperData = [];
    private bool capturePapBytes = true;
    internal static string PathHash(string path) => ModScanner.Hash(Encoding.UTF8.GetBytes(path.Replace('\\', '/').ToLowerInvariant()));

    internal static JsonObject Capture(nint actor, DeferredDiagnostic deferred)
    {
        try { return new DiagnosticRuntimeEvidence(deferred).Read(actor); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return new() { ["Unavailable"] = ex.Message, ["Status"] = "Live playback capture unavailable" }; }
    }

    // Bounded resource-identity probe for pose selection. No transform, rig,
    // mapper, full PAP buffer or disk reads are needed here.
    internal static string[] LoadedBodyResourcePaths(nint actor)
        => ObserveBodyControls(actor,includeTiming:false).Controls.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static (EmoteControl[] Controls, bool Complete) ObserveBodyControls(nint actor, bool includeTiming = true, bool allPartials = false, NativeRead? reader = null,
        double? milliseconds = null,Dictionary<nint,ControlProof>? cache = null)
    {
        var read=reader ?? new NativeRead();
        read.ResetBudget(milliseconds,milliseconds is null?int.MaxValue:1600);
        var draw=read.Pointer(actor,"GameObject","DrawObject");
        var skeleton=read.Pointer(draw,"CharacterBase","Skeleton");
        var count=read.UShort(read.Field(skeleton,"Skeleton","PartialSkeletonCount"));
        if(count is <1 or >16)throw new InvalidDataException("Invalid character skeleton.");
        var body=read.Pointer(skeleton,"Skeleton","PartialSkeletons");
        var result=new List<EmoteControl>();
        var complete = true;
        for(var partial=0;partial<(allPartials?count:1);partial++)
        for(var slot=0;slot<2;slot++)
        {
            var part = body + partial * read.Size("PartialSkeleton");
            var animated=read.Ptr(read.Field(part,"PartialSkeleton","_havokAnimatedSkeletons")+slot*8);
            if(animated==0)continue;
            var controls=read.Array(read.Field(animated,"hkaAnimatedSkeleton","AnimationControls"),8,128);
            for(var i=0;i<controls.Length/8;i++)
            {
                if(read.BudgetExhausted)return(result.ToArray(),false);
                var control=(nint)BitConverter.ToInt64(controls,i*8);
                var weight = read.Float(read.Field(control,"hkaDefaultAnimationControl","Weight"));
                if (!float.IsFinite(weight)) { complete = false; continue; }
                if(weight<.05f)continue;
                var binding=read.Pointer(control,"hkaDefaultAnimationControl","Binding");
                var found = false;
                var listeners=read.Array(read.Field(control,"hkaDefaultAnimationControl","DefaultListeners"),8,64);
                for(var j=0;j<listeners.Length/8;j++)
                {
                    if(read.BudgetExhausted)return(result.ToArray(),false);
                    try
                    {
                    var candidate=(nint)BitConverter.ToInt64(listeners,j*8)-read.Field(0,"AnimationController","hkaDefaultAnimationControlListener");
                    if(read.Pointer(candidate,"AnimationController","HavokAnimationControl")!=control)continue;
                    var pap=read.Pointer(candidate,"AnimationController","PapResourceHandle");
                    if(pap==0)continue;
                    var container=read.Pointer(pap,"PartialAnimationPackResourceHandle","HavokAnimationContainer");
                    var bindings=read.Array(read.Field(container,"hkaAnimationContainer","Bindings"),8,4096);
                    var bindingIndex = -1;
                    for (var index = 0; index < bindings.Length / 8; index++)
                        if ((nint)BitConverter.ToInt64(bindings,index*8)==binding) { bindingIndex = index; break; }
                    if(bindingIndex<0)continue;
                    var path = read.ResourcePath(pap);
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    if (includeTiming)
                    {
                        var animation = read.Pointer(binding,"hkaAnimationBinding","Animation");
                        var time = float.NaN; var duration = float.NaN; var speed = float.NaN;
                        try
                        {
                            time = read.Float(read.Field(control,"hkaDefaultAnimationControl","LocalTime"));
                            duration = read.Float(read.Field(animation,"hkaAnimation","Duration"));
                            speed = read.Float(read.Field(control,"hkaDefaultAnimationControl","PlaybackSpeed"));
                        }
                        catch (InvalidDataException) { }
                        if (binding != read.Pointer(control,"hkaDefaultAnimationControl","Binding")) continue;
                        result.Add(new(control,path,time,duration,speed,bindingIndex,weight));
                        if(cache is not null)cache[control]=new(result[^1],binding,animation,pap,candidate);
                    }
                    else result.Add(new(control,path,0,0,0));
                    found = true; break;
                    }
                    catch(Exception ex)when(ex is not OutOfMemoryException)
                    {
                        // Other listener types are not AnimationControllers.
                        // Guarded reads must not make those listeners fatal.
                    }
                }
                if (!found) complete = false;
            }
        }
        if(draw!=read.Pointer(actor,"GameObject","DrawObject") || skeleton!=read.Pointer(draw,"CharacterBase","Skeleton"))
            throw new InvalidDataException("Character changed during pose verification.");
        return (result.ToArray(), complete);
    }

    internal void ResetCaptureBudget() { capturePapBytes=false;r.ResetBudget(6,5000); }
    internal JsonObject NewStagedRoot() => new() { ["CapturedUtc"]=DateTimeOffset.UtcNow.ToString("O"),["Rigs"]=rigData,["Mappers"]=mapperData,["Partials"]=new JsonArray() };
    internal JsonObject Read(nint actor,int? partialOnly=null,JsonObject? existing=null,bool lightweight=false)
    {
        var result = existing ?? new JsonObject { ["CapturedUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["Rigs"] = rigData, ["Mappers"] = mapperData };
        var partialData = result["Partials"] as JsonArray;
        if(partialData is null)result["Partials"]=partialData=new JsonArray();
        var draw = r.Pointer(actor, "GameObject", "DrawObject");
        var skeleton = r.Pointer(draw, "CharacterBase", "Skeleton");
        var count = r.UShort(r.Field(skeleton, "Skeleton", "PartialSkeletonCount"));
        if (count is < 1 or > 16) throw new InvalidDataException("Unsupported partial-skeleton count.");
        var partials = r.Pointer(skeleton, "Skeleton", "PartialSkeletons");
        for (var index = 0; index < count; index++)
        {
            if(partialOnly is {} selected && selected!=index)continue;
            if(r.BudgetExhausted)break;
            var partial = new JsonObject { ["Partial"] = index };
            partialData.Add(partial);
            var controls = new JsonArray();
            partial["Controls"] = controls;
            try
            {
                var address = partials + index * r.Size("PartialSkeleton");
                var handle = r.Pointer(address, "PartialSkeleton", "SkeletonResourceHandle");
                partial["Status"] = handle == 0 ? "Unused slot: no skeleton resource" : "Active skeleton resource";
                var poseData = new JsonArray();
                partial["Poses"] = poseData;
                for (var poseSlot = 0; !lightweight && poseSlot < 4; poseSlot++)
                {
                    if(r.BudgetExhausted)break;
                    var pose = r.Ptr(r.Field(address, "PartialSkeleton", "_havokPoses") + poseSlot * 8);
                    if (pose == 0) continue;
                    var node = new JsonObject { ["Slot"] = poseSlot };
                    poseData.Add(node);
                    try
                    {
                        node["RigId"] = Rig(r.Pointer(pose, "hkaPose", "Skeleton"));
                        node["LocalInSync"] = r.Byte(r.Field(pose, "hkaPose", "LocalInSync"));
                        node["ModelInSync"] = r.Byte(r.Field(pose, "hkaPose", "ModelInSync"));
                        var local = r.Array(r.Field(pose, "hkaPose", "LocalPose"), 48, 1024);
                        deferred.Put(node, "LocalTransforms", () => NativeRead.Transforms(local));
                        var model = r.Array(r.Field(pose, "hkaPose", "ModelPose"), 48, 1024);
                        deferred.Put(node, "ModelTransforms", () => NativeRead.Transforms(model));
                        node["Evidence"] = "Single captured pose; only arrays whose InSync flag is set are current";
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { node["Unavailable"] = ex.Message; }
                }
                if (!lightweight && handle != 0)
                {
                    var dictionaries = new JsonArray();
                    partial["MapperDictionaries"] = dictionaries;
                    for (var dictionary = 1; dictionary <= 2; dictionary++)
                    {
                        if(r.BudgetExhausted)break;
                        var table = new JsonObject { ["Dictionary"] = dictionary };
                        dictionaries.Add(table);
                        try
                        {
                            var entries = new JsonArray();
                            table["Entries"] = entries;
                        foreach (var entry in r.MapperEntries(r.Field(handle, "SkeletonResourceHandle", "SkeletonMapperDict" + dictionary)))
                            {
                                if(r.BudgetExhausted)break;
                                var node = new JsonObject { ["Key"] = entry.Key };
                                entries.Add(node);
                                try { node["MapperId"] = entry.Value == 0 ? null : JsonValue.Create(Mapper(entry.Value)); }
                                catch (Exception ex) when (ex is not OutOfMemoryException) { node["Unavailable"] = ex.Message; }
                            }
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { table["Unavailable"] = ex.Message; }
                    }
                }
                for (var slot = 0; slot < 2; slot++)
                {
                    if(r.BudgetExhausted)break;
                    var animated = r.Ptr(r.Field(address, "PartialSkeleton", "_havokAnimatedSkeletons") + slot * 8);
                    if (animated == 0) continue;
                    var array = r.Array(r.Field(animated, "hkaAnimatedSkeleton", "AnimationControls"), 8, 128);
                    for (var i = 0; i < array.Length / 8; i++)
                    {
                        if(r.BudgetExhausted)break;
                        var node = new JsonObject { ["Slot"] = slot, ["Control"] = i };
                        controls.Add(node);
                        try { Control((nint)BitConverter.ToInt64(array, i * 8), node,lightweight); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { node["Unavailable"] = ex.Message; }
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { partial["Unavailable"] = ex.Message; }
        }
        if(r.BudgetExhausted) { result["BudgetLimited"]=true;r.ResetBudget(1,64); }
        if (draw != r.Pointer(actor, "GameObject", "DrawObject") || skeleton != r.Pointer(draw, "CharacterBase", "Skeleton"))
            throw new InvalidDataException("The character changed during live playback capture.");
        result["Status"] = "Observed active controls; structural matches alone do not prove exact motion identity";
        return result;
    }

    private int Rig(nint pointer)
    {
        if (rigs.TryGetValue(pointer, out var existing)) return existing;
        var parents = r.Shorts(r.Field(pointer, "hkaSkeleton", "ParentIndices"), 1024);
        var bones = r.Array(r.Field(pointer, "hkaSkeleton", "Bones"), r.Size("hkaBone"), 1024);
        var reference = r.Array(r.Field(pointer, "hkaSkeleton", "ReferencePose"), 48, 1024);
        if (parents.Length == 0 || bones.Length / r.Size("hkaBone") != parents.Length || reference.Length / 48 != parents.Length)
            throw new InvalidDataException("Mapper skeleton dimensions are inconsistent.");
        var names = Enumerable.Range(0, parents.Length).Select(i => r.CString((nint)(BitConverter.ToInt64(bones, i * r.Size("hkaBone")) & ~1L))).ToArray();
        var id = rigData.Count + 1;
        var rigNode = new JsonObject { ["Id"] = id, ["Names"] = JsonSerializer.SerializeToNode(names), ["Parents"] = JsonSerializer.SerializeToNode(parents) };
        deferred.Put(rigNode, "ReferenceTransforms", () => NativeRead.Transforms(reference));
        deferred.Put(rigNode, "ReferenceHash", () => ModScanner.Hash(reference));
        rigData.Add(rigNode);
        rigs[pointer] = id;
        return id;
    }

    private int Mapper(nint pointer)
    {
        if (mappers.TryGetValue(pointer, out var existing)) return existing;
        var field = r.Field(pointer, "hkaSkeletonMapper", "Mapping");
        var node = new JsonObject();
        var source = Rig(r.Pointer(field, "hkaSkeletonMapperData", "SkeletonA"));
        var target = Rig(r.Pointer(field, "hkaSkeletonMapperData", "SkeletonB"));
        var layouts = new List<JsonObject>();
        var errors = new List<string>();
        var sourceBones = rigData[source - 1]!["Names"]!.AsArray().Count;
        var targetBones = rigData[target - 1]!["Names"]!.AsArray().Count;
        foreach (var (simpleStride, chainStride) in new[] { (0x40, 0x70), (0x34, 0x68) })
        {
            try
            {
                var simpleBytes = r.Array(r.Field(field, "hkaSkeletonMapperData", "SimpleMappings"), simpleStride, 2048);
                var chainBytes = r.Array(r.Field(field, "hkaSkeletonMapperData", "ChainMappings"), chainStride, 1024);
                var decoded = SupportMappingData.Decode(simpleBytes, chainBytes, simpleStride, chainStride);
                if (SupportMappingData.Valid(decoded, sourceBones, targetBones)) layouts.Add(decoded);
                else errors.Add($"{simpleStride}/{chainStride}: bone indices or transform rotations did not validate");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add($"{simpleStride}/{chainStride}: {ex.Message}"); }
        }
        if (layouts.Count == 0) throw new InvalidDataException("No validated native mapper layout: " + string.Join("; ", errors));
        var simpleCount = layouts[0]["Simple"]!.AsArray().Count;
        var chainCount = layouts[0]["Chains"]!.AsArray().Count;
        if (layouts.Count > 1 && (simpleCount > 1 || chainCount > 0))
            throw new InvalidDataException("Mapper layout is ambiguous; no guessed mapping is exported.");
        var mappings = layouts[0];
        node["SourceRigId"] = source;
        node["TargetRigId"] = target;
        node["Mappings"] = mappings;
        node["MappingValidation"] = "Every bone index is within its associated rig; every mapping transform is finite with a normalised rotation";
        node["RejectedLayouts"] = JsonSerializer.SerializeToNode(errors);
        node["UnmappedBones"] = JsonSerializer.SerializeToNode(r.Shorts(r.Field(field, "hkaSkeletonMapperData", "UnmappedBones")));
        node["Type"] = r.Int(r.Field(field, "hkaSkeletonMapperData", "Type"));
        node["KeepUnmappedLocal"] = r.Byte(r.Field(field, "hkaSkeletonMapperData", "KeepUnmappedLocal"));
        node["ExtractedMotionMapping"] = JsonSerializer.SerializeToNode(NativeRead.Transforms(r.Bytes(r.Field(field, "hkaSkeletonMapperData", "ExtractedMotionMapping"), 48)));
        var id = mapperData.Count + 1;
        node["Id"] = id;
        mapperData.Add(node);
        mappers[pointer] = id;
        return id;
    }

    private void Control(nint control, JsonObject node,bool lightweight=false)
    {
        var binding = r.Pointer(control, "hkaDefaultAnimationControl", "Binding");
        var animation = r.Pointer(binding, "hkaAnimationBinding", "Animation");
        var tracks = r.Int(r.Field(animation, "hkaAnimation", "NumberOfTransformTracks"));
        if (tracks is < 0 or > 2048) throw new InvalidDataException("Invalid live track count.");
        node["Tracks"] = tracks;
        node["Binding"] = r.HkString(r.Field(binding, "hkaAnimationBinding", "OriginalSkeletonName"));
        if(!lightweight)node["TrackToBone"] = JsonSerializer.SerializeToNode(r.Shorts(r.Field(binding, "hkaAnimationBinding", "TransformTrackToBoneIndices")));
        node["Blend"] = (sbyte)r.Byte(r.Field(binding, "hkaAnimationBinding", "BlendHint"));
        node["Duration"] = r.Float(r.Field(animation, "hkaAnimation", "Duration"));
        node["Codec"] = r.Int(r.Field(animation, "hkaAnimation", "Type"));
        foreach (var field in new[] { "LocalTime", "Weight", "MasterWeight", "PlaybackSpeed" })
            node[field] = r.Float(r.Field(control, "hkaDefaultAnimationControl", field));
        var mapperDataPointer = r.Pointer(control, "hkaDefaultAnimationControl", "Mapper");
        node["HasMapperData"] = mapperDataPointer != 0;
        if (!lightweight && mapperDataPointer != 0)
        {
            try
            {
                var mapper = r.Pointer(mapperDataPointer, "hkaDefaultAnimationControlMapperData", "Mapper");
                node["MapperId"] = mapper == 0 ? null : JsonValue.Create(Mapper(mapper));
                node["SourceBoneToTrack"] = JsonSerializer.SerializeToNode(r.Shorts(r.Field(mapperDataPointer, "hkaDefaultAnimationControlMapperData", "SrcBoneToTrackIndices")));
                node["DestinationBoneToTrack"] = JsonSerializer.SerializeToNode(r.Shorts(r.Field(mapperDataPointer, "hkaDefaultAnimationControlMapperData", "DstBoneToTrackIndices")));
                node["DestinationTrackToBone"] = JsonSerializer.SerializeToNode(r.Shorts(r.Field(mapperDataPointer, "hkaDefaultAnimationControlMapperData", "DstTrackToBoneIndices")));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { node["MapperUnavailable"] = ex.Message; }
        }
        var listeners = r.Array(r.Field(control, "hkaDefaultAnimationControl", "DefaultListeners"), 8, 64);
        for (var i = 0; i < listeners.Length / 8; i++)
        {
            if(r.BudgetExhausted)break;
            var listener = (nint)BitConverter.ToInt64(listeners, i * 8);
            var candidate = listener - r.Field(0, "AnimationController", "hkaDefaultAnimationControlListener");
            try
            {
                if (r.Pointer(candidate, "AnimationController", "HavokAnimationControl") != control) continue;
                var pap = r.Pointer(candidate, "AnimationController", "PapResourceHandle");
                if (pap == 0) continue;
                var resource = Resource(pap,!lightweight&&capturePapBytes);
                var container = r.Pointer(pap, "PartialAnimationPackResourceHandle", "HavokAnimationContainer");
                var bindings = r.Array(r.Field(container, "hkaAnimationContainer", "Bindings"), 8, 4096);
                resource["PlayingBindingBelongsToPap"] = Enumerable.Range(0, bindings.Length / 8).Any(index => (nint)BitConverter.ToInt64(bindings, index * 8) == binding);
                node["PapResource"] = resource;
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { node["PapResourceUnavailable"] = ex.Message; }
        }
        if (node["PapResource"] is null) node["PapResourceUnavailable"] ??= "No verified PAP controller listener found.";
        if (binding != r.Pointer(control, "hkaDefaultAnimationControl", "Binding")
            || animation != r.Pointer(binding, "hkaAnimationBinding", "Animation")
            || mapperDataPointer != r.Pointer(control, "hkaDefaultAnimationControl", "Mapper"))
            throw new InvalidDataException("Playing animation changed during capture.");
    }

    private JsonObject Resource(nint pap,bool includeBytes=true)
    {
        if (resources.TryGetValue(pap, out var cached)) return deferred.Clone(cached);
        var path = r.ResourcePath(pap);
        var node = new JsonObject { ["PathHash"] = PathHash(path), ["PathKind"] = Path.IsPathRooted(path) ? "Local file (path redacted)" : "Game or virtual resource",
            ["LoadState"] = r.Byte(r.Field(pap, "ResourceHandle", "LoadState")), ["LoadedBytesStatus"] = "Unavailable; no exact motion proof" };
        // Only expose canonical game paths. Penumbra/local resource names can
        // contain private filesystem data and remain hash-only.
        var normalised=ModScanner.Normalize(path);
        if(normalised.StartsWith("chara/",StringComparison.Ordinal) && normalised.EndsWith(".pap",StringComparison.Ordinal)
            && !normalised.Contains('|') && !normalised.Contains(':') && !normalised.Contains("..",StringComparison.Ordinal))
            node["GameResourcePath"] = normalised;
        try
        {
            var bytes = r.LoadedPapHeaderBytes(pap);
            node["LoadedHeader"] = JsonSerializer.SerializeToNode(LoadedPapHeader.Parse(bytes, r.UShort(r.Field(pap, "PartialAnimationPackResourceHandle", "AnimationCount"))));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { node["HeaderUnavailable"] = ex.Message; }
        try
        {
            var length = (long)r.Ptr(r.Field(pap, "PartialAnimationPackResourceHandle", "Length"));
            if (includeBytes && length is > 26 and <= 4 * 1024 * 1024)
            {
                var bytes = r.Bytes(r.Pointer(pap, "PartialAnimationPackResourceHandle", "Data"), (int)length);
                if (bytes.AsSpan(0, 4).SequenceEqual("pap "u8))
                {
                    deferred.Put(node, "LoadedPapHash", () => ModScanner.Hash(bytes));
                    node["LoadedBytesStatus"] = "Confirmed readable loaded PAP buffer hash";
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { node["LoadedBytesUnavailable"] = ex.Message; }
        resources[pap] = deferred.Clone(node);
        return node;
    }
}
