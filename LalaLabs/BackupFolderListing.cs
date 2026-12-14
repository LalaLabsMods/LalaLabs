namespace LalaLabs;

internal sealed record BackupFolderListing(string? Path, string[] Folders, bool Empty, string? Error, bool Truncated = false)
{
    internal static BackupFolderListing Read(string? path, CancellationToken token, bool nearestExisting = false)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path)) return new(null, Directory.GetLogicalDrives(), false, null);
            if (!System.IO.Path.IsPathFullyQualified(path)) throw new IOException("Enter a full folder path, such as D:\\Backups.");
            path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
            if (nearestExisting)
                while (!Directory.Exists(path) && Directory.GetParent(path) is { } parent)
                { token.ThrowIfCancellationRequested(); path = parent.FullName; }
            RequireFolder(path);
            var folders = new List<string>();
            var empty = true;
            var truncated = false;
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                token.ThrowIfCancellationRequested();
                empty = false;
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) continue;
                if (folders.Count == 2000) { truncated = true; break; }
                folders.Add(entry);
            }
            return new(path, folders.Order(StringComparer.OrdinalIgnoreCase).ToArray(), empty, null, truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(path, [], false, ex.Message); }
    }
    private static void RequireFolder(string path)
    {
        if (!Directory.Exists(path)) throw new IOException("This folder is unavailable. Check its path or reconnect the drive.");
        for (var folder = new DirectoryInfo(path); folder is not null; folder = folder.Parent)
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked folders cannot be used for backup storage.");
    }
    internal static BackupFolderListing Create(string path, string name, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!System.IO.Path.IsPathFullyQualified(path)) throw new IOException("Enter a full folder path before creating a folder.");
            RequireFolder(path);
            name = name.Trim();
            if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0
                || name != System.IO.Path.GetFileName(name) || name.EndsWith('.') || name.EndsWith(' '))
                throw new IOException("Enter a valid name for the new folder.");
            var target = System.IO.Path.Combine(path, name);
            if (Directory.Exists(target) || File.Exists(target)) throw new IOException("A folder or file with that name already exists.");
            Directory.CreateDirectory(target);
            return Read(target, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(path, [], false, ex.Message); }
    }
}
