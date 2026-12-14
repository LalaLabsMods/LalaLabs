using System.Text.Json;
using System.Text.Json.Nodes;
using LalaTrainer.Core;

namespace LalaLabs;

internal enum ExpressResult { Pending, Applied, Worked, Skipped, Unavailable }
internal sealed class ExpressEditConflictException(string message) : IOException(message);
internal sealed class ExpressCheckpointException(Exception cause)
    : IOException("Express results have not been saved. Your current results are retained; retry saving before continuing.", cause);
internal sealed class ExpressItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Option { get; set; }
    public int Animation { get; set; }
    public ExpressResult Result { get; set; }
    public bool Exhausted { get; set; }
    public long AppliedOrder { get; set; }
    public HashSet<int> FaceMethodsTried { get; set; } = [];
    public string? Error { get; set; }
    public List<ExpressPatch> Changes { get; set; } = [];
}
internal sealed class ExpressMod
{
    private ExpressItem[]? visibleItems;
    private Dictionary<(int, int), (TestOption Option, AnimationCase Animation)>? displayRows;
    internal (TestOption Option, AnimationCase Animation) DisplayRow(ExpressItem item) =>
        (displayRows ??= Review.Rows.ToDictionary(row => (row.Option.Id, row.Animation.Id)))[(item.Option, item.Animation)];
    [System.Text.Json.Serialization.JsonIgnore]
    internal ExpressItem[] VisibleItems => visibleItems ??= FilterItems();
    private ExpressItem[] FilterItems()
    {
        var blocked=Review.Rows.Where(r=>r.Animation.SafetyBlocked).Select(r=>(r.Option.Id,r.Animation.Id)).ToHashSet();
        return Items.Where(i=>!blocked.Contains((i.Option,i.Animation))).ToArray();
    }
    internal void InvalidateSafety() { visibleItems=null; displayRows=null; }
    public ModEntry Mod { get; set; } = null!;
    public Review Review { get; set; } = new();
    public List<ExpressItem> Items { get; set; } = [];
    public string? Error { get; set; }
}
internal sealed class ExpressQueue
{
    public int Version { get; set; } = 3;
    public string JournalId { get; set; } = Guid.NewGuid().ToString("N");
    public string? PreviousJournalId { get; set; }
    public long JournalSequence { get; set; }
    public string Root { get; set; } = "";
    public bool IncludeExisting { get; set; }
    public List<string> Folders { get; set; } = [];
    public List<ExpressMod> Mods { get; set; } = [];
    public int? PmpModCount { get; set; }
    public string? Focus { get; set; }
    public ExpressTransaction? Transaction { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<(ExpressMod Mod, ExpressItem Item)> Rows => RowArray;
    [System.Text.Json.Serialization.JsonIgnore]
    internal IEnumerable<(ExpressMod Mod, ExpressItem Item)> OwnedRows => Mods.SelectMany(mod => mod.Items.Select(item => (mod, item)));
    private (ExpressMod Mod, ExpressItem Item)[]? rowArray;
    private Dictionary<string, int>? rowIndices;
    private (int Worked, int Remaining, int Errors)? statistics;
    [System.Text.Json.Serialization.JsonIgnore]
    internal (ExpressMod Mod, ExpressItem Item)[] RowArray => rowArray ??= Mods.SelectMany(mod => mod.VisibleItems.Select(item => (mod, item))).ToArray();
    internal int IndexOf(string? id) => id is not null && (rowIndices ??= RowArray.Select((row, i) => (row.Item.Id, i)).ToDictionary(e => e.Id, e => e.i)).TryGetValue(id, out var index) ? index : -1;
    internal (ExpressMod Mod, ExpressItem Item) Find(string id)
    {
        if(IndexOf(id) is var index && index>=0) return RowArray[index];
        // Hidden rows still own revert journals and must remain addressable for cleanup.
        foreach(var mod in Mods)
            if(mod.Items.FirstOrDefault(i=>i.Id==id) is {} item) return (mod,item);
        throw new InvalidOperationException("The Express animation could not be found.");
    }
    internal (int Worked, int Remaining, int Errors) Statistics => statistics ??= (RowArray.Count(r => r.Item.Result == ExpressResult.Worked),
        RowArray.Count(r => r.Item.Result is ExpressResult.Pending or ExpressResult.Applied), Mods.Count(m => m.Error is not null) + RowArray.Count(r => r.Item.Result == ExpressResult.Unavailable));
    internal void Invalidate() { rowArray = null; rowIndices = null; statistics = null; foreach(var mod in Mods) mod.InvalidateSafety(); }
    internal void Advance() { Invalidate(); Focus = Rows.FirstOrDefault(row => row.Item.Result is ExpressResult.Pending or ExpressResult.Applied).Item?.Id; }
}
internal sealed record ExpressRedirect(int Option, string Key, string? Before, string? After);
internal sealed record ExpressBoneState(int Option, int Id, AnimationCase Before, AnimationCase After, AnimationReport BeforeReport, AnimationReport AfterReport);
internal sealed class ExpressPatch
{
    public List<ExpressRedirect> Redirects { get; set; } = [];
    public List<ExpressBoneState> Animations { get; set; } = [];
}
internal sealed class ExpressTransaction
{
    public string Item { get; set; } = "";
    public Review Before { get; set; } = new();
    public ExpressItem Previous { get; set; } = new();
}
internal sealed record ExpressPrepared(string Item, Review Before, Conversion Conversion);

// Queue files contain results and reversible redirect edits, never staged PAP payloads.
internal sealed partial class ExpressStore(string config, bool sessionOnly = false, bool recoveryLedger = false)
{
    internal readonly System.Collections.Concurrent.ConcurrentQueue<ModEntry> PendingReloads = new();
    private string FilePath => Path.Combine(config, sessionOnly||recoveryLedger?"express-edit-recovery.json":"express-queue.json");
    private ExpressQueue? sessionSnapshot;
    internal bool Exists => sessionOnly ? sessionSnapshot is not null : File.Exists(FilePath);
    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, SnapshotJson.Options), JsonData.Options)!;
    private static string Encode<T>(T value) => JsonSerializer.Serialize(value, JsonData.Options);
    internal void Save(ExpressQueue queue)
    {
        lock (journalGate)
        {
            queue.Invalidate();
            queue.Version = 3;
            if(sessionOnly){sessionSnapshot=queue;return;}
            Directory.CreateDirectory(config);
            var priorJournal = checkpointJournalId;
            if (priorJournal is null && Exists)
            {
                using var previous = JsonDocument.Parse(File.ReadAllText(FilePath));
                var header = previous.RootElement.TryGetProperty("Queue", out var indexed) ? indexed : previous.RootElement;
                if (header.TryGetProperty("JournalId", out var id)) priorJournal = id.GetString();
            }
            if (priorJournal is not null && priorJournal != queue.JournalId) queue.PreviousJournalId = priorJournal;
            SaveCheckpoint(queue);
            // The sequence is in the atomic checkpoint before journal removal.
            // A crash between these operations merely replays/skips old entries.
            File.Delete(JournalPath);
            Remember(queue);
        }
    }
    internal ExpressQueue? Load(string? currentRoot = null, Action<ModEntry>? beforeLegacyRestore = null,bool publishRecoveredReviews=true)
    {
        if (!Exists) return null;
        ExpressQueue queue;
        queue = sessionOnly ? Copy(sessionSnapshot!) : LoadCheckpoint();
        if(!publishRecoveredReviews&&currentRoot is not null&&!string.Equals(currentRoot,queue.Root,StringComparison.OrdinalIgnoreCase))
            throw new UserNoticeException("The interrupted Express changes belong to another Penumbra folder. Switch back to recover them first.");
        if (queue.Version is not (1 or 2 or 3)) throw new IOException("This Express queue requires a different plugin version.");
        var legacy = queue.Version == 1;
        queue.PmpModCount ??= queue.Mods.Count;
        ValidateLocations(queue);
        var replayed = !sessionOnly && ReplayJournal(queue);
        ValidateLocations(queue);
        if (queue.Transaction is { } pending)
        {
            var row = Find(queue, pending.Item);
            if (row.Mod.Mod.IsMissing())
            {
                queue.Mods.Remove(row.Mod);
            }
            else if (DocumentsEqual(row.Mod.Review)&&(!sessionOnly||recoveryBegins.Contains(pending.Item)))
            {
                RefreshHashes(row.Mod.Review);
                if(sessionOnly){CompleteChange(queue,pending.Item);queue.Transaction=null;}
                if(publishRecoveredReviews)new Backups(config).SaveReview(row.Mod.Mod, row.Mod.Review);
            }
            else if (DocumentsEqual(pending.Before))
            {
                row.Mod.Review = pending.Before;
                row.Mod.Items[row.Mod.Items.IndexOf(row.Item)] = pending.Previous;
                if(sessionOnly)
                {
                    if(recoveryItems.Contains(pending.Item))Append(queue,new(){Kind="Abort",Item=pending.Item,State=Copy(pending.Previous)});
                    recoveryBegins.Remove(pending.Item);
                    queue.Transaction=null;
                }
            }
            else throw new IOException("An interrupted Express change needs review. Open the affected mod individually before resuming.");
            queue.Transaction = null;
            Save(queue);
        }
        // Earlier versions could apply lip syncs in Express. Reverse their
        // unconfirmed patches through the same journal before dropping the rows.
        Remember(queue);
        foreach (var row in queue.OwnedRows.Where(row => Animation(row.Mod, row.Item).Animation.IsLipSync
            && row.Item.Result != ExpressResult.Worked && row.Item.Changes.Count > 0)
            .OrderByDescending(row => row.Item.AppliedOrder).ToArray())
        {
            if(!publishRecoveredReviews)continue;
            if (row.Mod.Mod.IsMissing()) continue;
            // Opening Express after switching Penumbra folders must not mutate
            // an old installation before the active root/readiness is checked.
            if (currentRoot is not null && !string.Equals(currentRoot, queue.Root, StringComparison.OrdinalIgnoreCase)) continue;
            Skip(queue, row.Item.Id, new Backups(config), CancellationToken.None, () => beforeLegacyRestore?.Invoke(row.Mod.Mod));
            PendingReloads.Enqueue(row.Mod.Mod);
        }
        if (ExcludeLipSyncs(queue)) Save(queue);
        if (replayed)
        {
            var backups = new Backups(config);
            foreach (var mod in queue.Mods.Where(m => m.Error is null && !m.Mod.IsMissing()
                && (m.Items.Any(i => i.Result is ExpressResult.Applied or ExpressResult.Worked) || backups.HasSavedInstall(m.Mod))))
                if(publishRecoveredReviews&&DocumentsEqual(mod.Review))backups.SaveReview(mod.Mod, mod.Review);
            Save(queue);
        }
        else if (legacy) Save(queue);
        return queue;
    }
    private static void ValidateLocations(ExpressQueue queue)
    {
        foreach (var mod in queue.Mods)
        {
            var expected = Path.GetFullPath(Path.Combine(queue.Root, mod.Mod.Key));
            if (mod.Mod.Key != Path.GetFileName(mod.Mod.Key) || !string.Equals(expected, mod.Mod.Directory, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(expected, mod.Review.Session.Directory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("An Express queue mod has an invalid location.");
            foreach (var document in mod.Review.Session.Documents)
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(document.Path)), expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("An Express queue document is outside its mod.");
        }
    }
    internal static bool ExcludeLipSyncs(ExpressQueue queue)
    {
        queue.Invalidate();
        var changed = false;
        foreach (var mod in queue.Mods)
            changed |= mod.Items.RemoveAll(item => Animation(mod, item).Animation.IsLipSync
                && (item.Result == ExpressResult.Worked || item.Changes.Count == 0)) > 0;
        changed |= queue.Mods.RemoveAll(mod => mod.Items.Count == 0 && mod.Error is null) > 0;
        if (changed && !queue.Rows.Any(row => row.Item.Id == queue.Focus)) queue.Advance();
        return changed;
    }
    internal static (ExpressMod Mod, ExpressItem Item) Find(ExpressQueue queue, string id) => queue.Find(id);
    internal static (TestOption Option, AnimationCase Animation) Animation(ExpressMod mod, ExpressItem item)
    {
        var option = mod.Review.Session.Options.Single(option => option.Id == item.Option);
        return (option, option.Animations.Single(animation => animation.Id == item.Animation));
    }
    internal static bool AlreadyConverted(Review review) => review.Rows.Any(row => row.Animation.GeneratedKeys.Count > 0);
    // These are virtual Penumbra paths, not Windows paths: backslashes belong to names.
    internal static string SortingFolder(string modPath)
    {
        var slash = modPath.LastIndexOf('/');
        return slash < 0 ? "" : modPath[..slash].Trim('/');
    }
    internal static string[] FolderNames(IEnumerable<string> paths) => paths.Where(path => !string.IsNullOrWhiteSpace(path))
        .SelectMany(path =>
        {
            var parts = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return Enumerable.Range(1, parts.Length).Select(count => string.Join('/', parts.Take(count)));
        }).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    internal static bool InFolders(string path, IEnumerable<string> folders) => folders.Any(folder => folder.Length > 0
        && (path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)));

    internal static List<ExpressItem> Items(Review review, bool includeExisting) => review.Rows
        .Where(row => !row.Animation.IsLipSync)
        .Where(row=>row.Animation.GeneratedKeys.Count==0||review.RecheckedPreparations.Contains((row.Option.Id,row.Animation.Id)))
        .Where(row => ExpressGender(review, row.Animation))
        .Where(row => row.Animation.DisabledLalafell is null && !row.Animation.ConversionSkipped && (includeExisting || !row.Animation.HadExistingLala)
            && row.Animation.Feedback != AnimationFeedback.Worked
            && (row.Animation.HadExistingLala || row.Animation.Candidates.Count > 0))
        .Select(row => new ExpressItem { Option = row.Option.Id, Animation = row.Animation.Id }).ToList();

    internal static bool ExpressGender(Review review, AnimationCase animation) => LalafellVersions.Enabled(review.Session, animation)
        && (animation.Gender == LalafellGender.Shared || animation.Gender == review.Session.GenderSettings?.Default);

    private static string Identity(Review review, TestOption option, AnimationCase animation) =>
        Path.GetFileName(review.Session.Documents[option.Document].Path) + "\n" + string.Join('/', option.NodePath)
        + "\n" + option.Label + "\n" + animation.Destination + "\n" + animation.Gender;

    internal static ExpressMod Reconcile(ExpressMod previous, Review fresh, bool includeExisting, CancellationToken token)
    {
        var old = previous.Items.Select(item => (Item: item, Row: Animation(previous, item)))
            .GroupBy(entry => Identity(previous.Review, entry.Row.Option, entry.Row.Animation))
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var result = new ExpressMod { Mod = previous.Mod, Review = fresh };
        // Hidden rows still own installed changes. Reconcile their recovery
        // identity before display/gender filters have a chance to discard them.
        foreach (var item in previous.Items.Where(i => i.Result != ExpressResult.Worked && i.Changes.Count > 0))
        {
            var oldRow = Animation(previous, item);
            var candidates = fresh.Rows.Where(r => Identity(fresh, r.Option, r.Animation)
                == Identity(previous.Review, oldRow.Option, oldRow.Animation)).ToArray();
            if (candidates.Length != 1) throw new IOException("An unconfirmed Express animation's recovery identity changed. Review the mod individually before resuming.");
            if (candidates[0].Animation.SafetyBlocked || !ExpressGender(fresh, candidates[0].Animation))
            {
                if (candidates[0].Option.Id != item.Option || candidates[0].Animation.Id != item.Animation)
                    throw new IOException("A hidden Express animation's recovery IDs changed. Review the mod individually before resuming.");
                foreach (var redirect in item.Changes.SelectMany(p => p.Redirects).GroupBy(r => (r.Option, r.Key)).Select(g => g.Last()))
                {
                    var owner = fresh.Session.Options.SingleOrDefault(o => o.Id == redirect.Option);
                    if (owner is null || ModScanner.Files(fresh.Session, owner)[redirect.Key]?.ToString() != redirect.After)
                        throw new IOException("A hidden Express redirect changed. Its recovery record has been preserved.");
                }
                var retained = Copy(oldRow.Animation);
                retained.SafetyBlocked = candidates[0].Animation.SafetyBlocked;
                candidates[0].Option.Animations[candidates[0].Option.Animations.IndexOf(candidates[0].Animation)] = retained;
                var history = fresh.History.Single(h => h.OptionId == item.Option);
                history.Animations[history.Animations.FindIndex(a => a.AnimationId == item.Animation)] =
                    Copy(previous.Review.History.Single(h => h.OptionId == item.Option).Animations.Single(a => a.AnimationId == item.Animation));
                result.Items.Add(Copy(item));
            }
        }
        foreach (var (option, animation) in fresh.Rows.ToArray())
        {
            if (animation.IsLipSync || !ExpressGender(fresh, animation)) continue;
            token.ThrowIfCancellationRequested();
            var matches = old.GetValueOrDefault(Identity(fresh, option, animation)) ?? [];
            var prior = matches.Length == 1 ? matches[0].Item : null;
            var oldAnimation = matches.Length == 1 ? matches[0].Row.Animation : null;
            if (prior is { Result: ExpressResult.Worked or ExpressResult.Applied } && oldAnimation is not null)
            {
                var verified = false;
                try
                {
                    if (oldAnimation.TargetKeys.ToHashSet().SetEquals(animation.TargetKeys))
                    {
                        PlaybackRedirects.VerifyAnimations(fresh.Session, option, [oldAnimation], new(StringComparer.OrdinalIgnoreCase), token);
                        verified = true;
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }
                if (verified)
                {
                    if (prior.Result == ExpressResult.Applied)
                    {
                        // Revert records address option and animation IDs. Do not guess after a structural edit.
                        foreach (var change in prior.Changes.SelectMany(patch => patch.Animations))
                        {
                            var priorOption = previous.Review.Session.Options.Single(o => o.Id == change.Option);
                            var currentOption = fresh.Session.Options.SingleOrDefault(o => o.Id == change.Option);
                            if (currentOption is null || currentOption.Label != priorOption.Label
                                || currentOption.Animations.All(a => a.Id != change.Id))
                                throw new IOException("This mod's options changed while an Express conversion was unconfirmed. Review it individually before resuming.");
                        }
                        foreach (var redirect in prior.Changes.SelectMany(patch => patch.Redirects).GroupBy(change => (change.Option, change.Key)).Select(group => group.Last()))
                        {
                            var currentOption = fresh.Session.Options.Single(o => o.Id == redirect.Option);
                            if (ModScanner.Files(fresh.Session, currentOption)[redirect.Key]?.ToString() != redirect.After)
                                throw new IOException("An unconfirmed Express redirect changed. Review this mod individually before resuming.");
                        }
                    }
                    var retained = Copy(oldAnimation);
                    retained.SafetyBlocked=animation.SafetyBlocked;
                    retained.Id = animation.Id;
                    option.Animations[option.Animations.IndexOf(animation)] = retained;
                    var history = fresh.History.Single(h => h.OptionId == option.Id);
                    var report = Copy(previous.Review.History.Single(h => h.OptionId == prior.Option).Animations.Single(a => a.AnimationId == prior.Animation));
                    report.AnimationId = retained.Id;
                    history.Animations[history.Animations.FindIndex(a => a.AnimationId == retained.Id)] = report;
                    var item = Copy(prior);
                    item.Option = option.Id;
                    item.Animation = retained.Id;
                    result.Items.Add(item);
                    continue;
                }
                if (prior.Result == ExpressResult.Applied && prior.Changes.SelectMany(patch => patch.Redirects).Any(change =>
                    fresh.Session.Options.Any(o => o.Id == change.Option && ModScanner.Files(fresh.Session, o)[change.Key]?.ToString() == change.After)))
                    throw new IOException("An unconfirmed Express animation changed. Its revert information has been kept; review this mod individually.");
            }
            if (animation.DisabledLalafell is null && (prior is not null || includeExisting || !animation.HadExistingLala)
                && (animation.HadExistingLala || animation.Candidates.Count > 0))
                result.Items.Add(new() { Option = option.Id, Animation = animation.Id });
        }
        foreach (var change in result.Items.Where(item => item.Result == ExpressResult.Applied)
            .SelectMany(item => item.Changes).SelectMany(patch => patch.Animations).DistinctBy(change => (change.Option, change.Id)))
        {
            var option = fresh.Session.Options.Single(o => o.Id == change.Option);
            var sourceOption = previous.Review.Session.Options.Single(o => o.Id == change.Option);
            var source = sourceOption.Animations.Single(a => a.Id == change.Id);
            var current = option.Animations.Single(a => a.Id == change.Id);
            if (Identity(fresh, option, current) != Identity(previous.Review, sourceOption, source))
                throw new IOException("An Express dependency changed. Review this mod individually before resuming.");
            PlaybackRedirects.VerifyAnimations(fresh.Session, option, [source], new(StringComparer.OrdinalIgnoreCase), token);
            var restored=Copy(source);restored.SafetyBlocked=current.SafetyBlocked;
            option.Animations[option.Animations.IndexOf(current)] = restored;
            var history = fresh.History.Single(h => h.OptionId == option.Id);
            history.Animations[history.Animations.FindIndex(a => a.AnimationId == source.Id)] =
                Copy(previous.Review.History.Single(h => h.OptionId == option.Id).Animations.Single(a => a.AnimationId == source.Id));
        }
        return result;
    }
    internal static ExpressPatch Difference(Review before, Review after)
    {
        var patch = new ExpressPatch();
        foreach (var option in after.Session.Options)
        {
            var prior = before.Session.Options.Single(item => item.Id == option.Id);
            var a = ModScanner.Files(before.Session, prior);
            var b = ModScanner.Files(after.Session, option);
            foreach (var key in a.Select(pair => pair.Key).Union(b.Select(pair => pair.Key)))
                if (a[key]?.ToString() != b[key]?.ToString()) patch.Redirects.Add(new(option.Id, key, a[key]?.ToString(), b[key]?.ToString()));
            foreach (var animation in option.Animations)
            {
                var old = prior.Animations.Single(item => item.Id == animation.Id);
                if (Encode(old) == Encode(animation)) continue;
                patch.Animations.Add(new(option.Id, animation.Id, Copy(old), Copy(animation),
                    Copy(before.History.Single(h => h.OptionId == option.Id).Animations.Single(h => h.AnimationId == animation.Id)),
                    Copy(after.History.Single(h => h.OptionId == option.Id).Animations.Single(h => h.AnimationId == animation.Id))));
            }
        }
        return patch;
    }
    internal static Review Merge(Review current, ExpressPatch patch, bool reverse = false)
    {
        var review = Copy(current);
        foreach (var redirect in patch.Redirects)
        {
            var option = review.Session.Options.Single(option => option.Id == redirect.Option);
            var files = ModScanner.Files(review.Session, option);
            var expected = reverse ? redirect.After : redirect.Before;
            var replacement = reverse ? redirect.Before : redirect.After;
            if (files[redirect.Key]?.ToString() != expected)
                throw new ExpressEditConflictException("This animation changed after preparation. Its existing changes have been preserved; prepare it again.");
            if (replacement is null) files.Remove(redirect.Key);
            else files[redirect.Key] = replacement;
        }
        foreach (var change in patch.Animations)
        {
            var option = review.Session.Options.Single(option => option.Id == change.Option);
            var index = option.Animations.FindIndex(animation => animation.Id == change.Id);
            var expected = Copy(reverse ? change.After : change.Before);
            var actual = Copy(option.Animations[index]);
            actual.Feedback = expected.Feedback;
            var safetyBlocked = actual.SafetyBlocked;
            actual.SafetyBlocked = expected.SafetyBlocked;
            // Playback adds evidence without changing the installed animation.
            // It must neither invalidate a revert nor be erased by one.
            var evidence = actual.CrashPrevention;
            actual.CrashPrevention = expected.CrashPrevention;
            if (Encode(actual) != Encode(expected))
                throw new ExpressEditConflictException("Another animation edit depends on these changes. The existing edits have been preserved.");
            var replacement = Copy(reverse ? change.Before : change.After);
            replacement.SafetyBlocked = safetyBlocked;
            replacement.CrashPrevention = evidence.Concat(replacement.CrashPrevention).Distinct().TakeLast(128).ToList();
            option.Animations[index] = replacement;
            var history = review.History.Single(item => item.OptionId == change.Option);
            var report = history.Animations.FindIndex(item => item.AnimationId == change.Id);
            history.Animations[report] = Copy(reverse ? change.BeforeReport : change.AfterReport);
        }
        return review;
    }
    internal ExpressQueue Commit(ExpressQueue queue, string id, ExpressPrepared prepared, Backups backups,
        CancellationToken token, Action beforeWrite, Action<ModEntry> record)
    {
        var (mod, item) = Find(queue, id);
        if(Animation(mod,item).Animation.SafetyBlocked) throw new UserNoticeException("This animation is blocked by the safety list.");
        var patch = Difference(prepared.Before, prepared.Conversion.Review);
        var blocked = mod.Review.Rows.Where(r => r.Animation.SafetyBlocked).ToArray();
        if(patch.Animations.Any(change=>blocked.Any(r=>r.Option.Id==change.Option && r.Animation.Id==change.Id))
            || patch.Redirects.Any(change => blocked.Any(r => r.Option.Id == change.Option
                && r.Animation.TargetKeys.Concat(r.Animation.Candidates.SelectMany(c => c.SourceKeys))
                    .Any(key => ModScanner.Normalize(key) == ModScanner.Normalize(change.Key)))))
            throw new UserNoticeException("This conversion would change an animation blocked by the safety list.");
        // Lip-track routing can touch a supporting body animation. Keep a separately confirmed
        // item's result, including when this buffered preparation predates that confirmation.
        for (var index = 0; index < patch.Animations.Count; index++)
        {
            var change = patch.Animations[index];
            if (change.Option == item.Option && change.Id == item.Animation) continue;
            var current = mod.Review.Session.Options.Single(o => o.Id == change.Option).Animations.Single(a => a.Id == change.Id);
            if (current.Feedback != AnimationFeedback.Worked) continue;
            var primary = Animation(mod, item).Animation;
            // An explicitly linked gender counterpart was deliberately edited,
            // so it needs its own playback check again. Other confirmed support
            // animations retain their existing feedback as before.
            if (change.Option == item.Option && primary.LinkedGender == true && change.After.LinkedGender == true
                && primary.VersionFamily != 0 && change.After.VersionFamily == primary.VersionFamily
                && change.After.Gender != primary.Gender) continue;
            var before = Copy(change.Before);
            var after = Copy(change.After);
            before.Feedback = after.Feedback = AnimationFeedback.Worked;
            patch.Animations[index] = change with { Before = before, After = after };
        }
        var review = Merge(mod.Review, patch);
        review.ExpressPartial = review.Rows.Any(row => !ReviewTest.HasPlaybackMapping(row.Animation)
            && row.Animation.DisabledLalafell is null && row.Animation.BlockReason is null);
        // Preserve per-animation retry history without replacing another item's reports.
        foreach (var history in prepared.Conversion.Review.History)
        {
            var old = prepared.Before.History.Single(h => h.OptionId == history.OptionId);
            review.History.Single(h => h.OptionId == history.OptionId).Attempts.AddRange(Copy(history.Attempts.Skip(old.Attempts.Count).ToList()));
        }
        review.Session.Round = Math.Max(review.Session.Round, prepared.Conversion.Review.Session.Round);
        using var writer = new AutomaticConversion(review.Session, token);
        var conversion = new Conversion(review, writer);
        conversion.Writer.ImportStaged(prepared.Conversion.Writer);
        backups.Prepare(mod.Mod, conversion, token, queue.PmpModCount ?? queue.Mods.Count);
        queue.Transaction = new() { Item = id, Before = mod.Review, Previous = Copy(item) };
        mod.Review = review;
        item.Changes.Add(patch);
        item.Result = ExpressResult.Applied;
        item.AppliedOrder = queue.Rows.Max(row => row.Item.AppliedOrder) + 1;
        item.Error = null;
        BeginChange(queue); // Durable inverse patch before any installed file changes.
        var changed = conversion.Writer.Write(beforeWrite);
        CompleteChange(queue, id);
        queue.Transaction = null;
        if (changed) record(mod.Mod);
        return queue;
    }
    internal ExpressQueue Skip(ExpressQueue queue, string id, Backups backups, CancellationToken token, Action beforeWrite,
        bool? restart = null)
    {
        var (mod, item) = Find(queue, id);
        if (item.Result == ExpressResult.Worked) return queue;
        var restored = mod.Review;
        foreach (var patch in item.Changes.AsEnumerable().Reverse()) restored = Merge(restored, patch, reverse: true);
        if (restart is { } retry)
        {
            restored = Copy(restored);
            var option = restored.Session.Options.Single(o => o.Id == item.Option);
            RetryResolution.Reset(restored, option, option.Animations.Single(a => a.Id == item.Animation), retry);
        }
        restored.ExpressPartial = restored.Rows.Any(row => !ReviewTest.HasPlaybackMapping(row.Animation)
            && row.Animation.DisabledLalafell is null && row.Animation.BlockReason is null);
        if (item.Changes.Count > 0)
        {
            using var writer = new AutomaticConversion(restored.Session, token);
            var conversion = new Conversion(restored, writer);
            backups.Prepare(mod.Mod, conversion, token, queue.PmpModCount ?? queue.Mods.Count);
            queue.Transaction = new() { Item = id, Before = mod.Review, Previous = Copy(item) };
            mod.Review = restored;
            item.Result = restart == true ? ExpressResult.Pending : ExpressResult.Skipped;
            item.Changes.Clear();
            if (restart is not null)
            {
                item.Exhausted = false;
                item.FaceMethodsTried.Clear();
            }
            BeginChange(queue);
            conversion.Writer.Write(beforeWrite);
            CompleteChange(queue, id);
            queue.Transaction = null;
        }
        mod.Review = restored;
        item.Result = restart == true ? ExpressResult.Pending : ExpressResult.Skipped;
        if (restart is not null)
        {
            item.Exhausted = false;
            item.FaceMethodsTried.Clear();
        }
        item.Error = null;
        queue.Advance();
        if (restart == true) queue.Focus = id;
        SaveItem(queue, id);
        return queue;
    }
    internal ExpressQueue Worked(ExpressQueue queue, string id, Backups backups)
    {
        var entry = MarkWorked(queue, id);
        AppendWorked(queue, entry);
        return queue;
    }
    internal static bool DocumentsEqual(Review review)
    {
        try { return review.Session.Documents.Select(doc => doc.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(ModScanner.RedirectDocuments(review.Session.Directory))
            && review.Session.Documents.All(doc => JsonNode.DeepEquals(JsonData.Parse(File.ReadAllText(doc.Path)), doc.Root)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }
    internal static void RefreshHashes(Review review)
    {
        foreach (var document in review.Session.Documents) document.DiskHash = ModScanner.Hash(ModScanner.ReadDocument(document.Path));
    }
    internal static bool Verified(ExpressMod mod, CancellationToken token)
    {
        if (!DocumentsEqual(mod.Review)) return false;
        try
        {
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var option in mod.Review.Session.Options)
                PlaybackRedirects.VerifyAnimations(mod.Review.Session, option, option.Animations.Where(ReviewTest.HasPlaybackMapping), hashes, token);
            RefreshHashes(mod.Review);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { return false; }
    }
}
