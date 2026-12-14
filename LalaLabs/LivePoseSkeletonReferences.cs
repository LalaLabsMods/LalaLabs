using LalaTrainer.Core;

namespace LalaLabs;

// Session-scoped skeleton inputs. Penumbra paths are captured on the framework;
// files are read/hashed on workers and reused for listing, sampling and baking.
internal sealed class LivePoseSkeletonReferences(IReadOnlyDictionary<string,string> resolved, Func<string,byte[]?> vanilla)
{
    private sealed record Resource(string Path,byte[] Bytes,string Hash);
    private readonly Dictionary<string,Resource> used=new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate=new();
    internal byte[]? Read(string gamePath)
    {
        lock(gate)
        {
            if(used.TryGetValue(gamePath,out var cached))return cached.Bytes.ToArray();
            if(!resolved.TryGetValue(gamePath,out var path))
                throw new UserNoticeException("This animation's skeleton path was not resolved for your character. Reopen the bone editor.");
            var bytes=ReadResource(gamePath,path);
            if(bytes is null)return null;
            used.Add(gamePath,new(path,bytes,ModScanner.Hash(bytes)));
            return bytes.ToArray();
        }
    }
    private byte[]? ReadResource(string gamePath,string path)
    {
        if(string.IsNullOrWhiteSpace(path))throw new UserNoticeException("Penumbra could not resolve the animation skeleton.");
        if(path.Replace('\\','/').Equals(gamePath.Replace('\\','/'),StringComparison.OrdinalIgnoreCase))return vanilla(gamePath);
        if(!Path.IsPathRooted(path))throw new UserNoticeException("Penumbra returned an unsupported skeleton resource path.");
        var file=new FileInfo(path);
        if(!file.Exists||file.Length is <1 or >16*1024*1024)
            throw new UserNoticeException("The resolved skeleton file is missing or exceeds the editing limit.");
        return File.ReadAllBytes(path);
    }
    internal bool PathsMatch(Func<string,string> resolve)
    {
        lock(gate)return used.All(p=>p.Value.Path.Replace('\\','/').Equals(resolve(p.Key).Replace('\\','/'),StringComparison.OrdinalIgnoreCase));
    }
    internal void VerifyFiles(CancellationToken token)
    {
        lock(gate)foreach(var(path,resource)in used)
        {
            token.ThrowIfCancellationRequested();
            var current=ReadResource(path,resource.Path);
            if(current is null||ModScanner.Hash(current)!=resource.Hash)
                throw new UserNoticeException("The animation's resolved skeleton changed. Reopen the bone editor before saving.");
        }
    }
    internal void TrackSources(AutomaticConversion writer)
    {
        lock(gate)foreach(var resource in used.Values.Where(r=>Path.IsPathRooted(r.Path)))
            writer.TrackFaceSource(resource.Path,resource.Hash);
    }
}
