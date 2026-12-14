using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

// Write-ahead recovery record for an unconfirmed preview. Kept PAPs use the normal
// mod backup; a preview is restored after a restart instead of being silently kept.
internal sealed class LivePosePreviewStore(string config)
{
    internal sealed record EditedAnimation(int Option, int Animation);
    internal enum PreviewCompletion { Keep, Restore }
    internal sealed record Pending(ModEntry Mod, Review Before, Review After, EditedAnimation[]? Edited = null, string? Owner = null,
        Dictionary<string, string>? CreatedAssets = null, PreviewCompletion? Completed = null);
    private sealed record LooseAssets(ModEntry Mod, Review Before, Dictionary<string, string> Assets);
    private string? ownedPreview;
    private string PathName => Path.Combine(config, "livepose-preview.json");
    internal bool Exists => File.Exists(PathName);
    private string LoosePath => Path.Combine(config, "lip-recording-assets.json");
    internal bool HasRecordingAssets => File.Exists(LoosePath);
    internal bool HasDeferredCleanup
    {
        get
        {
            try { return Directory.Exists(config) && Directory.EnumerateFiles(config, "preview-cleanup-*.json").Any(); }
            catch (Exception ex) when (CleanupUnavailable(ex)) { return false; }
        }
    }
    internal void AbandonRecovery()
    {
        if (!Exists) return;
        var archive = Path.Combine(config, "livepose-abandoned");
        Directory.CreateDirectory(archive);
        File.Move(PathName, Path.Combine(archive, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json"));
    }
    internal Pending? Load()
    {
        if (!Exists) return null;
        using var stream = File.OpenRead(PathName);
        if (stream.Length > 256L * 1024 * 1024) throw new IOException("The pending LivePose preview exceeds its size limit.");
        var pending = JsonSerializer.Deserialize<Pending>(stream, JsonData.Options)
            ?? throw new IOException("The pending LivePose preview could not be read.");
        var directory = Path.GetFullPath(pending.Mod.Directory);
        foreach (var review in new[] { pending.Before, pending.After })
        {
            if (!string.Equals(directory, Path.GetFullPath(review.Session.Directory), StringComparison.OrdinalIgnoreCase)
                || review.Session.Documents.Any(d => !string.Equals(Path.GetDirectoryName(Path.GetFullPath(d.Path)), directory, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The pending preview documents do not belong to the selected mod.");
            FacialConversion.ResetMissingResidentMappings(review);
        }
        return pending;
    }
    internal void Begin(ModEntry mod, Review before, Review after, int? option = null, int[]? animations = null)
    {
        var edited = option is { } id && animations is { Length: > 0 }
            ? animations.Distinct().Select(a => new EditedAnimation(id,a)).ToArray() : null;
        BeginEdited(mod, before, after, edited);
    }
    internal void BeginEdited(ModEntry mod, Review before, Review after, EditedAnimation[]? edited, IEnumerable<string>? assets = null)
    {
        if (Exists) throw new IOException("Restore the previous LivePose preview before starting another.");
        var owner=Guid.NewGuid().ToString("N");
        var created = NewAssets(mod, assets ?? Strings(JsonSerializer.SerializeToElement(after, JsonData.Options)));
        Storage.AtomicText(PathName, JsonSerializer.Serialize(new Pending(mod, before, after, edited,owner,created), JsonData.Options));
        ownedPreview=owner;
    }
    internal Pending? RestoreOwned(Backups backups)
    {
        if(ownedPreview is null)return null;
        var pending=Load();
        if(pending?.Owner!=ownedPreview)return null;
        Restore(backups);
        ownedPreview=null;
        return pending;
    }
    internal Review Keep(Backups backups)
    {
        var pending = Load() ?? throw new IOException("The LivePose preview record is unavailable.");
        if (pending.Completed == PreviewCompletion.Restore) return Restore(backups)!;
        if (!ExpressStore.DocumentsEqual(pending.After)) throw new IOException("The mod changed during preview. Its existing edits have been preserved.");
        VerifyAssets(pending.After, Scope(pending));
        ExpressStore.RefreshHashes(pending.After);
        backups.SaveReview(pending.Mod, pending.After);
        CompletePreview(pending, PreviewCompletion.Keep);
        CleanupRecordingAssets();
        return pending.After;
    }
    internal Review? Restore(Backups backups)
    {
        var pending = Load();
        if (pending is null) return null;
        if (pending.Completed == PreviewCompletion.Keep) return Keep(backups);
        if (pending.Mod.IsMissing()) throw new IOException("The previewed mod is missing. Restore it before recovering this LivePose preview.");
        VerifyAssets(pending.Before, Scope(pending));
        if (!ExpressStore.DocumentsEqual(pending.Before))
        {
            if (!ExpressStore.DocumentsEqual(pending.After))
                throw new IOException("The mod changed during LivePose preview. Automatic recovery stopped to protect those changes.");
            var original = pending.Before;
            ExpressStore.RefreshHashes(original);
            var conversion = new Conversion(original, new AutomaticConversion(original.Session));
            using var writer=conversion.Writer;
            backups.Prepare(pending.Mod, conversion);
            conversion.Writer.Write();
        }
        ExpressStore.RefreshHashes(pending.Before);
        backups.SaveReview(pending.Mod, pending.Before);
        CompletePreview(pending, PreviewCompletion.Restore);
        CleanupRecordingAssets();
        return pending.Before;
    }

    internal void TrackRecordingAssets(ModEntry mod, Review before, IEnumerable<string> paths)
    {
        var created = NewAssets(mod, paths);
        if (HasRecordingAssets)
        {
            var previous = JsonSerializer.Deserialize<LooseAssets>(File.ReadAllText(LoosePath), JsonData.Options)!;
            if (!Path.GetFullPath(previous.Mod.Directory).Equals(Path.GetFullPath(mod.Directory), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Finish the previous lip-sync recording before opening another mod.");
            foreach (var entry in previous.Assets) created.TryAdd(entry.Key, entry.Value);
        }
        Storage.AtomicText(LoosePath, JsonSerializer.Serialize(new LooseAssets(mod, before, created), JsonData.Options));
    }

    internal void CleanupRecordingAssets()
    {
        // Cleanup is separate from preview recovery. A locked file or unreadable
        // reference must never turn an accepted Keep into a later rollback.
        try
        {
            if (HasRecordingAssets) File.Move(LoosePath, CleanupPath("recording"));
        }
        catch (Exception ex) when (CleanupUnavailable(ex)) { }
        if (!Directory.Exists(config)) return;
        string[] jobs;
        try { jobs = Directory.GetFiles(config, "preview-cleanup-*.json"); }
        catch (Exception ex) when (CleanupUnavailable(ex)) { return; }
        foreach (var job in jobs)
        {
            try
            {
                using var stream = File.OpenRead(job);
                if (stream.Length > 256L * 1024 * 1024) continue;
                if (Path.GetFileName(job).StartsWith("preview-cleanup-recording-", StringComparison.Ordinal))
                {
                    var recording = JsonSerializer.Deserialize<LooseAssets>(stream, JsonData.Options)
                        ?? throw new IOException("Invalid recording cleanup record.");
                    CleanupAssets(recording.Mod, recording.Before, recording.Assets);
                }
                else
                {
                    var preview = JsonSerializer.Deserialize<Pending>(stream, JsonData.Options)
                        ?? throw new IOException("Invalid preview cleanup record.");
                    if (preview.Completed is not { } completed) continue;
                    CleanupAssets(preview.Mod, completed == PreviewCompletion.Keep ? preview.After : preview.Before, preview.CreatedAssets);
                }
                stream.Dispose();
                File.Delete(job);
            }
            catch (Exception ex) when (CleanupUnavailable(ex)) { }
        }
    }

    private string CleanupPath(string kind) => Path.Combine(config, $"preview-cleanup-{kind}-{Guid.NewGuid():N}.json");
    private static bool CleanupUnavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException;

    private void CompletePreview(Pending pending, PreviewCompletion completed)
    {
        // Persist the decision before moving the recovery record. If moving is
        // interrupted, startup completes that decision rather than reversing it.
        Storage.AtomicText(PathName, JsonSerializer.Serialize(pending with { Completed = completed }, JsonData.Options));
        File.Move(PathName, CleanupPath("preview"));
        ownedPreview = null;
    }

    private static IEnumerable<string> Strings(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) { yield return element.GetString()!; yield break; }
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject()) foreach (var text in Strings(property.Value)) yield return text;
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var value in element.EnumerateArray()) foreach (var text in Strings(value)) yield return text;
    }

    private static string? PrivateAsset(string relative)
    {
        var normalized = relative.Replace('\\', '/');
        const string prefix = "lalatrainer-all-mods/";
        var extension=Path.GetExtension(normalized);
        if (!normalized.StartsWith(prefix, StringComparison.Ordinal) || extension is not (".pap" or ".avfx" or ".atex" or ".tex" or ".mdl" or ".scd" or ".mtrl" or ".sklb")) return null;
        var hash = normalized[prefix.Length..^extension.Length];
        if (hash.StartsWith("c1101-", StringComparison.Ordinal) || hash.StartsWith("c1201-", StringComparison.Ordinal)) hash = hash[6..];
        return hash.Length == 64 && hash.All(Uri.IsHexDigit) ? hash : null;
    }

    private static Dictionary<string, string> NewAssets(ModEntry mod, IEnumerable<string> paths)
        => paths.Distinct(StringComparer.OrdinalIgnoreCase).Where(p => PrivateAsset(p) is not null
                && !File.Exists(Path.Combine(mod.Directory, p)))
            .ToDictionary(p => p, p => PrivateAsset(p)!, StringComparer.OrdinalIgnoreCase);

    private static void CleanupAssets(ModEntry mod, Review retained, Dictionary<string, string>? candidates)
    {
        if (candidates is not { Count: > 0 }) return;
        if (mod is null || retained?.Session is null || string.IsNullOrWhiteSpace(mod.Directory)
            || string.IsNullOrWhiteSpace(retained.Session.Directory)) throw new JsonException("Invalid cleanup record.");
        if (mod.IsMissing()) return;
        if (!Path.GetFullPath(retained.Session.Directory).Equals(Path.GetFullPath(mod.Directory), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The preview cleanup record belongs to a different mod.");
        var folder = Path.Combine(mod.Directory, "lalatrainer-all-mods");
        if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
        var references = Strings(JsonSerializer.SerializeToElement(retained, JsonData.Options)).Select(p => p.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var document in Directory.EnumerateFiles(mod.Directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(document), new JsonDocumentOptions
                { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            references.UnionWith(Strings(json.RootElement).Select(p => p.Replace('\\', '/')));
        }
        foreach (var (relative, expected) in candidates)
        {
            if (PrivateAsset(relative) is not { } hash || !hash.Equals(expected, StringComparison.OrdinalIgnoreCase)
                || references.Contains(relative.Replace('\\', '/'))) continue;
            var path = Path.Combine(mod.Directory, relative);
            if (references.Contains(Path.GetFullPath(path).Replace('\\', '/'))) continue;
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
            using (var stream = File.OpenRead(path))
                if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase)) continue;
            File.Delete(path);
        }
    }

    internal (Review? Review, bool Restored) RestoreOrLoadCurrent(Backups backups, ModEntry mod, CancellationToken token)
    {
        var original = Restore(backups);
        if (original is not null) return (original,true);
        var current = backups.InspectInstall(mod,token);
        return (current.State == SavedInstallState.Current ? current.Review : null,false);
    }

    private static EditedAnimation[] Scope(Pending pending)
    {
        if (pending.Edited is { Length: > 0 } edited) return edited;
        // Older journals did not record the selected row. Recover that scope from
        // actual redirect/hash changes, not Awaiting flags on unrelated rows.
        var changed = new List<EditedAnimation>();
        foreach (var (option, animation) in pending.After.Rows)
        {
            var beforeOption = pending.Before.Session.Options.SingleOrDefault(o => o.Id == option.Id);
            var beforeAnimation = beforeOption?.Animations.SingleOrDefault(a => a.Id == animation.Id);
            if (beforeOption is null || beforeAnimation is null) throw new IOException("The LivePose recovery record has inconsistent animation rows.");
            string Signature(Review review, TestOption owner, AnimationCase row)
            {
                var files = ModScanner.Files(review.Session,owner);
                return JsonSerializer.Serialize(row.TargetKeys.Order(StringComparer.Ordinal).Select(key => new
                { Key=key, Path=files[key]?.ToString(), Hash=row.PreparedTargetHashes?.GetValueOrDefault(ModScanner.Normalize(key)) }));
            }
            if (Signature(pending.Before,beforeOption,beforeAnimation) != Signature(pending.After,option,animation)
                || animation.Status is "LivePose rotations ready to test" or "LivePose adjustments ready to test" && beforeAnimation.Status != animation.Status)
                changed.Add(new(option.Id,animation.Id));
        }
        if (changed.Count == 0) throw new IOException("The LivePose recovery record does not identify an edited animation. Its files have been left unchanged.");
        return changed.ToArray();
    }

    private static void VerifyAssets(Review review, EditedAnimation[] edited)
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in edited.GroupBy(e => e.Option))
        {
            var option = review.Session.Options.SingleOrDefault(o => o.Id == group.Key)
                ?? throw new IOException("The edited LivePose option is missing from the recovery record.");
            var ids = group.Select(e=>e.Animation).ToHashSet();
            var animations = option.Animations.Where(a=>ids.Contains(a.Id)).ToArray();
            if (animations.Length != ids.Count) throw new IOException("An edited LivePose animation is missing from the recovery record.");
            PlaybackRedirects.VerifyAnimations(review.Session, option, animations, hashes, default);
        }
    }
}
