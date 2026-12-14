using System.Text;
using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal enum SavedModStatus { ExistingSupport, Converted }
internal enum SavedInstallState { New, Current, Original, Changed, RestorePending, BackupOnly, ManagedRestored, ReloadPending }
internal sealed record SavedModListing(SavedModStatus Status, bool BackupAvailable, bool Changed,bool PendingPreparation=false);

internal sealed partial class Backups(string configDirectory)
{
    private readonly object reviewGate = new();
    internal BackupStorage StorageLocations { get; } = new(configDirectory);
    internal Func<bool>? PmpBackupsEnabled { get; init; }
    internal Action<int, int>? PmpProgress { get; init; }
    internal string PmpDirectory => StorageLocations.DirectoryFor(true);

    internal string? EnsurePmp(ModEntry mod, CancellationToken token = default, int modCount = 1)
    {
        using var storageLease = StorageLocations.Enter();
        if (!PmpBackups.AllowedForRun(modCount)) return null;
        if (PmpBackupsEnabled?.Invoke() != true) return null;
        StorageLocations.RequireAvailable(true);
        token.ThrowIfCancellationRequested();
        var journal = Read(mod);
        RequireNoPendingRestore(mod);
        var originals = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var generated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (journal is not null)
        {
            ValidateGenerated(mod, journal);
            foreach (var file in journal.Files)
            {
                token.ThrowIfCancellationRequested();
                if (!file.ExpectedHashes.Contains(ModScanner.Hash(File.ReadAllBytes(ModFile(mod, file.Name)))))
                    throw new IOException("The mod changed outside LalaLabs. Restore or rescan it before creating an original PMP backup.");
                originals[file.Name] = file.Bytes;
            }
            foreach (var path in journal.Generated.Keys) generated.Add(path.Replace('\\', '/'));
        }
        return PmpBackups.Create(mod, PmpDirectory, originals, generated, token, PmpProgress);
    }
    internal sealed record Entry(string Id, int FileCount, bool RestorePending);
    internal sealed record SavedInstall(SavedInstallState State, Review? Review = null);

    private sealed class Journal
    {
        public string? ModName { get; set; }
        public string? ModDirectory { get; set; }
        public DateTime? CreatedUtc { get; set; }
        public int? AnimationCount { get; set; }
        public bool RequiresSelectiveRestore { get; set; }
        public List<OriginalFile> Files { get; set; } = [];
        public Dictionary<string, string> Generated { get; set; } = [];
        public bool RestorePending { get; set; }
    }
    private sealed record OriginalFile(string Name, byte[] Bytes, List<string> ExpectedHashes, byte[]? Applied = null,
        Dictionary<int,string[]>? OptionPaths = null, Dictionary<int,string[]>? AppliedOptionPaths = null,DateTime? AppliedUtc=null);

    internal string ConversionsDirectory => StorageLocations.DirectoryFor(false);
    private string Folder(ModEntry mod) => Path.Combine(ConversionsDirectory, ModScanner.Identity(mod.Directory));
    private string JournalPath(ModEntry mod) => Path.Combine(Folder(mod), "backup.json");
    private string ReviewPath(ModEntry mod) => Path.Combine(Folder(mod), "review.json");
    public bool HasBackup(ModEntry mod) { using var storageLease = StorageLocations.Enter(); return File.Exists(JournalPath(mod)); }
    public bool HasPendingRestore(ModEntry mod) { using var storageLease = StorageLocations.Enter(); return Read(mod)?.RestorePending == true || PendingTransaction(mod) is not null; }

    public Review? LoadReview(ModEntry mod)
    {
        using var storageLease = StorageLocations.Enter();
        return HasBackup(mod) ? ReadReview(mod) : null;
    }

    internal Review LoadPlaybackReview(ModEntry mod,CancellationToken token)
    {
        using var storageLease=StorageLocations.Enter();
        if(HasPendingRestore(mod)||PendingReloadTicket(mod) is not null||File.Exists(ManagedReceiptPath(mod)))
            throw new UserNoticeException("This mod was restored or has an unfinished operation. Open it in LalaLabs before using Quick Emotes.");
        var saved=ReadReview(mod)??throw new UserNoticeException("Open this mod in LalaLabs and add the animation to Quick Emotes again.");
        if(!PlaybackRedirects.DocumentsMatch(mod.Directory,ReviewDocuments(saved),token))
        {
            if(!TryRefreshRenamedReview(mod,saved,token))
                throw new UserNoticeException("This Quick Emote's mod changed. Open it in LalaLabs and update the slot.");
            saved=ReadReview(mod)??throw new IOException("The updated conversion could not be read.");
            if(!PlaybackRedirects.DocumentsMatch(mod.Directory,ReviewDocuments(saved),token))
                throw new UserNoticeException("The mod changed again. Open it in LalaLabs before using Quick Emotes.");
        }
        // Playback.Test validates the selected PAPs and their dependencies. Do
        // not hash every unrelated animation merely to launch one quick slot.
        return saved;
    }
    internal bool ReviewSavedAfter(ModEntry mod,DateTime time) { using var storageLease = StorageLocations.Enter(); return File.Exists(ReviewPath(mod)) && File.GetLastWriteTimeUtc(ReviewPath(mod)) > time; }

    public bool HasSavedInstall(ModEntry mod) { using var storageLease = StorageLocations.Enter(); return HasBackup(mod) || File.Exists(ReviewPath(mod)) || File.Exists(ManagedReceiptPath(mod)) || File.Exists(PendingReloadPath(mod)) || HasPendingRestore(mod); }

    internal Dictionary<int, IReadOnlyDictionary<string, string>> OriginalRedirects(ModEntry mod, Review review)
    {
        using var storageLease = StorageLocations.Enter();
        var result = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        var journal = Read(mod);
        var originals = journal?.Files.ToDictionary(file => file.Name,
            file => JsonData.Parse(Encoding.UTF8.GetString(file.Bytes)), StringComparer.OrdinalIgnoreCase);
        if (originals is null) return review.DuplicateOriginalRedirects.ToDictionary(p=>p.Key,p=>(IReadOnlyDictionary<string,string>)p.Value);
        foreach (var option in review.Session.Options)
        {
            var name = Path.GetFileName(review.Session.Documents[option.Document].Path);
            if (!originals.TryGetValue(name, out var root)) continue;
            System.Text.Json.Nodes.JsonNode? node = root;
            var originalPaths = journal?.Files.FirstOrDefault(f=>f.Name.Equals(name,StringComparison.OrdinalIgnoreCase))?.OptionPaths;
            foreach (var part in originalPaths?.GetValueOrDefault(option.Id) ?? option.NodePath)
            {
                if (node is System.Text.Json.Nodes.JsonArray array)
                    node = int.TryParse(part, out var index) && index >= 0 && index < array.Count ? array[index] : null;
                else node = (node as System.Text.Json.Nodes.JsonObject)?[part];
            }
            if ((node as System.Text.Json.Nodes.JsonObject)?["Files"] is System.Text.Json.Nodes.JsonObject files)
                result[option.Id] = files.Where(pair => pair.Value is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out _))
                    .ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<string>(), StringComparer.OrdinalIgnoreCase);
        }
        foreach(var (id, redirects) in review.DuplicateOriginalRedirects) result[id]=redirects;
        return result;
    }

    public SavedInstall InspectInstall(ModEntry mod, CancellationToken token)
    {
        using var storageLease = StorageLocations.Enter();
        var journal = Read(mod);
        if (HasPendingRestore(mod)) return new(SavedInstallState.RestorePending);
        if(PendingReloadTicket(mod) is not null)return new(SavedInstallState.ReloadPending);
        if(File.Exists(ManagedReceiptPath(mod)))return new(ManagedReceiptMatches(mod,token)?SavedInstallState.ManagedRestored:SavedInstallState.Changed);
        var review = ReadReview(mod);
        if (review is null)
            return new(journal is null ? SavedInstallState.New : SavedInstallState.BackupOnly);

        var expected = ReviewDocuments(review);
        if (PlaybackRedirects.DocumentsMatch(mod.Directory, expected, token))
        {
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var option in review.Session.Options)
                    PlaybackRedirects.VerifyAnimations(review.Session, option,
                        option.Animations.Where(ReviewTest.HasPlaybackMapping), hashes, token);
                return new(SavedInstallState.Current, review);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { return new(SavedInstallState.Changed); }
        }

        if (TryRefreshRenamedReview(mod, review, token))
            return InspectInstall(mod, token);

        if (journal is { Files.Count: > 0 })
        {
            foreach (var file in journal.Files)
            {
                var path = Path.Combine(mod.Directory, file.Name);
                if (!expected.ContainsKey(path)) return new(SavedInstallState.Changed);
                expected[path] = ModScanner.Hash(file.Bytes);
            }
            if (PlaybackRedirects.DocumentsMatch(mod.Directory, expected, token)
                && journal.Generated.Keys.All(relative => !File.Exists(GeneratedPath(mod, relative))))
                return new(SavedInstallState.Original);
        }
        return new(SavedInstallState.Changed);
    }

    public void DetachInstall(ModEntry mod, SavedInstallState state, CancellationToken token)
    {
        using var storageLease = StorageLocations.Enter();
        if (state is not (SavedInstallState.Original or SavedInstallState.Changed or SavedInstallState.ManagedRestored)
            || InspectInstall(mod, token).State != state)
            throw new IOException("The mod changed again. Reopen it to check the current files.");
        var folder = Folder(mod);
        if (((File.GetAttributes(ConversionsDirectory) | File.GetAttributes(folder)) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked backups cannot be moved.");

        if (state is SavedInstallState.Changed or SavedInstallState.ManagedRestored)
        {
            Directory.Move(folder, folder + "-" + Guid.NewGuid().ToString("N"));
            return;
        }

        File.Delete(JournalPath(mod));
        File.Delete(ReviewPath(mod));
    }

    public SavedModStatus? CurrentStatus(ModEntry mod, CancellationToken token)
    {
        using var storageLease = StorageLocations.Enter();
        try
        {
            var review = ReadReview(mod);
            return review is not null && (File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) == 0
                && PlaybackRedirects.DocumentsMatch(mod.Directory, ReviewDocuments(review), token)
                ? Status(review) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private sealed record ListingStamp(string Path, bool Exists, long Length, DateTime Written, DateTime Created, FileAttributes Attributes);
    private sealed record CachedListing(ListingStamp[] Metadata, ListingStamp[] Assets, SavedModListing? Value);
    private readonly object listingGate = new();
    private readonly Dictionary<string, CachedListing> listingCache = new(StringComparer.OrdinalIgnoreCase);

    private static ListingStamp StampListingFile(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new(path, true, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc, file.Attributes)
            : new(path, false, 0, default, default, default);
    }

    private ListingStamp[] ListingMetadata(ModEntry mod)
    {
        var folder = Folder(mod);
        return ModScanner.RedirectDocuments(mod.Directory).Append(mod.Directory).Append(folder)
        .Concat(new[] { "review.json", "backup.json", "managed-restore.json", "pending-reload.json", "restore-transaction.json" }
            .Select(name => Path.Combine(folder, name)))
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(path =>
        {
            // Directory identity/attributes matter, but directory timestamps also
            // change for unrelated files. Watch the relevant documents separately.
            if (path == mod.Directory || path == folder)
            {
                var directory = new DirectoryInfo(path);
                return directory.Exists ? new ListingStamp(path, true, 0, default, directory.CreationTimeUtc, directory.Attributes)
                    : new ListingStamp(path, false, 0, default, default, default);
            }
            return StampListingFile(path);
        }).ToArray();
    }

    public SavedModListing? Listing(ModEntry mod, CancellationToken token, bool force = false)
    {
        using var storageLease = StorageLocations.Enter();
        lock (listingGate)
        {
            token.ThrowIfCancellationRequested();
            var cacheKey = Path.GetFullPath(mod.Directory) + "\n" + Folder(mod);
            try
            {
                var metadata = ListingMetadata(mod);
                if (!force && listingCache.TryGetValue(cacheKey, out var cached) && cached.Metadata.SequenceEqual(metadata)
                    && cached.Assets.All(stamp => { token.ThrowIfCancellationRequested(); return StampListingFile(stamp.Path) == stamp; }))
                    return cached.Value;
                listingCache.Remove(cacheKey);
                var value = ListingUncached(mod, token, out var assets);
                // Do not publish a result if relevant inputs changed during the scan.
                if (metadata.SequenceEqual(ListingMetadata(mod)) && assets.All(stamp => StampListingFile(stamp.Path) == stamp))
                {
                    if (listingCache.Count >= 8192) listingCache.Clear();
                    listingCache[cacheKey] = new(metadata, assets, value);
                }
                return value;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { listingCache.Remove(cacheKey); return null; }
        }
    }

    private SavedModListing? ListingUncached(ModEntry mod, CancellationToken token, out ListingStamp[] assets)
    {
        assets = [];
        var hasBackup = HasBackup(mod);
        var backupAvailable = hasBackup && HasBackupEntries(mod, token);
        if(File.Exists(ManagedReceiptPath(mod)))
        {var restored=ManagedReceiptMatches(mod,token);return new(SavedModStatus.Converted,backupAvailable,!restored,PendingPreparation:restored);}
        var review = ReadReview(mod);
        if (review is null || Status(review) is not { } status
            || (File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) != 0)
            return hasBackup ? new(SavedModStatus.Converted, backupAvailable, true) : null;
        assets = review.Rows.Where(row => ReviewTest.HasPlaybackMapping(row.Animation)).SelectMany(row =>
        {
            var files = ModScanner.Files(review.Session, row.Option);
            return row.Animation.TargetKeys.Select(key => files[key]?.GetValue<string>()).OfType<string>();
        }).Select(path => Path.GetFullPath(Path.Combine(mod.Directory, path)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(StampListingFile).ToArray();
        var current = PlaybackRedirects.DocumentsMatch(mod.Directory, ReviewDocuments(review), token);
        if (!current && (status != SavedModStatus.Converted || !ContainsConvertedRedirect(mod, review, token)))
            return hasBackup ? new(status, backupAvailable, true) : null;
        return new(status, backupAvailable, !current || PreparedFilesChanged(mod, review, token),
            PreparationRecheck.Needed(review)||review.ExpressPartial);
    }

    private bool HasBackupEntries(ModEntry mod, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Listing is built on the browser worker and cached, never called from
        // row rendering. Count records without decoding backup byte arrays,
        // hashing PAPs or running a selective-restore inspection.
        using var stream = File.OpenRead(JournalPath(mod));
        if (File.Exists(Path.Combine(Folder(mod), "restore-transaction.json"))) return true;
        // A nonempty Files array normally appears in the first few hundred
        // bytes. Stop at its first entry instead of reading embedded backups.
        var prefix = new byte[(int)Math.Min(4096, stream.Length)];
        stream.ReadExactly(prefix);
        var reader = new Utf8JsonReader(prefix, isFinalBlock: false, state: default);
        var firstFile = false;
        string? property = null;
        while (reader.Read())
        {
            if (firstFile)
            {
                if (reader.TokenType == JsonTokenType.StartObject) return true;
                firstFile = false;
            }
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
                property = reader.GetString();
            else if (reader.CurrentDepth == 1)
            {
                if (property == "Files" && reader.TokenType == JsonTokenType.StartArray) firstFile = true;
                if (property == "RestorePending" && reader.TokenType == JsonTokenType.True) return true;
            }
            if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == 0) return false;
        }
        token.ThrowIfCancellationRequested();
        stream.Position = 0; // Older/unusually ordered metadata falls back to structural counting.
        using var metadata = JsonDocument.Parse(stream);
        var journal = metadata.RootElement;
        return journal.TryGetProperty("Files", out var files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0
            || journal.TryGetProperty("RestorePending", out var pending) && pending.ValueKind == JsonValueKind.True
            || File.Exists(Path.Combine(Folder(mod), "restore-transaction.json"));
    }

    private bool PreparedFilesChanged(ModEntry mod, Review review, CancellationToken token)
    {
        var savedAt = File.GetLastWriteTimeUtc(ReviewPath(mod));
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, animation) in review.Rows.Where(row => ReviewTest.HasPlaybackMapping(row.Animation)))
        {
            token.ThrowIfCancellationRequested();
            Dictionary<string,string> expected;
            try { expected = PlaybackRedirects.Expected(review.Session, option, [animation]); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException) { return true; }
            foreach (var relative in expected.Values)
            {
                var path = SampleCollector.ResolveLocalPap(mod.Directory, relative);
                if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return true;
                // Most outputs predate their saved review. Hash only files touched since then;
                // opening the mod still performs the full restore/test validation.
                if (File.GetLastWriteTimeUtc(path) <= savedAt) continue;
                try { PlaybackRedirects.VerifyAnimations(review.Session, option, [animation], hashes, token); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { return true; }
            }
        }
        return false;
    }

    private static bool ContainsConvertedRedirect(ModEntry mod, Review review, CancellationToken token)
    {
        var converted = review.Rows.SelectMany(row => row.Animation.GeneratedKeys.Select(key =>
            ModScanner.Normalize(key) + "\n" + ModScanner.Files(review.Session, row.Option)[key]?.ToString().Replace('\\', '/')))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ModScanner.RedirectDocuments(mod.Directory))
        {
            token.ThrowIfCancellationRequested();
            var pending = new Stack<System.Text.Json.Nodes.JsonNode>();
            using var reader = new StreamReader(new MemoryStream(ModScanner.ReadDocument(file)));
            pending.Push(JsonData.Parse(reader.ReadToEnd()));
            while (pending.TryPop(out var node))
            {
                if (node is System.Text.Json.Nodes.JsonObject obj)
                {
                    if (obj["Files"] is System.Text.Json.Nodes.JsonObject files
                        && files.Any(pair => converted.Contains(ModScanner.Normalize(pair.Key) + "\n" + pair.Value?.ToString().Replace('\\', '/')))) return true;
                    foreach (var child in obj.Select(pair => pair.Value).OfType<System.Text.Json.Nodes.JsonNode>()) pending.Push(child);
                }
                else if (node is System.Text.Json.Nodes.JsonArray array)
                    foreach (var child in array.OfType<System.Text.Json.Nodes.JsonNode>()) pending.Push(child);
            }
        }
        return false;
    }

    private Review? ReadReview(ModEntry mod)
    {
        if (!File.Exists(ReviewPath(mod))) return null;
        using var stream = File.OpenRead(ReviewPath(mod));
        var review = JsonSerializer.Deserialize<Review>(stream, JsonData.Options)
            ?? throw new InvalidDataException("The saved conversion could not be read.");
        if (!string.Equals(Path.GetFullPath(review.Session.Directory), mod.Directory, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The saved conversion belongs to a different mod folder.");
        FacialConversion.ResetMissingResidentMappings(review);
        return review;
    }

    private static Dictionary<string, string> ReviewDocuments(Review review) => review.Session.Documents
        .ToDictionary(document => document.Path, document => document.DiskHash, StringComparer.OrdinalIgnoreCase);

    private static SavedModStatus? Status(Review? review) => review?.Rows.Any(row => row.Animation.GeneratedKeys.Count > 0) == true
        ? SavedModStatus.Converted : review?.Rows.Any(row => row.Animation.ExistingTrial) == true ? SavedModStatus.ExistingSupport : null;

    public void SaveReview(ModEntry mod, Review review)
    {
        using var storageLease = StorageLocations.Enter();
        StorageLocations.RequireAvailable(false);
        lock (reviewGate)
        {
            Directory.CreateDirectory(Folder(mod));
            Storage.AtomicText(ReviewPath(mod), JsonSerializer.Serialize(review, SnapshotJson.Options));
        }
    }

    internal void SaveGenderLinks(ModEntry mod, int optionId, (int Id, bool? Linked, string? Notice)[] states)
    {
        using var storageLease = StorageLocations.Enter();
        lock (reviewGate)
        {
            var saved = ReadReview(mod);
            var option = saved?.Session.Options.SingleOrDefault(o => o.Id == optionId);
            if (saved is null || option is null) return;
            foreach (var state in states)
                if (option.Animations.SingleOrDefault(a => a.Id == state.Id) is { } animation)
                {
                    animation.LinkedGender = state.Linked;
                    animation.LinkedGenderNotice = state.Notice;
                }
            SaveReview(mod, saved);
        }
    }

    internal void SaveFeedback(ModEntry mod, int optionId, (int Id, string? Fingerprint, AnimationFeedback Feedback)[] results,
        int[]? exhaustedIds = null)
    {
        using var storageLease = StorageLocations.Enter();
        lock (reviewGate)
        {
            var saved = ReadReview(mod);
            var option = saved?.Session.Options.SingleOrDefault(option => option.Id == optionId);
            if (saved is null || option is null) return;
            foreach (var result in results)
            {
                var animation = option.Animations.SingleOrDefault(animation => animation.Id == result.Id);
                if (animation is not null && animation.PapContentFingerprint == result.Fingerprint)
                {
                    animation.Feedback = result.Feedback;
                    if (exhaustedIds?.Contains(result.Id) == true) animation.AlternativesExhausted = true;
                    if (result.Feedback == AnimationFeedback.Worked) animation.AlternativesExhausted = false;
                }
            }
            SaveReview(mod, saved);
        }
    }

    public IEnumerable<(string Id, SavedModStatus Status)> SavedResults(CancellationToken token)
    {
        using var storageLease = StorageLocations.Enter();
        foreach (var folder in BackupFolders())
        {
            token.ThrowIfCancellationRequested();
            var id = Path.GetFileName(folder);
            var path = Path.Combine(folder, "review.json");
            if (!File.Exists(path)) continue;

            Review? review;
            try { review = JsonSerializer.Deserialize<Review>(File.ReadAllText(path), JsonData.Options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { continue; }
            if (Status(review) is { } status) yield return (id, status);
        }
    }

    public Entry[] Inventory(CancellationToken token)
    {
        using var storageLease = StorageLocations.Enter();
        StorageLocations.RequireAvailable(false);
        var entries = new List<Entry>();
        foreach (var folder in BackupFolders(includeArchived: true))
        {
            token.ThrowIfCancellationRequested();
            var id = Path.GetFileName(folder);
            if (Inspect(id) is { } entry) entries.Add(entry);
        }
        return [.. entries];
    }

    public void Clear(Entry[] confirmed)
    {
        using var storageLease = StorageLocations.Enter();
        foreach (var entry in confirmed)
            if (entry.RestorePending || Inspect(entry.Id) != entry)
                throw new IOException("The backups changed. Review the updated count and try again.");

        foreach (var entry in confirmed)
            File.Delete(Path.Combine(ConversionsDirectory, entry.Id, "backup.json"));
    }

    private Entry? Inspect(string id)
    {
        if (!IsBackupFolder(id, includeArchived: true))
            throw new IOException("Invalid LalaLabs backup location.");
        var folder = Path.Combine(ConversionsDirectory, id);
        var path = Path.Combine(folder, "backup.json");
        if (!File.Exists(path)) return null;
        if (((File.GetAttributes(ConversionsDirectory) | File.GetAttributes(folder) | File.GetAttributes(path))
                & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked backups cannot be cleared.");
        using var file = File.OpenRead(path);
        var journal = JsonSerializer.Deserialize<Journal>(file, JsonData.Options)
            ?? throw new InvalidDataException("A mod backup could not be read.");
        // Testing existing support also creates a journal, even when no files were changed.
        var pending=journal.RestorePending||File.Exists(Path.Combine(folder,"restore-transaction.json"));
        return journal.Files.Count > 0 || journal.Generated.Count > 0 || pending
            ? new Entry(id, journal.Files.Count, pending) : null;
    }

    private static bool IsBackupFolder(string id, bool includeArchived) =>
        id.Length == 64 && id.All(Uri.IsHexDigit)
        || includeArchived && id.Length == 97 && id[64] == '-' && id[..64].All(Uri.IsHexDigit)
            && Guid.TryParseExact(id[65..], "N", out _);

    private IEnumerable<string> BackupFolders(bool includeArchived = false)
    {
        if (!Directory.Exists(ConversionsDirectory)
            || (File.GetAttributes(ConversionsDirectory) & FileAttributes.ReparsePoint) != 0) return [];
        return Directory.EnumerateDirectories(ConversionsDirectory, "*", new EnumerationOptions
            { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
            .Where(folder => IsBackupFolder(Path.GetFileName(folder), includeArchived));
    }

    public void Prepare(ModEntry mod, Conversion conversion, CancellationToken token = default, int modCount = 1)
    {
        using var storageLease = StorageLocations.Enter();
        StorageLocations.RequireAvailable(false);
        if (conversion.Review.PreparationPending) throw new UserNoticeException("Prepare the animation overview before backing up a conversion.");
        EnsurePmp(mod, token, modCount);
        var journal = Read(mod) ?? new();
        journal.ModName = mod.Name;
        journal.ModDirectory = mod.Directory;
        journal.CreatedUtc ??= DateTime.UtcNow;
        journal.AnimationCount=conversion.Review.Rows.Count(r=>r.Animation.GeneratedKeys.Count>0);
        RequireNoPendingRestore(mod);
        foreach (var document in conversion.Review.Session.Documents)
        {
            var name = Path.GetFileName(document.Path);
            ModScanner.ValidateRedirectFormat(document.Root, name);
            var file = ModFile(mod, name);
            if (!file.Equals(document.Path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("A mod document is outside the selected folder.");
            var bytes = ModScanner.ReadDocument(file);
            if (ModScanner.Hash(bytes) != document.DiskHash)
                throw new IOException("The mod changed after analysis. Scan it again before converting.");
            using var reader = new StreamReader(new MemoryStream(bytes));
            if (System.Text.Json.Nodes.JsonNode.DeepEquals(JsonData.Parse(reader.ReadToEnd()), document.Root)) continue;
            var original = journal.Files.SingleOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (original is null)
            {
                original = new(name, bytes, [document.DiskHash], OptionPaths: conversion.Review.Session.Options
                    .Where(o=>conversion.Review.Session.Documents[o.Document]==document).ToDictionary(o=>o.Id,o=>o.NodePath.ToArray()));
                journal.Files.Add(original);
            }
            else if (!original.ExpectedHashes.Contains(document.DiskHash))
                throw new IOException("A converted file was edited outside LalaLabs. Use a fresh copy of the mod before converting again.");
            var nextHash = ModScanner.Hash(Encoding.UTF8.GetBytes(document.Root.ToJsonString(JsonData.Options)));
            if (!original.ExpectedHashes.Contains(nextHash)) original.ExpectedHashes.Add(nextHash);
            journal.Files[journal.Files.IndexOf(original)] = original with
            {
                Applied = Encoding.UTF8.GetBytes(document.Root.ToJsonString(JsonData.Options)),
                AppliedUtc = DateTime.UtcNow,
                AppliedOptionPaths = conversion.Review.Session.Options.Where(o=>conversion.Review.Session.Documents[o.Document]==document)
                    .ToDictionary(o=>o.Id,o=>o.NodePath.ToArray())
            };
        }
        foreach (var relative in conversion.Writer.PreparedAssetPaths)
        {
            var asset = GeneratedPath(mod, relative);
            if (!File.Exists(asset)) journal.Generated.TryAdd(relative, AssetHash(Path.GetFileNameWithoutExtension(asset)));
        }
        Directory.CreateDirectory(Folder(mod));
        SaveJournal(mod, journal);
    }

    public void RestoreFiles(ModEntry mod)
    {
        using var storageLease = StorageLocations.Enter();
        if ((File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked mod folders cannot be restored.");
        var journal = Read(mod) ?? throw new UserNoticeException("This mod has no LalaLabs backup.");
        if(PendingTransaction(mod) is not null)throw new UserNoticeException("Use Manage backups to recover the interrupted restore first.");
        if(PendingReloadTicket(mod) is not null)throw new UserNoticeException("Reload the restored mod before restoring more files.");
        if(journal.RequiresSelectiveRestore)throw new UserNoticeException("This mod has renamed or reordered settings. Open it individually and use Manage backups to preserve those changes while restoring.");
        var originals = journal.Files.Select(entry =>
        {
            var path = ModFile(mod, entry.Name);
            var current = File.ReadAllBytes(path);
            var hash = ModScanner.Hash(current);
            if (!entry.ExpectedHashes.Contains(hash))
                throw new IOException($"{entry.Name} has changed since conversion. Restore paused to protect those edits.");
            return (Path: path, Current: current, Original: entry.Bytes, CurrentHash: hash, OriginalHash: ModScanner.Hash(entry.Bytes));
        }).ToArray();
        ValidateGenerated(mod, journal);

        journal.RestorePending = true;
        SaveJournal(mod, journal);
        var restored = new List<(string Path, byte[] Current, string OriginalHash)>();
        try
        {
            foreach (var file in originals)
            {
                if (file.CurrentHash == file.OriginalHash) continue;
                Storage.AtomicBytes(file.Path, file.Original, file.CurrentHash);
                restored.Add((file.Path, file.Current, file.OriginalHash));
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            foreach (var file in restored.AsEnumerable().Reverse())
                try
                {
                    Storage.AtomicBytes(file.Path, file.Current, file.OriginalHash);
                }
                catch (Exception rollback) { errors.Add(rollback); }
            if (errors.Count > 0)
                throw new IOException("Some original files could not be restored or rolled back. The backup is still available.",
                    new AggregateException(new[] { failure }.Concat(errors)));
            throw;
        }
    }

    public void FinishRestore(ModEntry mod)
    {
        using var storageLease = StorageLocations.Enter();
        if(PendingTransaction(mod) is not null)throw new UserNoticeException("Recover the interrupted restore before finishing another restore.");
        if ((File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked mod folders cannot be restored.");
        var journal = Read(mod) ?? throw new UserNoticeException("This mod has no LalaLabs backup.");
        if (!journal.RestorePending) throw new UserNoticeException("Restore the original mod files first.");
        foreach (var entry in journal.Files)
        {
            var path = ModFile(mod, entry.Name);
            Storage.EnsureModHash(path, File.ReadAllBytes(path), ModScanner.Hash(entry.Bytes));
        }
        var generated = ValidateGenerated(mod, journal);
        var referencedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ModScanner.RedirectDocuments(mod.Directory))
        {
            using var reader = new StreamReader(File.OpenRead(ModFile(mod, Path.GetFileName(document))));
            using var parsed = JsonDocument.Parse(reader.ReadToEnd(),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            CollectReferences(parsed.RootElement, referencedNames);
        }
        foreach (var path in generated)
            if (!referencedNames.Contains(Path.GetFileName(path))) File.Delete(path);
        var generatedFolder = Path.Combine(mod.Directory, "lalatrainer-all-mods");
        if (generated.Length > 0 && Directory.Exists(generatedFolder) && !Directory.EnumerateFileSystemEntries(generatedFolder).Any())
            Directory.Delete(generatedFolder);
        lock (reviewGate)
        {
            File.Delete(ReviewPath(mod));
            File.Delete(JournalPath(mod));
        }
    }

    private static void CollectReferences(JsonElement item, HashSet<string> names)
    {
        if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value
            && (ModScanner.Pap(value) || AutomaticConversion.VfxLibraryResourceExtension(Path.GetExtension(value))
                || AutomaticConversion.CopyAssetHash(Path.GetFileNameWithoutExtension(value.Replace('\\','/'))) is not null))
            names.Add(Path.GetFileName(value.Replace('\\', '/')));
        else if (item.ValueKind == JsonValueKind.Object)
            foreach (var property in item.EnumerateObject()) CollectReferences(property.Value, names);
        else if (item.ValueKind == JsonValueKind.Array)
            foreach (var element in item.EnumerateArray()) CollectReferences(element, names);
    }

    private static string[] ValidateGenerated(ModEntry mod, Journal journal)
    {
        var generated = new List<string>();
        foreach (var (relative, hash) in journal.Generated)
        {
            var path = GeneratedPath(mod, relative);
            if (!File.Exists(path)) continue;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                || PlaybackRedirects.HashFile(path, CancellationToken.None) != hash)
                throw new IOException("A generated PAP has changed since conversion. Restore paused to protect those edits.");
            generated.Add(path);
        }
        return [.. generated];
    }

    private void SaveJournal(ModEntry mod, Journal journal) =>
        Storage.AtomicText(JournalPath(mod), JsonSerializer.Serialize(journal, JsonData.Options));

    private Journal? Read(ModEntry mod) => HasBackup(mod) ? JsonSerializer.Deserialize<Journal>(
        File.ReadAllText(JournalPath(mod)), JsonData.Options) ?? throw new InvalidDataException("The backup could not be read.") : null;

    private static string ModFile(ModEntry mod, string name)
    {
        if (name != Path.GetFileName(name) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid mod document name.");
        var path = Path.Combine(mod.Directory, name);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked mod documents cannot be restored.");
        return path;
    }

    private static string GeneratedPath(ModEntry mod, string relative)
    {
        var name = Path.GetFileName(relative);
        var extension = Path.GetExtension(name);
        var hash = AssetHash(Path.GetFileNameWithoutExtension(name));
        var copy = AutomaticConversion.CopyAssetHash(Path.GetFileNameWithoutExtension(name)) is not null;
        if (relative != $"lalatrainer-all-mods/{name}" || !(copy ? AutomaticConversion.CopyExtension(extension) : extension==".pap" || AutomaticConversion.VfxLibraryResourceExtension(extension))
            || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new IOException("Invalid generated asset path.");
        var folder = Path.Combine(mod.Directory, "lalatrainer-all-mods");
        if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The generated PAP folder is linked.");
        return Path.Combine(folder, name);
    }

    private static string AssetHash(string stem) => AutomaticConversion.CopyAssetHash(stem) ?? (stem.StartsWith("c1101-", StringComparison.Ordinal)
        || stem.StartsWith("c1201-", StringComparison.Ordinal) ? stem[6..] : stem);
}
