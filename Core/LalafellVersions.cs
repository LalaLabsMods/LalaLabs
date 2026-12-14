using System.Text.Json;

namespace LalaTrainer.Core;

public enum LalafellGender { Shared, Male, Female }

public sealed class LalafellConversionSettings
{
    public bool Male { get; set; } = true;
    public bool Female { get; set; } = true;
    public bool LinkVersions { get; set; }
    public LalafellGender Default { get; set; } = LalafellGender.Male;
    public void Validate()
    {
        if (!Male && !Female) Male = true;
        if (!Male) Default = LalafellGender.Female;
        else if (!Female || Default != LalafellGender.Female) Default = LalafellGender.Male;
    }
    public bool Includes(LalafellGender gender) => gender == LalafellGender.Shared || (gender == LalafellGender.Female ? Female : Male);
}

// Inventory from game build 2026.11.03.0000.0000. Only existing female targets are added.
// Unknown body paths remain shared; a new c1201 filename cannot create a new game route.
public static class LalafellVersions
{
    private static readonly Lazy<Dictionary<string, string>> Routes = new(() =>
    {
        using var stream = typeof(LalafellVersions).Assembly.GetManifestResourceStream("LalaTrainer.LalafellGenderRoutes.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    });
    public static string Race(LalafellGender gender) => gender == LalafellGender.Female ? "c1201" : "c1101";
    public static bool IsSeparate(string key)
    {
        key = ModScanner.Normalize(key);
        if (key.Contains("/animation/f", StringComparison.Ordinal)) return true;
        var start = key.IndexOf("/animation/a0001/", StringComparison.Ordinal);
        return start >= 0 && Routes.Value.ContainsKey(key[(start + 17)..]);
    }
    public static string Target(string key, LalafellGender gender)
    {
        var male = ModScanner.Normalize(ModScanner.LalaKey(key));
        if (gender != LalafellGender.Female) return male;
        var prefix = "chara/human/c1101/animation/a0001/";
        if (male.StartsWith(prefix, StringComparison.Ordinal) && Routes.Value.TryGetValue(male[prefix.Length..], out var relative))
            return "chara/human/c1201/animation/a0001/" + relative;
        return male.Replace("/c1101/", "/c1201/", StringComparison.Ordinal);
    }
    public static bool Enabled(ModSession session, AnimationCase animation) => !animation.SafetyBlocked && session.GenderSettings?.Includes(animation.Gender) != false;

    public static int Expand(ModSession session, LalafellConversionSettings settings,
        Func<TestOption, IReadOnlyDictionary<string, string>?>? originals = null)
    {
        settings = JsonSerializer.Deserialize<LalafellConversionSettings>(JsonSerializer.Serialize(settings))!;
        settings.Validate();
        session.GenderSettings = settings;
        var added = 0;
        foreach (var option in session.Options)
        {
            var files = ModScanner.Files(session, option);
            var original = originals?.Invoke(option);
            var next = option.Animations.Max(a => a.Id) + 1;
            // Existing siblings are never removed when conversion preferences change.
            foreach (var animation in option.Animations.ToArray())
            {
                // A created lip sync attached to a genuinely shared body owns
                // both facial races together. Splitting it manufactures an
                // overlapping female row while the original still owns all four.
                if(IsSharedCreatedLip(animation))
                {
                    animation.Gender=LalafellGender.Shared;animation.LinkedGender=false;
                    if(animation.VersionFamily==0)animation.VersionFamily=animation.Id;
                    var owned=animation.TargetKeys.Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    option.Animations.RemoveAll(other=>other!=animation&&other.ManualVocalTiming is null
                        &&other.VersionFamily==animation.VersionFamily&&other.TargetKeys.Count>0
                        &&other.TargetKeys.All(key=>owned.Contains(ModScanner.Normalize(key))));
                    continue;
                }
                if(!option.Animations.Contains(animation))continue;
                if (animation.Gender == LalafellGender.Female) continue;
                if (animation.VersionFamily == 0) animation.VersionFamily = animation.Id;
                var separate = animation.TargetKeys.Where(IsSeparate).ToList();
                if (separate.Count == 0) continue;
                var sources = CaptureSources(animation, files, original);
                var shared = animation.TargetKeys.Except(separate).ToList();
                AnimationCase male;
                if (shared.Count > 0)
                {
                    if (option.Animations.Any(a => a.VersionFamily == animation.VersionFamily && a.Gender == LalafellGender.Male)) continue;
                    male = Fresh(animation, next++, LalafellGender.Male, separate, sources, files);
                    RetainTargets(animation, shared);
                    option.Animations.Add(male);
                    added++;
                }
                else
                {
                    male = animation;
                    male.Gender = LalafellGender.Male;
                    male.Candidates = sources;
                }
                if (!settings.Female || option.Animations.Any(a => a.VersionFamily == male.VersionFamily && a.Gender == LalafellGender.Female)) continue;
                var female = Fresh(male, next++, LalafellGender.Female,
                    separate.Select(key => Target(key, LalafellGender.Female)).Distinct().ToList(), sources, files);
                option.Animations.Add(female);
                added++;
            }
            option.HadExistingLala = option.Animations.Any(a => a.HadExistingLala);
        }
        session.HadExistingLala = session.Options.Any(o => o.HadExistingLala);
        session.GenderSchemaVersion = 1;
        return added;
    }

    internal static bool IsSharedCreatedLip(AnimationCase animation)=>animation.ManualVocalTiming is not null
        &&animation.LipSyncBodyTargets is {Count:>0} body&&body.All(key=>!IsSeparate(key))
        &&animation.TargetKeys.All(key=>ModScanner.Normalize(key).Contains("/animation/f",StringComparison.Ordinal))
        &&animation.TargetKeys.Any(key=>ModScanner.Normalize(key).Contains("/c1101/",StringComparison.Ordinal))
        &&animation.TargetKeys.Any(key=>ModScanner.Normalize(key).Contains("/c1201/",StringComparison.Ordinal));

    private static List<Candidate> CaptureSources(AnimationCase animation, System.Text.Json.Nodes.JsonObject files,
        IReadOnlyDictionary<string, string>? originals)
    {
        string? Source(string key)
        {
            var path = originals?.GetValueOrDefault(key) ?? files[key]?.GetValue<string>();
            return path is not null && !ModScanner.Normalize(path).StartsWith("lalatrainer-all-mods/", StringComparison.Ordinal) ? path : null;
        }
        var result = animation.Candidates.Select(candidate => new Candidate
        {
            Race = candidate.Race, SourceKeys = candidate.SourceKeys.ToList(),
            SourceFiles = candidate.SourceKeys.Where(key => candidate.SourceFiles?.ContainsKey(key) == true || Source(key) is not null)
                .ToDictionary(key => key, key => candidate.SourceFiles?.GetValueOrDefault(key) ?? Source(key)!),
        }).ToList();
        foreach (var race in new[] { "C1101", "C1201" })
        {
            var targets = animation.TargetKeys.Select(key => Target(key, race == "C1201" ? LalafellGender.Female : LalafellGender.Male)).ToHashSet();
            var keys = files.Select(pair => pair.Key).Where(key => targets.Contains(ModScanner.Normalize(key)) && Source(key) is not null).ToList();
            if (keys.Count > 0 && result.All(candidate => candidate.Race != race))
                result.Add(new() { Race = race, SourceKeys = keys, SourceFiles = keys.ToDictionary(key => key, key => Source(key)!) });
        }
        return result;
    }
    private static AnimationCase Fresh(AnimationCase source, int id, LalafellGender gender, List<string> targets,
        List<Candidate> candidates, System.Text.Json.Nodes.JsonObject files) => new()
    {
        Id = id, VersionFamily = source.VersionFamily, Gender = gender, Destination = source.Destination,
        TargetKeys = targets, Candidates = JsonSerializer.Deserialize<List<Candidate>>(JsonSerializer.Serialize(candidates))!,
        PresentRaceCodes = source.PresentRaceCodes.ToList(),
        ResidentLipClip = source.ResidentLipClip,
        LipSyncConversionType = source.LipSyncConversionType,
        LipSyncResumeAfterChat = source.LipSyncResumeAfterChat,
        NaturalMouthOpening = source.NaturalMouthOpening,
        LegacyLipSync = source.LegacyLipSync,
        IsLipSync = source.ResidentLipClip is not null && source.IsLipSync,
        LipSyncBodyTargets = source.ResidentLipClip is null ? null : source.LipSyncBodyTargets?.Select(k => IsSeparate(k) ? Target(k,gender) : k).Distinct().ToList(),
        HadExistingLala = files.Any(pair => targets.Contains(ModScanner.Normalize(pair.Key))),
    };
    private static void RetainTargets(AnimationCase animation, List<string> targets)
    {
        animation.TargetKeys = targets;
        animation.GeneratedKeys = animation.GeneratedKeys.Where(key => targets.Contains(ModScanner.Normalize(key))).ToList();
        if (animation.PreparedTargetHashes is { } hashes)
        {
            animation.PreparedTargetHashes = hashes.Where(pair => targets.Contains(pair.Key)).ToDictionary();
            animation.PapTrials = animation.PapTrials?.Where(trial => animation.PreparedTargetHashes.ContainsValue(trial.PreparedHash)).ToList();
        }
    }
}
