using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record VanillaModPose(string Name,string[] Timelines);

internal sealed record VanillaModSource(uint Id,string Name,string Command,uint Icon,bool Expression,string[] Timelines)
{
    internal VanillaModPose[] Poses {get;init;}=[];
    internal bool RequireBodyTimelines {get;init;}
    // Zero preserves the existing native male/female Lalafell creation flow.
    internal uint CopyModel {get;init;}
    internal bool CopiesOtherRace=>CopyModel is not (0 or 1101 or 1201);
    internal string? Unavailable {get;init;}
    internal string SearchText=>$"{Name} {Command}";
    internal string FavouriteKey {get;}=Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

internal static partial class VanillaModCreation
{
    internal static VanillaModSource WithPoseChoices(VanillaModSource source)
    {
        if(source.Expression)return source;
        var (stem,count)=source.Timelines.Contains("emote/jmn")?("j_pose",3):
            source.Timelines.Contains("emote/sit")?("s_pose",4):
            source.Timelines.Contains("emote/bed_liedown_loop")?("l_pose",2):
            source.Id==90?("pose",6):("",0);
        if(count==0)return source;
        var initial=stem=="pose"?new[]{"resident/idle"}:source.Timelines;
        return source with
        {
            Name=stem=="pose"?"Standing poses":source.Name,
            Timelines=initial,
            Poses=new[]{new VanillaModPose("Default",initial)}.Concat(Enumerable.Range(1,count)
                .Select(i=>new VanillaModPose($"Pose {i}",[$"emote/{stem}{i:D2}_start",$"emote/{stem}{i:D2}_loop"]))).ToArray(),
        };
    }

    internal static VanillaModSource SelectPose(VanillaModSource source,int pose)
    {
        if(source.Poses.Length==0)return source;
        if(pose<0||pose>=source.Poses.Length)throw new UserNoticeException("Choose an available pose.");
        var selected=source.Poses[pose];
        return source with{Name=$"{source.Name} · {selected.Name}",Timelines=selected.Timelines,Poses=[],RequireBodyTimelines=true};
    }

    internal static Conversion RefreshRegistered(Conversion original,ModEntry mod,CancellationToken token)
    {
        Conversion? refreshed=null;
        try
        {
            // AddMod may normalise metadata/group JSON. Rebuild the analysis and
            // writer from those actual files instead of changing a stale hash.
            // The creator's content-addressed asset names retain the original
            // hashes for every mapping included in the new mod.
            var expected=original.Review.Session.Options.SelectMany(o=>ModScanner.Files(original.Review.Session,o))
                .ToDictionary(p=>ModScanner.Normalize(p.Key),p=>Path.GetFileNameWithoutExtension(p.Value!.GetValue<string>()),StringComparer.Ordinal);
            var scanned=Conversion.Scan(mod,token,original.Review.Session.GenderSettings,safetyList:false);
            var files=scanned.Session.Options.SelectMany(o=>ModScanner.Files(scanned.Session,o)).ToArray();
            if(files.Length!=expected.Count||files.Select(p=>ModScanner.Normalize(p.Key)).Distinct().Count()!=expected.Count)
                throw new IOException("The new mod's animation mappings changed while it was being added to Penumbra. Reopen it before editing.");
            foreach(var pair in files)
            {
                token.ThrowIfCancellationRequested();
                if(!expected.TryGetValue(ModScanner.Normalize(pair.Key),out var hash)||hash.Length!=64||!hash.All(char.IsAsciiHexDigit)
                    ||ModScanner.Hash(File.ReadAllBytes(SampleCollector.ResolveLocalPap(mod.Directory,pair.Value!.GetValue<string>())))!=hash.ToUpperInvariant())
                    throw new IOException("A new mod animation changed while it was being added to Penumbra. Reopen it before editing.");
            }
            refreshed=original.Review.PreparationPending?Conversion.Overview(scanned,token):Conversion.PlanExisting(scanned,token);
            if(original.Review.PreparationPending)return refreshed;
            RequireUnchanged(refreshed);return refreshed;
        }
        catch{refreshed?.Writer.Dispose();throw;}
        finally{original.Writer.Dispose();}
    }

    private static void RequireUnchanged(Conversion prepared)
    {
        if(prepared.Review.Rows.Any(r=>LalafellVersions.Enabled(prepared.Review.Session,r.Animation)
                &&(!r.Animation.Awaiting||r.Animation.GeneratedKeys.Count>0))
            ||prepared.Review.Session.Documents.Any(d=>!JsonNode.DeepEquals(d.Root,JsonNode.Parse(ModScanner.ReadDocument(d.Path)))))
            throw new UserNoticeException("This vanilla animation needs preparation that Create a mod does not support yet.");
    }
    internal const string SharedExpressionNotice="This expression is stored in a shared facial library and cannot be made into an independently editable mod yet.";
    internal static readonly (string Name,uint Male,uint Female)[] CopyRaces=
    [
        ("Lalafell",1101,1201),("Hyur · Midlander",101,201),("Hyur · Highlander",301,401),
        ("Elezen",501,601),("Miqo’te",701,801),("Roegadyn",901,1001),
        ("Au Ra",1301,1401),("Hrothgar",1501,1601),("Viera",1701,1801),
    ];
    internal static void ValidateCopyModel(VanillaModSource source)
    {
        if(source.CopyModel!=0&&!CopyRaces.Any(r=>r.Male==source.CopyModel||r.Female==source.CopyModel))
            throw new UserNoticeException("Choose a valid source race and gender.");
        if(source.Expression&&source.CopyModel!=0)
            throw new UserNoticeException("Expressions can only be copied from their native Lalafell versions.");
    }
    internal static IEnumerable<string> FaceCandidates(string stem)
    {
        yield return stem;
        foreach(var suffix in new[]{"_st","_cl","_op","_start","_loop"})
            if(stem.EndsWith(suffix,StringComparison.Ordinal))yield return stem[..^suffix.Length];
    }
    internal static string? NameIssue(string name)=>string.IsNullOrWhiteSpace(name)||name.Trim().Length>100||name.Any(char.IsControl)
        ?"Enter a mod name of 1–100 characters without line breaks.":null;

    internal static Conversion Create(string root,string name,VanillaModSource source,Func<string,byte[]?> read,
        CancellationToken token,Action<int,int>? progress=null,LalafellConversionSettings? genders=null)
        =>CreateMany(root,name,[source],read,token,progress,genders);

    internal static Conversion CreateMany(string root,string name,IReadOnlyList<VanillaModSource> selections,Func<string,byte[]?> read,
        CancellationToken token,Action<int,int>? progress=null,LalafellConversionSettings? genders=null)
    {
        token.ThrowIfCancellationRequested();
        if(NameIssue(name) is {} issue)throw new UserNoticeException(issue);
        ValidateSelections(selections);
        var sources=selections.ToArray();
        foreach(var source in sources)
        {
            ValidateCopyModel(source);
            if(source.Unavailable is {} unavailable)throw new UserNoticeException(unavailable);
        }
        var scope=new LalafellConversionSettings{Male=genders?.Male??true,Female=genders?.Female??true,
            Default=genders?.Default??LalafellGender.Male,LinkVersions=genders?.LinkVersions??false};
        scope.Validate();
        root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if(!Directory.Exists(root)||(File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Choose a Penumbra mods folder stored directly on disk.");
        var key="LalaLabs-Created-"+Guid.NewGuid().ToString("N");var directory=Path.Combine(root,key);
        var table=new BodyRoutes(read("chara/xls/animation/papLoadTable.plt")??throw new IOException("The game's animation routing table could not be read."));
        var nativeFiles=new Dictionary<string,byte[]?>(StringComparer.OrdinalIgnoreCase);
        byte[]? Native(string path)
        {token.ThrowIfCancellationRequested();if(!nativeFiles.TryGetValue(path,out var value))nativeFiles[path]=value=read(path);return value;}
        // Resolve every slot before creating a folder. A missing third selection must
        // never leave behind a seemingly successful mod containing only the first two.
        var assets=sources.Select(source=>CollectAssets(source,table,Native,scope,token)).ToArray();
        ValidateTargets(assets.Select(a=>(IReadOnlyCollection<string>)a.Keys.ToArray()).ToArray());
        var published=false;Conversion? prepared=null;
        try
        {
            token.ThrowIfCancellationRequested();Directory.CreateDirectory(directory);
            var mappings=new JsonObject[sources.Length];var index=0;var total=assets.Sum(a=>a.Count);
            Directory.CreateDirectory(Path.Combine(directory,"files"));
            for(var slot=0;slot<sources.Length;slot++)
            {
                var files=new JsonObject();
                foreach(var (path,bytes) in assets[slot])
                {
                    token.ThrowIfCancellationRequested();var relative="files/"+ModScanner.Hash(bytes).ToLowerInvariant()+".pap";
                    var target=Path.Combine(directory,relative.Replace('/',Path.DirectorySeparatorChar));
                    if(!File.Exists(target))File.WriteAllBytes(target,bytes);
                    files[path]=relative;progress?.Invoke(++index,total);
                }
                mappings[slot]=files;
            }
            File.WriteAllText(Path.Combine(directory,"default_mod.json"),new JsonObject{["Files"]=new JsonObject(),
                ["FileSwaps"]=new JsonObject(),["Manipulations"]=new JsonArray()}.ToJsonString());
            for(var group=0;group<sources.Length;group++)
            {
                var choices=new JsonArray(new JsonObject{["Name"]=sources[group].Name,["Files"]=mappings[group],
                    ["FileSwaps"]=new JsonObject(),["Manipulations"]=new JsonArray()});
                // One ordinary option per distinct animation, all active together.
                // Duplicate types and overlapping game paths were rejected above.
                File.WriteAllText(Path.Combine(directory,$"group_{group+1:D3}_animation.json"),new JsonObject{
                    ["Version"]=0,["Name"]=sources.Length==1?"Animation":sources[group].Name,["Type"]="Single",["DefaultSettings"]=0,
                    ["Options"]=choices}.ToJsonString());
            }
            var meta=new JsonObject{["FileVersion"]=3,["Name"]=name.Trim(),["Author"]="",
                ["Version"]="1.0",["Description"]=sources.Length==1
                    ?$"Created from the vanilla {sources[0].Name} {(sources[0].Expression?"expression":"emote")} with LalaLabs."
                    :$"Created from vanilla animations with LalaLabs: {string.Join(", ",sources.Select(s=>s.Name))}.",
                ["ModTags"]=new JsonArray("LalaLabs","Vanilla animation")};
            File.WriteAllText(Path.Combine(directory,"meta.json"),meta.ToJsonString());
            var mod=new ModEntry(name.Trim(),directory,key,DateTime.UtcNow);
            var scanned=Conversion.Scan(mod,token,scope,safetyList:false);
            var needsPreparation=sources.Any(s=>s.CopyModel!=0)||assets.SelectMany(a=>a.Values)
                .Any(bytes=>PapInspector.IsGenericNativeElezenBody(PapInspector.InspectDiagnostic(bytes)));
            prepared=needsPreparation?Conversion.Overview(scanned,token):Conversion.PlanExisting(scanned,token);
            if(!needsPreparation)RequireUnchanged(prepared);
            token.ThrowIfCancellationRequested();published=true;return prepared;
        }
        finally
        {
            if(!published)
            {
                prepared?.Writer.Dispose();
                // This operation owns this unique, not-yet-registered folder.
                if(Path.GetDirectoryName(directory)==root&&Path.GetFileName(directory)==key&&Directory.Exists(directory)
                    &&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)==0)Directory.Delete(directory,true);
            }
        }
    }

    private static Dictionary<string,byte[]> CollectAssets(VanillaModSource source,BodyRoutes table,
        Func<string,byte[]?> Native,LalafellConversionSettings scope,CancellationToken token)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var copyPaths=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var timeline in source.Timelines.Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if(timeline.StartsWith("facial/pose/",StringComparison.Ordinal))
            {
                if(source.Expression)AddFaces(timeline[12..]);
                continue;
            }
            if(!timeline.StartsWith("emote/",StringComparison.Ordinal)&&!timeline.StartsWith("emote_sp/",StringComparison.Ordinal)
                &&timeline!="resident/idle")continue;
            var relative="bt_common/"+timeline;
            // Some ordinary emote rows advertise phases which do not exist for
            // Lalafell (e.g. Hum). A selected pose, by contrast, owns an explicit
            // verified set of phases and must never silently lose one of them.
            AddBody(relative,required:!source.Expression&&source.RequireBodyTimelines);
            if(relative.EndsWith("_start",StringComparison.Ordinal))AddPhase(relative[..^6]+"_loop");
            if(relative.EndsWith("_loop",StringComparison.Ordinal))AddPhase(relative[..^5]+"_start");
        }
        if(paths.Count==0||!source.Expression&&source.Timelines.Any(t=>t.StartsWith("emote",StringComparison.Ordinal))
            &&!paths.Any(p=>p.Contains("/animation/a",StringComparison.Ordinal)))
            throw new UserNoticeException("This emote has no editable Lalafell animation files available yet.");
        var assets=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        var bodyCopies=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in paths.ToArray())
        {
            token.ThrowIfCancellationRequested();var sourcePath=copyPaths.GetValueOrDefault(path,path);var bytes=Native(sourcePath);
            if(bytes is null)
            {
                if(path.Contains("/animation/f",StringComparison.Ordinal))continue;
                throw new UserNoticeException("A required vanilla animation could not be found. No mod was created.");
            }
            CheckPap(bytes);
            if(source.CopiesOtherRace)
            {
                if(!bodyCopies.TryGetValue(sourcePath,out var body))
                    bodyCopies[sourcePath]=body=BodyOnly(bytes,sourcePath,Native,token);
                bytes=body;
            }
            assets[path]=bytes;
            // Body cues keep using the game's facial libraries. Do not publish global
            // Smile/etc. overrides merely because this body references them. The normal
            // expression tool creates private libraries for custom body expressions.
        }
        if(source.Expression&&assets.Count==0)throw new UserNoticeException("This expression is stored in a shared facial library. Creating an independently editable mod from it is not supported yet. Choose another expression.");
        return assets;
        void AddFaces(string stem)
        {
            if(stem.Length is <1 or >100||stem.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_'))throw new InvalidDataException("Invalid vanilla expression name.");
            var candidates=FaceCandidates(stem);
            foreach(var race in new[]{"c1101","c1201"})foreach(var face in new[]{"f0002","f0004"})
            foreach(var candidate in candidates)
            {
                if(!scope.Includes(race=="c1201"?LalafellGender.Female:LalafellGender.Male))continue;
                var path=$"chara/human/{race}/animation/{face}/nonresident/{candidate}.pap";
                if(Native(path) is not {} bytes)continue;
                // A standing/seated facial timeline can be an entry in a bundled PAP.
                // Accept that bundle only when it actually owns the selected native clip.
                if(candidate!=stem&&!HasMotion(bytes,"cfxf_"+stem)&&!HasMotion(bytes,"cfxf_"+candidate))continue;
                paths.Add(path);break;
            }
        }
        void AddPhase(string relative)
        {
            AddBody(relative);
        }
        void AddBody(string relative,bool required=false)
        {
            foreach(var model in new uint[]{1101,1201})
            {
                if(!scope.Includes(model==1201?LalafellGender.Female:LalafellGender.Male))continue;
                var path=table.Resolve(relative,model);
                if(path is null)
                {
                    // Newer non-resident emotes are not all listed in papLoadTable.
                    // Probe the actual native files; include both when present, never
                    // manufacture a female redirect that points at the male payload.
                    path=$"chara/human/c{model:D4}/animation/a0001/{relative}.pap";
                }
                if((!path.StartsWith("chara/human/c1101/",StringComparison.Ordinal)&&!path.StartsWith("chara/human/c1201/",StringComparison.Ordinal))
                    ||Native(path) is null)
                {
                    if(required)
                        throw new UserNoticeException($"The required {Path.GetFileName(relative)}.pap animation could not be found for {(model==1201?"female":"male")} Lalafell. No mod was created.");
                    continue;
                }
                if(source.CopyModel!=0)
                {
                    var from=table.Resolve(relative,source.CopyModel)??$"chara/human/c{source.CopyModel:D4}/animation/a0001/{relative}.pap";
                    if(Native(from) is null)
                        throw new UserNoticeException("This emote could not be found for the selected race and gender. Choose another source. No mod was created.");
                    copyPaths[path]=from;
                }
                paths.Add(path);
            }
        }
    }
    private static byte[] BodyOnly(byte[] bytes,string path,Func<string,byte[]?> read,CancellationToken token)
    {
        var info=PapInspector.InspectDiagnostic(bytes,16_000_000);
        // Native body and face skeletons are separate. Check against the actual
        // resolved body rig, never against the user-facing race selector.
        var model=path.Split('/')[2];
        var skeleton=read($"chara/human/{model}/skeleton/base/b0001/skl_{model}b0001.sklb")
            ??throw new UserNoticeException("The selected emote's body skeleton could not be read.");
        var rig=PapInspector.ReadPrimaryBodyRig(skeleton);
        if(info.ModelType!=0||info.Motions.Any(m=>m.TrackToBone.Any(b=>b<0||b>=rig.Names.Length
                ||rig.Names[b].StartsWith("j_f_",StringComparison.Ordinal))))
            throw new UserNoticeException("This emote contains embedded facial movements that cannot be separated safely yet. Choose another source.");
        return PapInspector.RemoveVanillaBodyFacialCues(bytes,token);
    }
    private static void CheckPap(byte[] bytes)
    {
        if(bytes.Length is <66 or >16_000_000||!bytes.AsSpan(0,4).SequenceEqual("pap "u8))throw new InvalidDataException("Invalid vanilla animation file.");
        _=PapInspector.InspectDiagnostic(bytes,16_000_000);
    }
    private static bool HasMotion(byte[] bytes,string name)
    {
        CheckPap(bytes);var count=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
        var at=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(14));
        for(var i=0;i<count;i++)
        {
            var slot=bytes.AsSpan(at+i*40,32);var end=slot.IndexOf((byte)0);
            if(Encoding.ASCII.GetString(end<0?slot:slot[..end])==name)return true;
        }
        return false;
    }

    private sealed class BodyRoutes
    {
        private readonly byte[] bytes;private readonly int folders,overrides;
        private readonly Dictionary<uint,int> models=[];
        private readonly Dictionary<string,int> files=new(StringComparer.Ordinal);
        private readonly (string Folder,string Name)[] names;
        internal BodyRoutes(byte[] bytes)
        {
            this.bytes=bytes;if(bytes.Length<16)throw new InvalidDataException("Truncated animation routing table.");
            var count=U16(0);var modelCount=U16(2);folders=checked((int)U32(8));var strings=checked((int)U32(12));
            var at=checked(16+count*12);overrides=checked(at+modelCount*168);
            if(count==0||count>5120||overrides>bytes.Length)throw new InvalidDataException("Invalid animation routing table.");
            names=new (string,string)[count];
            for(var i=0;i<count;i++)
            {names[i]=(Text(folders,U32(16+i*12+4)),Text(strings,U32(16+i*12+8)));files.TryAdd(names[i].Folder+"/"+names[i].Name,i);}
            for(var i=0;i<modelCount;i++){var entry=at+i*168;if(U16(entry+4)==1)models.TryAdd(U32(entry),entry);}
        }
        internal string? Resolve(string relative,uint model)
        {
            if(!models.TryGetValue(model,out var entry))return null;
            if(!files.TryGetValue(relative,out var i))return null;
            var word=i/256;var bit=i%256/4;var bits=U64(entry+8+word*8);var folder=names[i].Folder;ushort variant=1;
            if((bits&(1UL<<bit))!=0)
            {
                var prior=BitOperations.PopCount(bits&((1UL<<bit)-1));
                for(var n=0;n<word;n++)prior+=BitOperations.PopCount(U64(entry+8+n*8));
                var record=checked(overrides+8*(4*(U16(entry+6)+prior)+i%4));
                model=U32(record);variant=U16(record+4);folder=Text(folders,U16(record+6));
            }
            return model>ushort.MaxValue||variant==0?null:$"chara/human/c{model:D4}/animation/a{variant:D4}/{folder}/{names[i].Name}.pap";
        }
        private ushort U16(int at)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at,2));
        private uint U32(int at)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at,4));
        private ulong U64(int at)=>BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at,8));
        private string Text(int start,uint offset)
        {
            var at=checked(start+(int)offset);if(at<0||at>=bytes.Length)throw new InvalidDataException("Invalid routing string offset.");
            var end=Array.IndexOf(bytes,(byte)0,at);if(end<0)throw new InvalidDataException("Unterminated routing string.");
            return Encoding.UTF8.GetString(bytes,at,end-at);
        }
    }
}
