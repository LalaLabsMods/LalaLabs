using System.Security.Cryptography;
using LalaTrainer.Core;

namespace LalaLabs;

// Owns a newly created folder until registration. Never delete a registered mod,
// or one whose registration status/content can no longer be established safely.
internal sealed class VanillaModCreationAttempt
{
    internal Conversion Original {get;}
    internal ModEntry Mod {get;}
    internal VanillaModSource[] Sources {get;}
    internal VanillaModSource Source => Sources[0];
    internal bool RecoveryAvailable {get;private set;}
    private bool retain;
    private readonly Dictionary<string,string>? snapshot;

    internal VanillaModCreationAttempt(Conversion original,VanillaModSource source)
        : this(original,[source]) { }

    internal VanillaModCreationAttempt(Conversion original,IReadOnlyList<VanillaModSource> sources)
    {
        if(sources.Count is <1 or >3)throw new ArgumentException("Invalid creation selections.",nameof(sources));
        Original=original;Sources=sources.ToArray();
        var directory=original.Review.Session.Directory;
        Mod=new(original.Review.Session.DisplayName,directory,Path.GetFileName(directory),DateTime.UtcNow);
        try{snapshot=Snapshot(directory);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){retain=true;}
    }

    internal void Register(Action<ModEntry> add,Func<ModEntry,bool> installed,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(installed(Mod)){retain=true;return;}
        // An IPC can fail after performing its action. Keep the folder until a
        // fresh query establishes that it really was not registered.
        retain=true;
        try
        {
            add(Mod);
            if(!installed(Mod))throw new IOException("Penumbra did not load the new mod. Try creating it again.");
        }
        catch
        {
            try{retain=installed(Mod);}catch{ /* Unknown status: preserve for recovery. */ }
            throw;
        }
    }

    internal void Release()
    {
        Original.Writer.Dispose();
        if(!retain&&snapshot is not null)
        {
            try
            {
                var directory=Path.GetFullPath(Mod.Directory);
                if(Path.GetFileName(directory)==Mod.Key&&Mod.Key.StartsWith("LalaLabs-Created-",StringComparison.Ordinal))
                {
                    var current=Snapshot(directory);
                    if(current.Count==snapshot.Count&&current.All(p=>snapshot.GetValueOrDefault(p.Key)==p.Value))
                    {System.IO.Directory.Delete(directory,true);RecoveryAvailable=false;return;}
                }
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ /* Preserve changed/unreachable files. */ }
        }
        RecoveryAvailable=true;
    }

    private static Dictionary<string,string> Snapshot(string directory)
    {
        var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var pending=new Stack<string>();pending.Push(directory);
        while(pending.TryPop(out var path))
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("A created mod path was redirected.");
            if(System.IO.Directory.Exists(path))
            {
                if(path!=directory)files[Path.GetRelativePath(directory,path)+"/"]="directory";
                foreach(var entry in System.IO.Directory.EnumerateFileSystemEntries(path))pending.Push(entry);
            }
            else
            {
                using var stream=File.OpenRead(path);
                files[Path.GetRelativePath(directory,path)]=Convert.ToHexString(SHA256.HashData(stream));
            }
        }
        return files;
    }
}
