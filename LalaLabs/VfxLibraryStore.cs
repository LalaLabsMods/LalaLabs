using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class VfxLibraryEntry
{
    public string Id {get;set;}="";
    public string Name {get;set;}="";
    public string Category {get;set;}="Other";
    public string Icon {get;set;}="Magic";
    public string Size {get;set;}="Unknown";
    public string Description {get;set;}="Imported visual effect. Test its placement and appearance.";
    public string Source {get;set;}="";
    public Dictionary<string,string> Files {get;set;}=[];
    public Dictionary<string,string> Swaps {get;set;}=[];
    public bool Included {get;set;}
    public bool Placeholder {get;set;}
}
internal sealed record VfxLibraryPayload(VfxLibraryEntry Entry,byte[] Main,Dictionary<string,byte[]> Custom);
internal sealed class VfxLibraryStore(string config)
{
    private readonly string directory=Path.Combine(config,"vfx-library");
    private readonly object gate=new();
    internal static string[] Categories=>["Sparkles","Swirls","Flames","Horns","Halos","Orbs","Storms","Ground","Paws","Eyes","Shapes","Other"];
    internal static string[] Icons=>["Star","Magic","Fire","Dragon","CircleNotch","Circle","Cloud","Water","Paw","Eye","Shapes","Snowflake","Bolt","Heart","ShieldAlt","Clock"];
    private static readonly Regex Dependencies=new(@"(?:vfx|chara|sound)/[A-Za-z0-9_./\- ]+\.(?:atex|avfx|tex|mdl|scd|sklb|pap|tmb|mtrl)",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    internal static string[] References(byte[] bytes)=>Dependencies.Matches(Encoding.ASCII.GetString(bytes)).Select(m=>m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private static Stream IncludedStream()=>typeof(VfxLibraryStore).Assembly.GetManifestResourceStream("LalaLabs.IncludedVfx.zip")??throw new IOException("The included VFX library is unavailable.");
    internal List<VfxLibraryEntry> Load()
    {
        lock(gate)
        {
            using var stream=IncludedStream();using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            using var metadata=zip.GetEntry("catalog.json")!.Open();
            var result=JsonSerializer.Deserialize<List<VfxLibraryEntry>>(metadata)??[];
            foreach(var entry in result)entry.Included=true;
            if(!Directory.Exists(directory))return result;
            foreach(var path in Directory.EnumerateFiles(directory,"*.json"))
            {
                try
                {
                    if(new FileInfo(path).Length>1024*1024)continue;
                    var entry=JsonSerializer.Deserialize<VfxLibraryEntry>(File.ReadAllText(path));
                    if(entry is null || !ValidId(entry.Id) || Path.GetFileNameWithoutExtension(path)!=entry.Id || entry.Included)continue;
                    result.Add(entry);
                }
                catch(Exception ex)when(ex is IOException or JsonException or UnauthorizedAccessException){}
            }
            return result;
        }
    }
    private static bool ValidId(string id)=>id.Length is >0 and <=80 && id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
    internal VfxLibraryPayload Read(VfxLibraryEntry entry,Func<string,byte[]?> native,CancellationToken token)
    {
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            if(!ValidId(entry.Id))throw new IOException("Invalid library entry identity.");
            using var stream=entry.Included ? IncludedStream():File.OpenRead(Path.Combine(directory,entry.Id+".zip"));
            using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
            var custom=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);long total=0;
            byte[] ReadCustom(string relative)
            {
                var asset=zip.GetEntry(relative.Replace('\\','/'))??throw new IOException("A library resource is missing.");
                if(asset.Length>32*1024*1024 || (total+=asset.Length)>128L*1024*1024)throw new IOException("The VFX library entry exceeds the size limit.");
                using var s=asset.Open();using var m=new MemoryStream();s.CopyTo(m);return m.ToArray();
            }
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            byte[] Resolve(string path,int depth=0)
            {
                token.ThrowIfCancellationRequested();if(depth>16)throw new IOException("The effect has cyclic resource redirects.");
                if(entry.Files.TryGetValue(path,out var relative))
                {
                    if(!custom.TryGetValue(path,out var bytes))
                    {bytes=ReadCustom(relative);if(path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))bytes=VfxEffectAdapter.StripAudio(bytes);custom[path]=bytes;}
                    return bytes;
                }
                if(entry.Swaps.TryGetValue(path,out var swap))return Resolve(swap,depth+1);
                var nativeBytes=native(path)??throw new UserNoticeException("An effect resource is unavailable: "+path);
                if(nativeBytes.Length>32*1024*1024 || (total+=nativeBytes.Length)>128L*1024*1024)throw new UserNoticeException("This effect's resources exceed the library size limit.");
                // Freeze nested effects too: they may refer to this entry's
                // custom textures even when their own AVFX is a game resource.
                if(path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))custom[path]=nativeBytes=VfxEffectAdapter.StripAudio(nativeBytes);
                return nativeBytes;
            }
            var main=Resolve(entry.Source);var pending=new Queue<byte[]>();pending.Enqueue(main);
            while(pending.TryDequeue(out var bytes))foreach(var path in References(bytes))
            {
                if(!visited.Add(path))continue;
                var content=Resolve(path);
                // A resource reached through a file swap needs its effective
                // bytes saved under the original reference too.
                if(entry.Files.ContainsKey(path)||entry.Swaps.ContainsKey(path))custom[path]=content;
                if(path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase))pending.Enqueue(content);
                if(visited.Count>2048)throw new IOException("The effect has too many dependencies.");
            }
            VfxEffectAdapter.Validate(main);return new(entry,main,custom);
        }
    }
    internal VfxLibraryEntry SaveImport(string name,string icon,string category,byte[] main,Dictionary<string,byte[]> resources)
    {
        lock(gate)
        {
            name=name.Trim();if(name.Length is <1 or >80)throw new UserNoticeException("Enter a name up to 80 characters.");
            if(!Icons.Contains(icon))icon="Magic";if(!Categories.Contains(category))category="Other";
            main=VfxEffectAdapter.StripAudio(main);Directory.CreateDirectory(directory);
            var entry=new VfxLibraryEntry{Id="import_"+Guid.NewGuid().ToString("N"),Name=name,Icon=icon,Category=category,Source="vfx/lalalabs-library/main.avfx"};
            var all=new Dictionary<string,byte[]>(resources,StringComparer.OrdinalIgnoreCase){[entry.Source]=main};
            if(all.Values.Sum(b=>(long)b.Length)>128L*1024*1024)throw new UserNoticeException("This effect is too large to import.");
            var zipPath=Path.Combine(directory,entry.Id+".zip");
            try
            {
                var written=new HashSet<string>();
                using(var zip=new ZipArchive(File.Create(zipPath),ZipArchiveMode.Create))
                foreach(var (path,bytes) in all)
                {
                    if(path.EndsWith(".scd",StringComparison.OrdinalIgnoreCase))continue;
                    var content=path.EndsWith(".avfx",StringComparison.OrdinalIgnoreCase)?VfxEffectAdapter.StripAudio(bytes):bytes;
                    var relative="assets/"+ModScanner.Hash(content)+Path.GetExtension(path).ToLowerInvariant();entry.Files[path]=relative;
                    if(!written.Add(relative))continue;
                    using var output=zip.CreateEntry(relative).Open();output.Write(content);
                }
                SaveMetadata(entry);return entry;
            }
            catch{if(File.Exists(zipPath))File.Delete(zipPath);throw;}
        }
    }
    internal void SaveMetadata(VfxLibraryEntry entry)
    {
        lock(gate)
        {
            if(entry.Included || !ValidId(entry.Id))throw new IOException("Only imported effects can be edited.");
            entry.Name=entry.Name.Trim();if(entry.Name.Length is <1 or >80)throw new UserNoticeException("Enter a name up to 80 characters.");
            var file=Path.Combine(directory,entry.Id+".json");var temp=file+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(entry));File.Move(temp,file,true);
        }
    }
    internal void Delete(VfxLibraryEntry entry)
    {
        lock(gate)
        {
            if(entry.Included || !ValidId(entry.Id))throw new IOException("Only imported effects can be deleted.");
            File.Delete(Path.Combine(directory,entry.Id+".json"));File.Delete(Path.Combine(directory,entry.Id+".zip"));
        }
    }
    internal HashSet<string> LoadFavourites()
    {try{return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(Path.Combine(directory,"favourites.dat")))??[];}catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException){return [];}}
    internal void SaveFavourites(HashSet<string> ids)
    {lock(gate){Directory.CreateDirectory(directory);var p=Path.Combine(directory,"favourites.dat");File.WriteAllText(p+".tmp",JsonSerializer.Serialize(ids));File.Move(p+".tmp",p,true);}}
}
