namespace LalaTrainer.Core;

internal sealed partial class AutomaticConversion
{
    // Copies use a private namespace even for identical content. They still carry
    // the content hash so the normal backup journal can verify and remove them.
    internal string CopyOptionAsset(string relative, Guid scope)
    {
        cancellation.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(relative).ToLowerInvariant();
        if (!CopyExtension(extension)) throw new UserNoticeException("This option contains an unsupported file extension and cannot be duplicated safely.");
        var path = SampleCollector.ResolveLocalAsset(session.Directory, relative, extension);
        var bytes = Read(path);
        var hash = ModScanner.Hash(bytes);
        if(usedSources.TryGetValue(path,out var previous)&&previous!=hash)
            throw new UserNoticeException("A source file changed while duplicating this option. Reopen the mod and try again.");
        usedSources[path] = hash;
        var target = $"{AssetFolder}/copy-{scope:N}-{hash}{extension}";
        if (!pendingFiles.ContainsKey(target)) pendingFiles.Add(target, staging.Stage(bytes));
        return target;
    }

    internal static bool CopyExtension(string extension) => extension.Length is >= 2 and <= 13
        && extension[0] == '.' && extension.AsSpan(1).ToArray().All(char.IsAsciiLetterOrDigit);

    internal static string? CopyAssetHash(string stem) => stem.Length == 102 && stem.StartsWith("copy-", StringComparison.Ordinal)
        && stem[37] == '-' && Guid.TryParseExact(stem.Substring(5,32), "N", out _)
        && stem.AsSpan(38).ToArray().All(Uri.IsHexDigit) ? stem[38..] : null;
}
