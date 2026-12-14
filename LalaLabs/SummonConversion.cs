using System.Text.Json;
using System.Text.Json.Nodes;
using System.Numerics;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class SummonAdjustmentState
{
    public bool Detected { get; set; }
    public bool Sizing { get; set; }
    public bool Position { get; set; }
    public bool Position2 { get; set; }
    public bool Attempted { get; set; }
    public int Unsupported { get; set; }
    public string? Reason { get; set; }
    public bool Scanned { get; set; }
    public bool SizeAvailable { get; set; }
    public bool PositionAvailable { get; set; }
    public string? SizeReason { get; set; }
    public string? PositionReason { get; set; }
    public int SizePercent { get; set; } = 50;
    public float OffsetX { get; set; } = .5f;
    public float OffsetY { get; set; } = .5f;
    public float OffsetZ { get; set; }
    public List<SummonAdjustmentAsset> Assets { get; set; } = [];
    public List<SummonAdjustmentAsset> Resources { get; set; } = [];
}

internal sealed class SummonAdjustmentAsset
{
    public int Document { get; set; }
    public string[] FilesPath { get; set; } = [];
    public string Key { get; set; } = "";
    public string Source { get; set; } = "";
    public string Skeleton { get; set; } = "";
    public string? SourceHash { get; set; }
    public string? SkeletonHash { get; set; }
    public string? Prepared { get; set; }
}

internal static class SummonConversion
{
    internal static Review ScanCapabilities(Review current, CancellationToken token,
        Func<byte[], byte[], CancellationToken, byte[]>? decodePredictive = null)
    {
        var review = ExpressStore.Copy(current);
        var state = review.Summons ??= new();
        // Plans stay in memory. A failed sizing probe must not hide valid
        // position support, and neither probe installs a redirect or file.
        var cache = new Dictionary<(string, string), byte[]>(); long cachedBytes = 0;
        byte[] Decode(byte[] source, byte[] skeleton, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var key = (ModScanner.Hash(source), ModScanner.Hash(skeleton));
            if (cache.TryGetValue(key, out var bytes)) return bytes;
            bytes = decodePredictive!(source, skeleton, cancellation);
            if (bytes.Length <= 64L * 1024 * 1024 - cachedBytes) { cache.Add(key, bytes); cachedBytes += bytes.Length; }
            return bytes;
        }
        var size = Configure(current, token, true, false, false, decodePredictive is null ? null : Decode,
            sizePercent: 50, positionOffset: Vector3.Zero).Review.Summons!;
        token.ThrowIfCancellationRequested();
        var position = Configure(current, token, false, true, false, decodePredictive is null ? null : Decode,
            sizePercent: 50, positionOffset: new Vector3(.5f, .5f, 0)).Review.Summons!;
        state.Detected = size.Detected || position.Detected;
        state.Scanned = true; state.Attempted = true;
        state.SizeAvailable = size.Unsupported == 0 && size.Sizing;
        state.PositionAvailable = position.Unsupported == 0 && position.Position;
        state.SizeReason = state.SizeAvailable ? null : size.Reason;
        state.PositionReason = state.PositionAvailable ? null : position.Reason;
        state.Unsupported = state.SizeAvailable || state.PositionAvailable ? 0 : Math.Max(size.Unsupported, position.Unsupported);
        state.Reason = state.SizeReason ?? state.PositionReason;
        return review;
    }
    internal sealed record DiagnosticInput(int Group, SummonDiagnosticKind Kind, byte[]? Original, byte[]? Adjusted, string ReadStatus);
    internal sealed record DiagnosticTimelineChoice(string Key, string GamePath, string Kind, string OptionLabel)
    {
        internal bool MatchesSearch(string search, string animationLabel = "") => search
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .All(term => animationLabel.Contains(term,StringComparison.OrdinalIgnoreCase)
                || OptionLabel.Contains(term,StringComparison.OrdinalIgnoreCase)
                || GamePath.Contains(term,StringComparison.OrdinalIgnoreCase));
    }
    internal sealed record DiagnosticLink(int Group, string CallerKey, string Kind, PapInspector.SummonReference Reference);
    internal sealed record DiagnosticCapture(DiagnosticInput[] Inputs, DiagnosticLink[] Links, string[] UnreadableCallers);

    private static bool IsDiagnosticTimeline(string key) => key.StartsWith("chara/human/") && key.EndsWith(".pap")
        || key.StartsWith("chara/action/emote/") && key.EndsWith(".tmb");
    private static string DiagnosticCallerKey(FileSet set, string key) =>
        JsonSerializer.Serialize(new { set.Document, set.Path, Key = ModScanner.Normalize(key) });

    internal static DiagnosticTimelineChoice[] DiagnosticTimelineChoices(Review review) => FileSets(review)
        .SelectMany(set => set.Files.Where(p => p.Value is JsonValue v && v.TryGetValue<string>(out _)
                && IsDiagnosticTimeline(ModScanner.Normalize(p.Key)))
            .Select(p => new DiagnosticTimelineChoice(DiagnosticCallerKey(set,p.Key), ModScanner.Normalize(p.Key),
                p.Key.EndsWith(".tmb",StringComparison.OrdinalIgnoreCase) ? "EmoteTimeline" : "AnimationPap",
                DiagnosticOptionLabel(review,set)))).ToArray();

    private static string DiagnosticOptionLabel(Review review, FileSet set)
    {
        var option = review.Session.Options.FirstOrDefault(o=>o.Document==set.Document && o.NodePath.SequenceEqual(set.Path[..^1]));
        if (option is not null) return option.Label;
        // TMB-only options may not have a scanned animation row. Read their
        // metadata ancestry locally as well; none of these labels are exported.
        JsonNode? node=review.Session.Documents[set.Document].Root;
        var names=new List<string>();
        void Name(bool root=false)
        {
            if (node is JsonObject obj && (!root || obj["Options"] is JsonArray || obj["DataContainers"] is JsonArray)
                && obj["Name"] is JsonValue value && value.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name)) names.Add(name);
        }
        Name(root:true);
        foreach (var part in set.Path[..^1])
        {
            node=node is JsonArray array && int.TryParse(part,out var index) && index>=0 && index<array.Count ? array[index]
                : node is JsonObject obj ? obj[part] : null;
            Name();
        }
        return names.Count>0 ? string.Join(" / ",names) : "Default option";
    }

    internal static DiagnosticCapture CaptureDiagnosticInputs(Review review, CancellationToken token)
    {
        using var writer = new AutomaticConversion(review.Session, token);
        var known = (review.Summons?.Assets ?? []).Concat(review.Summons?.Resources ?? []).ToArray();
        var files = FileSets(review).SelectMany(set => set.Files.Where(p => p.Value is JsonValue v && v.TryGetValue<string>(out _))
            .Select(p => (Key: ModScanner.Normalize(p.Key), Source: p.Value!.GetValue<string>(), CallerKey: DiagnosticCallerKey(set,p.Key)))).ToArray();
        string Original(string key, string path) => known.FirstOrDefault(a => ModScanner.Normalize(a.Key) == key && a.Prepared == path)?.Source ?? path;
        var references = new HashSet<PapInspector.SummonReference>();
        var callers = new List<(string Key, string Kind, PapInspector.SummonReference[] References)>();
        var unreadable = new List<string>();
        var parsed = new Dictionary<string,PapInspector.SummonReference[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => IsDiagnosticTimeline(f.Key)))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var source = Original(file.Key,file.Source);
                if (!parsed.TryGetValue(source,out var found)) parsed[source] = found = writer.InspectSummons(source).ToArray();
                references.UnionWith(found);
                callers.Add((file.CallerKey, file.Key.EndsWith(".tmb") ? "EmoteTimeline" : "AnimationPap", found));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { unreadable.Add(file.CallerKey); }
        }
        // Include known resources even if a timeline has since become unreadable.
        var prefixes = references.Select(r => $"chara/weapon/w{r.Model:D4}/").Concat(known.Select(a => ModScanner.Normalize(a.Key))
            .Where(k => k.StartsWith("chara/weapon/")).Select(k => string.Join('/', k.Split('/').Take(3)) + "/")).Distinct().Take(32).ToArray();
        var inputs = new List<DiagnosticInput>(); long readBytes = 0;
        var links = callers.SelectMany(c => c.References.Select(r => new DiagnosticLink(
            Array.IndexOf(prefixes,$"chara/weapon/w{r.Model:D4}/"),c.Key,c.Kind,r))).ToArray();
        for (var group = 0; group < prefixes.Length; group++)
        foreach (var file in files.Where(f => f.Key.StartsWith(prefixes[group]) && (f.Key.EndsWith(".pap") || f.Key.EndsWith(".sklb") || f.Key.EndsWith(".mdl")))
            .DistinctBy(f => (f.Key, f.Source)))
        {
            token.ThrowIfCancellationRequested();
            var kind = file.Key.EndsWith(".pap") ? SummonDiagnosticKind.Animation : file.Key.EndsWith(".sklb") ? SummonDiagnosticKind.Skeleton : SummonDiagnosticKind.Model;
            if (inputs.Count >= 128 || readBytes >= 128L * 1024 * 1024)
            { inputs.Add(new(group, kind, null, null, "ReportResourceLimit")); return new(inputs.ToArray(),links,unreadable.ToArray()); }
            try
            {
                var originalPath = Original(file.Key, file.Source);
                var original = writer.ReadPreparedAsset(originalPath); readBytes += original.Length;
                var adjusted = file.Source != originalPath ? writer.ReadPreparedAsset(file.Source) : null;
                readBytes += adjusted?.Length ?? 0;
                if (readBytes > 128L * 1024 * 1024) { inputs.Add(new(group, kind, null, null, "ReportResourceLimit")); return new(inputs.ToArray(),links,unreadable.ToArray()); }
                inputs.Add(new(group, kind, original, adjusted, "Read"));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            { inputs.Add(new(group, kind, null, null, "ResourceUnavailable")); }
        }
        return new(inputs.ToArray(),links,unreadable.ToArray());
    }
    private sealed record FileSet(int Document, string[] Path, JsonObject Files);
    private sealed record Redirect(FileSet Set, string Key, string Source);
    private static FileSet[] FileSets(Review review)
    {
        var sets = new List<FileSet>();
        for (var document = 0; document < review.Session.Documents.Count; document++) Walk(review.Session.Documents[document].Root, document, []);
        return sets.ToArray();
        void Walk(JsonNode? node, int document, string[] path)
        {
            if (node is JsonObject obj)
            {
                if (obj["Files"] is JsonObject files) sets.Add(new(document, [.. path, "Files"], files));
                foreach (var (key, value) in obj) if (key != "Files") Walk(value, document, [.. path, key]);
            }
            else if (node is JsonArray array)
                for (var index = 0; index < array.Count; index++) Walk(array[index], document, [.. path, index.ToString()]);
        }
    }
    internal static bool HasDetected(Review review) => review.Summons?.Detected == true;
    private static bool Matches(SummonAdjustmentAsset a, Redirect r) => a.Document == r.Set.Document && a.FilesPath.SequenceEqual(r.Set.Path) && a.Key == r.Key;

    // Normal detection reads timelines only; full geometry/motion parsing remains opt-in.
    internal static void Detect(Conversion conversion, CancellationToken token)
    {
        var review = conversion.Review; var state = review.Summons ??= new();
        var prior = state.Assets.Concat(state.Resources).ToArray();
        var redirects = FileSets(review).SelectMany(set => set.Files
            .Where(pair => pair.Value is JsonValue value && value.TryGetValue<string>(out _))
            .Select(pair => new Redirect(set, pair.Key, pair.Value!.GetValue<string>()))).Select(r =>
            {
                var old = prior.SingleOrDefault(a => Matches(a, r));
                if (old is null) return r;
                if (r.Source != old.Source && r.Source != old.Prepared) throw new InvalidDataException("A summon redirect changed outside LalaLabs. Reopen the mod before adjusting it.");
                return r with { Source = old.Source };
            }).ToArray();
        var references = new HashSet<PapInspector.SummonReference>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in redirects.Where(r => ModScanner.Normalize(r.Key).StartsWith("chara/action/emote/") && r.Key.EndsWith(".tmb", StringComparison.OrdinalIgnoreCase)
            || ModScanner.Normalize(r.Key).StartsWith("chara/human/") && ModScanner.Pap(r.Key)))
        {
            token.ThrowIfCancellationRequested(); if (!seen.Add(r.Source)) continue;
            try { references.UnionWith(conversion.Writer.InspectSummons(r.Source)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException) { }
        }
        state.Detected = references.Count > 0; if (!state.Detected) return;
        var assets = new List<SummonAdjustmentAsset>(); var resources = new List<SummonAdjustmentAsset>();
        foreach (var reference in references.OrderBy(r => r.Model).ThenBy(r => r.Body))
        {
            var prefix = $"chara/weapon/w{reference.Model:D4}/";
            var skeletonKey = $"{prefix}skeleton/base/b{reference.Body:D4}/skl_w{reference.Model:D4}b{reference.Body:D4}.sklb";
            var animationKey = $"{prefix}animation/a0001/wp_common/resident/weapon.pap";
            foreach (var r in redirects.Where(r => ModScanner.Normalize(r.Key) == animationKey))
            {
                var local = redirects.Where(s => s.Set == r.Set && ModScanner.Normalize(s.Key) == skeletonKey).Select(s => s.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var skeletons = local.Length > 0 ? local : redirects.Where(s => ModScanner.Normalize(s.Key) == skeletonKey).Select(s => s.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (skeletons.Length != 1) continue;
                if (!assets.Any(a => Matches(a, r))) assets.Add(Keep(r, skeletons[0]));
            }
            foreach (var r in redirects.Where(r => ModScanner.Normalize(r.Key) == skeletonKey
                || ModScanner.Normalize(r.Key).StartsWith($"{prefix}obj/body/b{reference.Body:D4}/model/") && r.Key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
                if (!resources.Any(a => Matches(a, r))) resources.Add(Keep(r, ""));
        }
        state.Assets = assets; state.Resources = resources;
        if (assets.Count == 0) state.Reason = "No unambiguous local summon animation and skeleton were found.";
        SummonAdjustmentAsset Keep(Redirect r, string skeleton)
        {
            var old = prior.SingleOrDefault(a => Matches(a, r));
            if (old is not null && old.Skeleton != skeleton) throw new InvalidDataException("The summon skeleton mapping changed. Reopen the mod before adjusting it.");
            return old ?? new() { Document = r.Set.Document, FilesPath = r.Set.Path, Key = r.Key, Source = r.Source, Skeleton = skeleton };
        }
    }

    internal static Conversion Configure(Review current, CancellationToken token, bool? sizing = null, bool? position = null, bool? position2 = null,
        Func<byte[], byte[], CancellationToken, byte[]>? decodePredictive = null, int? sizePercent = null, Vector3? positionOffset = null)
    {
        var review = ExpressStore.Copy(current);
        var conversion = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
        Detect(conversion, token);
        var state = review.Summons ?? throw new InvalidDataException("No summon was detected.");
        if (!state.Detected) throw new InvalidDataException("No summon was detected.");
        if (sizePercent is { } percent) state.SizePercent = percent;
        if (positionOffset is { } offset) { state.OffsetX = offset.X; state.OffsetY = offset.Y; state.OffsetZ = offset.Z; }
        var configuredOffset = new Vector3(state.OffsetX, state.OffsetY, state.OffsetZ);
        SummonAdjustmentLimits.Validate(state.SizePercent / 100f, configuredOffset);
        state.Sizing = sizing ?? state.Sizing;
        state.Position = position ?? state.Position; state.Position2 = position2 ?? state.Position2;
        if (position == true) state.Position2 = false;
        if (position2 == true) state.Position = false;
        state.Attempted = true; state.Unsupported = 0; state.Reason = null;
        var all = state.Assets.Concat(state.Resources).ToArray(); var sets = FileSets(review);
        foreach (var asset in all)
        {
            var files = Files(asset);
            if (files[asset.Key]?.GetValue<string>() != (asset.Prepared ?? asset.Source) && files[asset.Key]?.GetValue<string>() != asset.Source)
                throw new InvalidDataException("The summon mapping changed during adjustment.");
        }
        // Prepare the entire coordinated change before redirecting anything. A failed dependency restores every related mapping.
        var planned = new Dictionary<SummonAdjustmentAsset, byte[]>();
        var decodedCache = new Dictionary<(string Animation, string Skeleton), byte[]>();
        long cachedBytes = 0;
        byte[] DecodeCached(byte[] source, byte[] skeleton, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var key = (ModScanner.Hash(source), ModScanner.Hash(skeleton));
            if (decodedCache.TryGetValue(key, out var cached)) return cached;
            var decoded = decodePredictive!(source, skeleton, cancellation);
            if (decoded.Length <= 64L * 1024 * 1024 - cachedBytes)
            { decodedCache.Add(key, decoded); cachedBytes += decoded.Length; }
            return decoded;
        }
        try
        {
            if (state.Assets.Count == 0) throw new InvalidDataException("No unambiguous local summon animation and skeleton were found.");
            if (state.Sizing || state.Position || state.Position2)
            {
                foreach (var asset in state.Assets)
                {
                    token.ThrowIfCancellationRequested();
                    var original = Read(asset); var skeleton = conversion.Writer.ReadSummonSkeleton(asset.Skeleton);
                    var hash = ModScanner.Hash(skeleton);
                    if (asset.SkeletonHash is not null && asset.SkeletonHash != hash) throw new IOException("The original summon skeleton changed. Reopen the mod before adjusting it.");
                    asset.SkeletonHash = hash;
                    var rig = PapInspector.ReadSummonRig(skeleton);
                    planned[asset] = SummonPredictiveConversion.Adjust(original, skeleton, rig, state.Sizing, state.Position, state.Position2, token,
                        decodePredictive is null ? null : DecodeCached, state.SizePercent / 100f, configuredOffset);
                    if (!state.Sizing) continue;
                    var prefix = ModScanner.Normalize(asset.Key).Split("/animation/")[0] + "/";
                    var related = state.Resources.Where(r => ModScanner.Normalize(r.Key).StartsWith(prefix)).ToArray();
                    var skeletonResources = related.Where(r => r.Source == asset.Skeleton && r.Key.EndsWith(".sklb", StringComparison.OrdinalIgnoreCase)).ToArray();
                    var models = related.Where(r => r.Key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).ToArray();
                    // Different option rigs cannot share one resized model safely in this first implementation.
                    if (skeletonResources.Length == 0 || models.Length == 0 || related.Where(r => r.Key.EndsWith(".sklb", StringComparison.OrdinalIgnoreCase)).Any(r => r.Source != asset.Skeleton))
                        throw new InvalidDataException("Sizing needs matching local models and one unambiguous summon skeleton.");
                    foreach (var resource in skeletonResources) planned[resource] = PapInspector.ResizeSummonSkeleton(Read(resource), token, state.SizePercent / 100f);
                    foreach (var resource in models) planned[resource] = SummonModelResize.Resize(Read(resource), rig, token, state.SizePercent / 100f);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or InvalidOperationException)
        {
            planned.Clear(); state.Unsupported = Math.Max(1, state.Assets.Count); state.Reason = ex.Message;
            state.Sizing = state.Position = state.Position2 = false;
        }
        // Staging and redirects happen only after every file validates; cancellation discards this cloned review.
        foreach (var asset in all)
        {
            token.ThrowIfCancellationRequested();
            asset.Prepared = planned.TryGetValue(asset, out var bytes)
                ? conversion.Writer.PrepareSummonFile(bytes, Path.GetExtension(asset.Source).ToLowerInvariant()) : null;
            Files(asset)[asset.Key] = asset.Prepared ?? asset.Source;
        }
        return conversion;
        JsonObject Files(SummonAdjustmentAsset asset) => sets.Single(s => s.Document == asset.Document && s.Path.SequenceEqual(asset.FilesPath)).Files;
        byte[] Read(SummonAdjustmentAsset asset)
        {
            var bytes = conversion.Writer.ReadPreparedAsset(asset.Source); var hash = ModScanner.Hash(bytes);
            if (asset.SourceHash is not null && asset.SourceHash != hash) throw new IOException("The original summon files changed. Reopen the mod before adjusting it.");
            asset.SourceHash = hash; return bytes;
        }
        }
        catch {conversion.Writer.Dispose();throw;}
    }
}
