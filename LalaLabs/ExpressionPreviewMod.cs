using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class ExpressionPreviewMod
{
    internal const string Prefix="LalaLabs-Expression-Preview-";
    private const string Marker="LalaLabs Expression Studio preview v1";
    internal static string Key(string config)=>Prefix+ModScanner.Identity(config)[..16].ToLowerInvariant();
    internal static bool IsKey(string key)=>key.StartsWith(Prefix,StringComparison.Ordinal)
        &&key.Length==Prefix.Length+16&&key[Prefix.Length..].All(char.IsAsciiHexDigit);

    internal static Dictionary<string,string> Publish(string root,string key,IReadOnlyDictionary<string,byte[]> assets,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(assets.Any(pair=>!new[]{"c1101","c1201"}.Any(race=>new[]{"f0002","f0004"}.Any(face=>
                pair.Key==$"chara/human/{race}/animation/{face}/nonresident/happysmile.pap"))))
            throw new InvalidDataException("The preview must replace only a standard Lalafell Content expression.");
        return PublishCore(root,key,assets,token,"LalaLabs Expression Preview",
            "Managed by Expression Studio. Replaces Content while a preview is active.");
    }
    private static Dictionary<string,string> PublishCore(string root,string key,IReadOnlyDictionary<string,byte[]> assets,CancellationToken token,string displayName,string description,int maximumAssets=1)
    {
        if(!IsKey(key)||assets.Count<1||assets.Count>maximumAssets||assets.Any(pair=>pair.Value.Length is <1 or >16_000_000))
            throw new InvalidDataException("The preview must contain one supported animation and an owned preview key.");
        var directory=Path.Combine(Path.GetFullPath(root),key);var marker=Path.Combine(directory,".lalalabs-expression-preview");
        if(Directory.Exists(directory))
        {
            RejectLink(directory);
            if(File.Exists(marker))RejectLink(marker);
            if(!File.Exists(marker)||File.ReadAllText(marker)!=Marker)
                throw new IOException("The Expression Studio preview folder belongs to another mod. Rename it in Penumbra before previewing.");
        }
        else
        {Directory.CreateDirectory(directory);File.WriteAllText(marker,Marker);}
        var assetDirectory=Path.Combine(directory,"files");
        if(Directory.Exists(assetDirectory))RejectLink(assetDirectory);else Directory.CreateDirectory(assetDirectory);
        var files=new JsonObject();var resolved=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (gamePath,bytes) in assets)
        {
            token.ThrowIfCancellationRequested();
            var relative="files/"+ModScanner.Hash(bytes).ToLowerInvariant()+Path.GetExtension(gamePath);
            var path=Path.Combine(directory,relative.Replace('/',Path.DirectorySeparatorChar));
            if(File.Exists(path))
            {
                RejectLink(path);
                if(new FileInfo(path).Length!=bytes.Length||ModScanner.Hash(File.ReadAllBytes(path))!=ModScanner.Hash(bytes))
                    throw new IOException("An Expression Studio preview asset changed unexpectedly. Remove the preview mod in Penumbra and try again.");
            }
            else
            {
                using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                output.Write(bytes);output.Flush(true);
            }
            files[gamePath]=relative;resolved.Add(gamePath,path);
        }
        token.ThrowIfCancellationRequested();
        Write("meta.json",new JsonObject{["FileVersion"]=3,["Name"]=displayName,["Author"]="LalaLabs",
            ["Version"]="1.0",["Description"]=description,
            ["Website"]="",["ModTags"]=new JsonArray("LalaLabs","Expression Studio")});
        Write("default_mod.json",new JsonObject{["Files"]=files,["FileSwaps"]=new JsonObject(),["Manipulations"]=new JsonArray()});
        PruneRetiredAssets(assetDirectory,resolved.Values.ToHashSet(StringComparer.OrdinalIgnoreCase),token);
        return resolved;

        void Write(string name,JsonObject value)
        {
            var path=Path.Combine(directory,name);if(File.Exists(path))RejectLink(path);
            Storage.AtomicText(path,value.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
        }
    }
    private static void PruneRetiredAssets(string directory,HashSet<string> current,CancellationToken token)
    {
        // A grace period protects sync plugins that may still be transferring a
        // previous preview. Never remove foreign names, links or the live asset.
        var cutoff=DateTime.UtcNow.AddDays(-7);
        foreach(var path in Directory.EnumerateFiles(directory).Where(p=>Path.GetExtension(p) is ".pap" or ".avfx").Take(2048))
        {
            token.ThrowIfCancellationRequested();
            var name=Path.GetFileNameWithoutExtension(path);
            if(current.Contains(path)||name.Length!=64||!name.All(char.IsAsciiHexDigit))continue;
            try
            {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0&&File.GetLastWriteTimeUtc(path)<cutoff)
                    File.Delete(path);
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ /* Retry on a later preview. */ }
        }
    }
    private static void RejectLink(string path)
    {if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked Expression Studio preview files are not supported.");}
}
