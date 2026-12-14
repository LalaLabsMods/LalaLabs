using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal static class PapSafetyFingerprint
{
    internal static string Sample(Stream file,CancellationToken token)
    {
        var length=file.Length;var count=(int)Math.Min(4096,length);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("LalaLabs-PAP-sample-v1"u8);
        Span<byte> number=stackalloc byte[8];BinaryPrimitives.WriteInt64LittleEndian(number,length);hash.AppendData(number);
        var buffer=new byte[count];
        foreach(var offset in new[]{0L,(length-count)/2,length-count})
        {
            token.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt64LittleEndian(number,offset);hash.AppendData(number);
            BinaryPrimitives.WriteInt32LittleEndian(number,count);hash.AppendData(number[..4]);
            file.Position=offset;file.ReadExactly(buffer);hash.AppendData(buffer);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    internal static string Full(Stream file,CancellationToken token)
    {
        file.Position=0;using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];int read;
        while((read=file.Read(buffer))>0) {token.ThrowIfCancellationRequested();hash.AppendData(buffer,0,read);}
        token.ThrowIfCancellationRequested();return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

internal sealed class AnimationSafetyList
{
    internal sealed record Entry(string Id,long FileSize,string Fingerprint,string Sha256);
    private sealed record Document(int SchemaVersion,Entry[] Entries);
    private readonly Dictionary<long,Entry[]> entries;
    private readonly ConcurrentDictionary<(string Path,long Length,long Written),bool> cache=new();
    internal static readonly AnimationSafetyList Default=Load();
    internal AnimationSafetyList(IEnumerable<Entry> source)
    {
        var rows=source.ToArray();
        if(rows.Any(e=>string.IsNullOrWhiteSpace(e.Id)||e.FileSize<26||!ValidHash(e.Fingerprint)||!ValidHash(e.Sha256)))
            throw new InvalidDataException("Invalid animation safety list.");
        entries=rows.GroupBy(e=>e.FileSize).ToDictionary(g=>g.Key,g=>g.ToArray());
    }
    private static bool ValidHash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static AnimationSafetyList Load()
    {
        using var stream=typeof(AnimationSafetyList).Assembly.GetManifestResourceStream("LalaLabs.AnimationSafetyList.json")
            ?? throw new InvalidDataException("The animation safety list is unavailable.");
        var document=JsonSerializer.Deserialize<Document>(stream);
        if(document is not {SchemaVersion:1,Entries:not null}) throw new InvalidDataException("Unsupported animation safety list.");
        return new(document.Entries);
    }
    internal bool Matches(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info=new FileInfo(path);
        if(!info.Exists||!entries.TryGetValue(info.Length,out var candidates)) return false;
        var key=(info.FullName,info.Length,info.LastWriteTimeUtc.Ticks);
        if(cache.TryGetValue(key,out var result)) return result;
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length!=key.Item2) return false;
        var sample=PapSafetyFingerprint.Sample(file,token);
        var possible=candidates.Where(e=>e.Fingerprint.Equals(sample,StringComparison.OrdinalIgnoreCase)).ToArray();
        var full=possible.Length>0 ? PapSafetyFingerprint.Full(file,token) : null;
        var matched=full is not null && possible.Any(e=>e.Sha256.Equals(full,StringComparison.OrdinalIgnoreCase));
        if(cache.Count>8192) cache.Clear();
        cache[key]=matched;return matched;
    }
    internal void Apply(Review review,bool enabled,CancellationToken token,
        Func<TestOption,IReadOnlyDictionary<string,string>?>? originalRedirects=null)
    {
        var resolvedSources=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        foreach(var option in review.Session.Options)
        {
            var files=enabled?ModScanner.Files(review.Session,option):null;
            var originals=enabled?originalRedirects?.Invoke(option):null;
            foreach(var animation in option.Animations)
            {
                token.ThrowIfCancellationRequested();animation.SafetyBlocked=false;
                if(!enabled) continue;
                var sources=animation.Candidates.SelectMany(c=>c.SourceKeys.Select(k=>
                    originals?.GetValueOrDefault(k)??c.SourceFiles?.GetValueOrDefault(k)??files![k]?.ToString()))
                    .Concat(animation.TargetKeys.Select(k=>originals?.GetValueOrDefault(k)??files![k]?.ToString()))
                    .Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase);
                foreach(var source in sources)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if(!resolvedSources.TryGetValue(source!,out var resolved))
                            resolvedSources[source!]=resolved=SampleCollector.ResolveLocalPap(review.Session.Directory,source!);
                        if(resolved is not null && Matches(resolved,token))
                        {animation.SafetyBlocked=true;break;}
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException)
                    { resolvedSources[source!]=null; /* Normal conversion handles unreadable sources. */ }
                }
            }
        }
        review.SafetyBlockedCount=review.Rows.Where(r=>r.Animation.SafetyBlocked)
            .Select(r=>(r.Option.Id,Key:string.Join('|',r.Animation.TargetKeys.Select(ModScanner.LalaKey).Order(StringComparer.Ordinal))))
            .Distinct().Count();
    }
}
