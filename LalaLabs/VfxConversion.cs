using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class VfxAdjustmentState
{
    public bool Attempted { get; set; }
    public bool Active { get; set; }
    public bool AdjustSize { get; set; } = true;
    public bool AdjustPosition { get; set; } = true;
    public bool SizeAvailable { get; set; }
    public bool PositionAvailable { get; set; }
    public string? SizeReason { get; set; }
    public string? PositionReason { get; set; }
    public int UnsupportedEffects { get; set; }
    public int LimitedEffects { get; set; }
    public int SizePercent { get; set; } = 50;
    public int PositionPercent { get; set; } = 50;
    public float HeightOffset { get; set; }
    public bool HeightAvailable { get; set; }
    public string? HeightReason { get; set; }
}

internal static class VfxConversion
{
    internal static bool HasDetected(Review review) => review.Rows.Any(row => row.Animation.VfxDetected
        || row.Animation.VfxScaleBaseline is { Count: > 0 } || row.Animation.VfxPrivateSources is { Count: > 0 });

    private static VfxAdjustmentState State(Review review)
    {
        if (review.Vfx is not null) return review.Vfx;
        var legacy = review.Rows.Any(row => row.Animation.VfxScaleBaseline is { Count: > 0 });
        return review.Vfx = new() { Active = legacy, Attempted = legacy, SizeAvailable = legacy, PositionAvailable = legacy };
    }

    // Detection reads animation timelines on the conversion worker, never during Draw.
    internal static void Detect(Conversion conversion, CancellationToken token = default)
    {
        var cache = new Dictionary<string, (bool Found, List<string> Paths)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, animation) in conversion.Review.Rows)
        {
            if (animation.SafetyBlocked || animation.DisabledLalafell is not null) continue;
            token.ThrowIfCancellationRequested();
            var files = ModScanner.Files(conversion.Review.Session, option);
            var paths = animation.TargetKeys.Where(key => files[key] is not null)
                .Select(key => files[key]!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0)
                paths = animation.Candidates.FirstOrDefault()?.SourceKeys.Where(key => files[key] is not null)
                    .Select(key => files[key]!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
            var signature = string.Join('|', paths);
            if (animation.VfxDetectionSource == signature && animation.VfxEffects is not null) continue;
            var effects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = false;
            foreach (var path in paths)
            {
                try
                {
                    if (!cache.TryGetValue(path, out var detected))
                        cache[path] = detected = conversion.Writer.InspectVfx(path);
                    found |= detected.Found;
                    foreach (var effect in detected.Paths)
                        effects.Add(animation.VfxPrivateSources?.GetValueOrDefault(effect) ?? effect);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException) { }
            }
            animation.VfxDetected = found || animation.VfxPrivateSources is { Count: > 0 };
            animation.VfxEffects = effects.ToList();
            animation.VfxDetectionSource = signature;
        }
        State(conversion.Review);
        SummonConversion.Detect(conversion, token);
    }

    internal static Conversion Configure(Review current, CancellationToken token, bool? adjustSize = null,
        bool? adjustPosition = null, bool revert = false, int? sizePercent = null, int? positionPercent = null, float? heightOffset = null)
    {
        var review = ExpressStore.Copy(current);
        BoneFilterConversion.RestoreUnfiltered(review);
        var conversion = new Conversion(review, new AutomaticConversion(review.Session, token));
        try
        {
        Detect(conversion, token);
        var state = State(review);
        if (sizePercent is { } sizeValue) state.SizePercent = sizeValue;
        if (positionPercent is { } positionValue) state.PositionPercent = positionValue;
        if (heightOffset is { } heightValue) state.HeightOffset = heightValue;
        if (state.SizePercent is < 10 or > 120 || state.PositionPercent is < 0 or > 120
            || !float.IsFinite(state.HeightOffset) || Math.Abs(state.HeightOffset) > VfxParticleScale.MaximumHeight)
            throw new ArgumentOutOfRangeException(nameof(sizePercent), "VFX adjustment amounts are outside their supported range.");
        if (!revert && !HasDetected(review)) throw new UserNoticeException("No VFX were found in the emote animations.");
        var wasActive = state.Active;
        state.Active = !revert;
        state.Attempted = !revert;
        state.AdjustSize = !revert && (adjustSize ?? (wasActive ? state.AdjustSize : true));
        state.AdjustPosition = !revert && (adjustPosition ?? (wasActive ? state.AdjustPosition : true));
        if (revert) { state.UnsupportedEffects = state.LimitedEffects = 0; state.HeightOffset = 0; }
        Process(conversion, token);
        Detect(conversion, token);
        return conversion;
        }
        catch {conversion.Writer.Dispose();throw;}
    }

    internal static bool HasWrites(Review before, Conversion conversion) => conversion.Writer.PreparedAssetPaths.Any()
        || before.Session.Documents.Where((document, index) =>
            !JsonNode.DeepEquals(document.Root, conversion.Review.Session.Documents[index].Root)).Any();

    internal static Conversion Rescan(Review current, CancellationToken token)
    {
        // Probe both methods without installing the probe's suggested changes.
        var probe = Configure(current, token, true, true);
        using var probeWriter=probe.Writer;
        var prior = current.Vfx;
        var restored = Configure(current, token, prior?.Active == true && prior.AdjustSize,
            prior?.Active == true && prior.AdjustPosition);
        var support = probe.Review.Vfx!; var state = restored.Review.Vfx!;
        state.SizeAvailable = support.SizeAvailable; state.PositionAvailable = support.PositionAvailable;
        state.SizeReason = support.SizeReason; state.PositionReason = support.PositionReason;
        state.HeightAvailable = support.HeightAvailable; state.HeightReason = support.HeightReason;
        state.UnsupportedEffects = support.UnsupportedEffects; state.LimitedEffects = support.LimitedEffects;
        state.Attempted = true; state.Active = support.Active;
        return restored;
    }

    internal static void Reapply(Conversion conversion, CancellationToken token)
    {
        var state = State(conversion.Review);
        if (state.Active || conversion.Review.Rows.Any(row => row.Animation.VfxPrivateSources is { Count: > 0 }))
            Process(conversion, token);
        Detect(conversion, token);
    }

    private sealed class Results
    {
        private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        internal bool Size, Position, Height;
        internal int Unsupported, Limited;
        internal string? SizeReason, PositionReason, HeightReason;
        internal void Add(string id, VfxParticleScale.Support support)
        {
            if (!seen.Add(id)) return;
            Size |= support.Size; Position |= support.Position;
            Height |= support.Height;
            if (!support.Height) HeightReason ??= support.HeightReason;
            if (!support.Size) SizeReason ??= support.SizeReason;
            if (!support.Position) PositionReason ??= support.PositionReason;
            if (!support.Size && !support.Position && !support.Height) Unsupported++;
            else if (!support.Size || !support.Position) Limited++;
        }
    }

    private sealed record Effect(byte[]? Bytes, VfxParticleScale.Support Support, string Identity);

    private static void Process(Conversion conversion, CancellationToken token)
    {
        var review = conversion.Review;
        var state = State(review);
        var adjusting = state.Active && (state.AdjustSize || state.AdjustPosition || state.HeightOffset != 0);
        var results = new Results();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effectCache = new Dictionary<string, Effect>(StringComparer.OrdinalIgnoreCase);
        long cachedSourceBytes = 0;
        var preparedCache = new Dictionary<(string Identity, bool Size, bool Position, bool Height), (string Relative, string Hash)>();
        foreach (var (option, animation) in review.Rows.Where(row => ExpressionConversion.IsBody(row.Animation)
            && ReviewTest.HasPlaybackMapping(row.Animation)
            && (row.Animation.VfxDetected || row.Animation.VfxPrivateSources is { Count: > 0 })))
        {
            token.ThrowIfCancellationRequested();
            var files = ModScanner.Files(review.Session, option);
            var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var changed = false;
            foreach (var key in animation.TargetKeys)
            {
                var original = conversion.Writer.ReadPreparedAsset(files[key]?.GetValue<string>()
                    ?? throw new InvalidDataException("The animation has no prepared Lalafell mapping."));
                // Validate all triggers before a callback can stage an effect.
                try { PapInspector.ScaleVfxTriggers(original, ModScanner.Normalize(key), new(), triggerScale: 1f); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
                {
                    if (adjusting) results.Add($"animation:{option.Id}:{animation.Id}", new(false, false,
                        "This effect's animation trigger is not supported yet.", "This effect's animation trigger is not supported yet."));
                    if (animation.VfxPrivateSources is { } existing) used.UnionWith(existing.Keys);
                    replacements[ModScanner.Normalize(key)] = original;
                    continue;
                }
                animation.VfxScaleBaseline ??= new(StringComparer.Ordinal);
                var result = PapInspector.ScaleVfxTriggers(original, ModScanner.Normalize(key), animation.VfxScaleBaseline!, PrepareEffect,
                    triggerScale: 1f);
                replacements[ModScanner.Normalize(key)] = result.Bytes;
                changed |= !original.AsSpan().SequenceEqual(result.Bytes);
            }
            if (changed)
                conversion.Writer.PrepareAssets(option, animation, review.History.Single(h => h.OptionId == option.Id),
                    replacements, "VfxAdjustment", preserveBody: true);

            (string BaselinePath, string PreparedPath) PrepareEffect(string path)
            {
                token.ThrowIfCancellationRequested();
                // Library attachments own their lifecycle and private alias.
                // Do not replace that alias with a resize alias: attachment
                // replacement/removal must still recognise its exact cue.
                if(animation.AddedVfx is {} attached && (path==attached.Path || attached.PreviousPaths.Contains(path)))return(path,path);
                animation.VfxPrivateSources ??= new(StringComparer.OrdinalIgnoreCase);
                var source = animation.VfxPrivateSources.GetValueOrDefault(path) ?? path;
                // Restore the current PAP, retaining later expression/animation edits. Keep aliases
                // as resume metadata so cached expression PAPs can also be restored later.
                if (!adjusting) return (source, source);
                // A separate race/gender selector may supply several effects at
                // the same game path. Preserve those conditions instead of
                // guessing one file or overriding the selector in the body option.
                if (!files.Any(p=>ModScanner.Normalize(p.Key)==ModScanner.Normalize(source)))
                {
                    var owners=review.Session.Documents.SelectMany(d=>EffectNodes(d.Root))
                        .Where(n=>n["Files"] is JsonObject f&&f.Any(p=>ModScanner.Normalize(p.Key)==ModScanner.Normalize(source)))
                        .ToArray();
                    var variants=owners.Select(n=>(Owner:n,Local:n["Files"]!.AsObject().First(p=>ModScanner.Normalize(p.Key)==ModScanner.Normalize(source)).Value!.GetValue<string>())).ToArray();
                    if(variants.Select(v=>v.Local).Distinct(StringComparer.OrdinalIgnoreCase).Count()>1)
                    {
                        if(review.Session.Documents.SelectMany(d=>EffectNodes(d.Root)).Any(n=>n["FileSwaps"] is JsonObject swaps&&swaps.Any(p=>ModScanner.Normalize(p.Key)==ModScanner.Normalize(source))))
                        {results.Add(source,new(false,false,"Conflicting VFX file swaps cannot be adjusted safely.","Conflicting VFX file swaps cannot be adjusted safely."));return(source,source);}
                        var edits=new List<(JsonObject Owner,string Local)>();
                        foreach(var variant in variants)
                        {
                            token.ThrowIfCancellationRequested();var bytes=conversion.Writer.ReadPreparedAsset(variant.Local);
                            var support=VfxParticleScale.Inspect(bytes);results.Add(ModScanner.Hash(bytes),support);
                            var resize=state.AdjustSize&&support.Size;var reposition=state.AdjustPosition&&support.Position;
                            var shift=state.HeightOffset!=0&&support.Height;
                            var variantPath=resize||reposition||shift?conversion.Writer.PrepareVfxAsset(VfxParticleScale.Adjust(bytes,resize,reposition,
                                state.SizePercent/100f,state.PositionPercent/100f,shift?state.HeightOffset:0)):variant.Local;
                            edits.Add((variant.Owner,variantPath));
                        }
                        if(edits.All(e=>variants.Any(v=>ReferenceEquals(v.Owner,e.Owner)&&v.Local==e.Local)))return(source,source);
                        var identity=ModScanner.Normalize(source)+"|"+string.Join('|',edits.Select(e=>e.Local).Order(StringComparer.Ordinal));
                        var alias="vfx/lalalabs/"+ModScanner.Hash(Encoding.UTF8.GetBytes(identity)).ToLowerInvariant()+".avfx";
                        foreach(var edit in edits)
                        {
                            var mappings=edit.Owner["Files"]!.AsObject();
                            if(mappings[alias] is {} existing&&existing.GetValue<string>()!=edit.Local)throw new InvalidDataException("The private VFX path has a conflicting redirect.");
                            mappings[alias]=edit.Local;
                        }
                        animation.VfxPrivateSources[alias]=source;used.Add(alias);return(source,alias);
                    }
                }
                var effect = ReadEffect(source, files);
                results.Add(effect.Identity, effect.Support);
                var size = state.AdjustSize && effect.Support.Size;
                var position = state.AdjustPosition && effect.Support.Position;
                var height = state.HeightOffset != 0 && effect.Support.Height;
                if (!size && !position && !height) return (source, source);
                if (!preparedCache.TryGetValue((effect.Identity, size, position, height), out var asset))
                {
                    var prepared = VfxParticleScale.Adjust(effect.Bytes!, size, position, state.SizePercent / 100f, state.PositionPercent / 100f,
                        height ? state.HeightOffset : 0);
                    asset = (conversion.Writer.PrepareVfxAsset(prepared), ModScanner.Hash(prepared).ToLowerInvariant());
                    preparedCache[(effect.Identity, size, position, height)] = asset;
                }
                var relative = asset.Relative;
                // Different original game paths may share identical file bytes. Keep their virtual
                // aliases distinct so Revert restores each reference, while sharing one local asset.
                var sourceId = ModScanner.Hash(Encoding.UTF8.GetBytes(ModScanner.Normalize(source)))[..12].ToLowerInvariant();
                var gamePath = $"vfx/lalalabs/{sourceId}-{asset.Hash}.avfx";
                if (animation.VfxPrivateSources.TryGetValue(gamePath, out var priorSource)
                    && ModScanner.Normalize(priorSource) != ModScanner.Normalize(source))
                    throw new InvalidDataException("The private VFX alias has conflicting source references.");
                if (files[gamePath] is { } occupied && occupied.GetValue<string>() != relative)
                    throw new InvalidDataException("The private VFX path has a conflicting redirect.");
                files[gamePath] = relative;
                animation.VfxPrivateSources[gamePath] = source;
                used.Add(gamePath);
                return (source, gamePath);
            }
        }
        // Unused generated assets stay journalled; their redirects can be removed immediately.
        var owned = review.Rows.SelectMany(row => row.Animation.VfxPrivateSources?.Keys ?? Enumerable.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var node in review.Session.Documents.SelectMany(d=>EffectNodes(d.Root)))
        {
            if(node["Files"] is not JsonObject files)continue;
            foreach (var path in owned.Where(path => !used.Contains(path))) files.Remove(path);
        }
        // Keep the user's VFX choices while every affected animation is temporarily disabled.
        // Re-enabling its redirects will rebuild the private effects from the original sources.
        if (adjusting && review.Rows.Any(row => row.Animation.DisabledLalafell is null && row.Animation.VfxDetected))
        {
            foreach (var (option, animation) in review.Rows.Where(row => row.Animation.DisabledLalafell is null && row.Animation.VfxDetected
                && (!ExpressionConversion.IsBody(row.Animation) || !ReviewTest.HasPlaybackMapping(row.Animation))))
                results.Add($"unprepared:{option.Id}:{animation.Id}", new(false, false,
                    "This animation is not ready for VFX adjustment.", "This animation is not ready for VFX adjustment."));
            state.SizeAvailable = results.Size; state.PositionAvailable = results.Position;
            state.SizeReason = results.SizeReason; state.PositionReason = results.PositionReason;
            state.HeightAvailable = results.Height; state.HeightReason = results.HeightReason;
            state.UnsupportedEffects = results.Unsupported; state.LimitedEffects = results.Limited;
            state.AdjustSize &= results.Size; state.AdjustPosition &= results.Position;
            if (!results.Height) state.HeightOffset = 0;
            if (!results.Size && !results.Position && !results.Height) state.Active = false;
        }

        Effect ReadEffect(string source, JsonObject files)
        {
            var direct = files.FirstOrDefault(pair => ModScanner.Normalize(pair.Key) == ModScanner.Normalize(source)).Value;
            var sources = direct is not null ? [direct.GetValue<string>()]
                : review.Session.Documents.SelectMany(document => Redirects(document.Root))
                    .Where(pair => ModScanner.Normalize(pair.Key) == ModScanner.Normalize(source))
                    .Select(pair => pair.Value!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var cacheKey = ModScanner.Normalize(source) + "|" + string.Join('|', sources);
            if (effectCache.TryGetValue(cacheKey, out var cached)) return cached;
            Effect result;
            try
            {
                if (sources.Length != 1) throw new InvalidDataException();
                var bytes = conversion.Writer.ReadPreparedAsset(sources[0]);
                var support = VfxParticleScale.Inspect(bytes);
                result = new(support.Size || support.Position || support.Height ? bytes : null, support, ModScanner.Hash(bytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                result = new(null, new(false, false, "A supported local effect file could not be identified.",
                    "A supported local effect file could not be identified."), cacheKey);
            }
            var retained = result.Bytes?.LongLength ?? 0;
            if (cachedSourceBytes + retained > 64L * 1024 * 1024)
            {
                effectCache.Clear();
                cachedSourceBytes = 0;
            }
            effectCache[cacheKey] = result;
            cachedSourceBytes += retained;
            return result;
        }
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> Redirects(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj["Files"] is JsonObject files) foreach (var pair in files) yield return pair;
            foreach (var (key, child) in obj)
                if (key != "Files") foreach (var pair in Redirects(child)) yield return pair;
        }
        else if (node is JsonArray array)
            foreach (var child in array) foreach (var pair in Redirects(child)) yield return pair;
    }
    private static IEnumerable<JsonObject> EffectNodes(JsonNode? node)
    {
        if(node is JsonObject obj)
        {
            yield return obj;
            foreach(var (key,child) in obj)if(key is not ("Files" or "FileSwaps"))foreach(var item in EffectNodes(child))yield return item;
        }
        else if(node is JsonArray array)foreach(var child in array)foreach(var item in EffectNodes(child))yield return item;
    }
}
