using Dalamud.Interface;
using Dalamud.Plugin.Services;
using LalaTrainer.Core;
using Lumina.Excel.Sheets;

namespace LalaLabs;

internal sealed record EmoteDisplay(string Name, uint Icon, Emote? Emote, string Command, string? ManualTestHint = null,
    int? GroundSitPose = null, FontAwesomeIcon FallbackIcon = FontAwesomeIcon.Folder, FurniturePose? Furniture = null,
    int? StandingPose = null);

internal sealed class Emotes(IDataManager data)
{
    private readonly Dictionary<string, List<EmoteDisplay>> timelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EmoteDisplay> commands = new(StringComparer.OrdinalIgnoreCase);
    private bool loaded;
    private VanillaExpression[]? expressions;
    private VanillaModSource[]? creationSources;
    private readonly object creationSourcesGate=new();

    internal VanillaModSource[] CreationSources(CancellationToken token=default)
    {
        lock(creationSourcesGate)
        {
        token.ThrowIfCancellationRequested();
        return creationSources??=data.GetExcelSheet<Emote>()
        .Select(e=>{token.ThrowIfCancellationRequested();return e;})
        .Where(e=>!string.IsNullOrWhiteSpace(e.Name.ToString()))
        .Select(e=>new VanillaModSource(e.RowId,e.Name.ToString(),e.TextCommand.ValueNullable?.Command.ToString()??"",e.Icon,e.EmoteCategory.RowId==3,
            e.ActionTimeline.Select(t=>t.ValueNullable?.Key.ToString().Replace('\\','/').Trim('/')??"")
                .Where(k=>k.StartsWith("emote/",StringComparison.Ordinal)||k.StartsWith("emote_sp/",StringComparison.Ordinal)||k.StartsWith("facial/pose/",StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal).ToArray()))
        // The ordinary Change Pose row has no ActionTimeline. Its native
        // standing poses are files, rather than separate public emote rows.
        .Select(VanillaModCreation.WithPoseChoices)
        .Where(e=>e.Timelines.Length>0)
        .Where(e=>e.Id is not (218 or 219))
        .Select(e=>e with{Unavailable=e.Expression&&!e.Timelines.Where(k=>k.StartsWith("facial/pose/",StringComparison.Ordinal))
            .SelectMany(k=>VanillaModCreation.FaceCandidates(k[12..]))
            .Any(stem=>data.FileExists($"chara/human/c1101/animation/f0002/nonresident/{stem}.pap"))?VanillaModCreation.SharedExpressionNotice:null})
        .OrderBy(e=>e.Name).ToArray();
        }
    }

    internal uint CommandIcon(string command)
    {Load();return commands.GetValueOrDefault(command)?.Icon??0;}

    internal EmoteDisplay CreationDisplay(VanillaModSource source)=>new(source.Name,source.Icon,
        data.GetExcelSheet<Emote>().GetRow(source.Id),source.Command);

    internal IEnumerable<(ushort Id,string Key)> LivePoseTimelines() => data.GetExcelSheet<ActionTimeline>()
        .Where(t => t.RowId <= ushort.MaxValue).Select(t => ((ushort)t.RowId,t.Key.ToString()));

    public IReadOnlyList<VanillaExpression> Expressions() => expressions ??= data.GetExcelSheet<Emote>()
        .Where(emote => emote.EmoteCategory.RowId == 3 && !string.IsNullOrWhiteSpace(emote.Name.ToString()))
        .Select(emote => new VanillaExpression(emote.RowId, emote.Name.ToString(), emote.Icon,
            emote.ActionTimeline.Select(reference => reference.ValueNullable?.Key.ToString())
                .FirstOrDefault(key => key?.StartsWith("facial/pose/", StringComparison.Ordinal) == true)?[12..] ?? ""))
        .Where(expression => expression.Stem.Length > 0).OrderBy(expression => expression.Name).ToArray();

    private void Load()
    {
        if (loaded) return;
        foreach (var emote in data.GetExcelSheet<Emote>())
        {
            var name = emote.Name.ToString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var command = emote.TextCommand.ValueNullable?.Command.ToString() ?? "";
            var fallback = command.ToLowerInvariant() switch
            {
                "/cpose" or "/changepose" => FontAwesomeIcon.SyncAlt,
                "/doze" or "/sleep" => FontAwesomeIcon.Bed,
                _ => name switch
                {
                    "Change Pose" => FontAwesomeIcon.SyncAlt,
                    "Sleep" or "Doze" => FontAwesomeIcon.Bed,
                    _ => FontAwesomeIcon.Folder,
                },
            };
            var display = new EmoteDisplay(name, emote.Icon, emote, command, FallbackIcon: fallback);
            if (command.StartsWith('/')) commands.TryAdd(command, display);
            foreach (var reference in emote.ActionTimeline)
            {
                if (reference.ValueNullable is not { } timeline) continue;
                var key = timeline.Key.ToString().Replace('\\', '/').Trim('/');
                if (!timelines.TryGetValue(key, out var entries)) timelines[key] = entries = [];
                if (entries.All(x => x.Emote?.RowId != emote.RowId)) entries.Add(display);
            }
        }
        loaded = true;
    }

    public EmoteDisplay Find(AnimationCase animation)
    {
        if (animation.IsLipSync && animation.LipSyncBodyTargets is { Count: > 0 } bodyTargets)
        {
            var body = Find(new AnimationCase { TargetKeys = bodyTargets });
            return body with { Name = $"Lip sync · {body.Name}" };
        }
        Load();
        var matches = new Dictionary<uint, EmoteDisplay>();
        var expressions = new Dictionary<uint, EmoteDisplay>();
        string fileName = "Unknown animation";
        var walkRun = false;
        foreach (var gamePath in animation.TargetKeys)
        {
            var path = ModScanner.Normalize(gamePath);
            var file = Path.GetFileNameWithoutExtension(path);
            if (StandingPose.Find(path) is { } standing)
                return new($"Change Pose · Pose {standing}", commands.GetValueOrDefault("/cpose")?.Icon ?? 0,
                    null, "/cpose", FallbackIcon: FontAwesomeIcon.SyncAlt, StandingPose: standing);
            if (FurniturePose.Find(path) is { } furniture)
            {
                var command = furniture.SeatedCommand ?? (furniture.Stance == FurnitureStance.ChairSit ? "/sit" : "/doze");
                var iconCommand = furniture.SeatedCommand ?? (furniture.Stance == FurnitureStance.ChairSit ? "/lounge" : command);
                var title = furniture.SeatedName is { } seatedName ? $"{seatedName} · While sitting"
                    : file is "bed_liedown_start" or "bed_liedown_loop" ? "Sleep"
                    : $"{(furniture.Stance == FurnitureStance.ChairSit ? "Chair Sit" : "Doze")} · Pose {furniture.Pose}";
                return new(title,
                    commands.GetValueOrDefault(iconCommand)?.Icon ?? 0,
                    furniture.SeatedCommand is null ? null : commands.GetValueOrDefault(command)?.Emote, command,
                    FallbackIcon: furniture.Stance == FurnitureStance.ChairSit ? FontAwesomeIcon.Chair : FontAwesomeIcon.Bed,
                    Furniture: furniture);
            }
            fileName = file;
            walkRun |= path.EndsWith("/resident/move_a.pap", StringComparison.Ordinal);
            if (path.EndsWith("/emote/jmn.pap", StringComparison.Ordinal))
                return GroundSit(0);
            if (file.StartsWith("j_pose", StringComparison.Ordinal) && file.Length >= 8
                && int.TryParse(file.AsSpan(6, 2), out var pose))
                return GroundSit(pose);
            if (IsFacePosePath(path))
            {
                var facialEntries=timelines.GetValueOrDefault($"facial/pose/{file}")
                    ??timelines.Where(p=>p.Key.StartsWith($"facial/pose/{file}_",StringComparison.OrdinalIgnoreCase))
                        .SelectMany(p=>p.Value).DistinctBy(e=>e.Emote?.RowId).ToList();
                if (facialEntries.Count>0)
                    foreach (var entry in facialEntries)
                        if (entry.Emote is { } expression && expression.EmoteCategory.RowId == 3)
                            expressions.TryAdd(expression.RowId, entry);
                continue;
            }
            var start = path.IndexOf("/bt_common/", StringComparison.Ordinal);
            var key = start < 0 ? path[..^4] : path[(start + 11)..^4];
            if (timelines.TryGetValue(key, out var entries))
                foreach (var entry in entries) matches.TryAdd(entry.Emote!.Value.RowId, entry);
        }
        if (matches.Count == 0 && walkRun)
            return new("Walk / Run (move_a)", 0, null, "", "Walk or run in game to test this animation.",
                FallbackIcon: FontAwesomeIcon.ShoePrints);
        if (matches.Count == 0) matches = expressions;
        if (matches.Count == 1 && matches.Values.Single() is { Command: "/sit" or "/doze" } matched)
            return matched with { Furniture = new(matched.Command == "/sit" ? FurnitureStance.ChairSit : FurnitureStance.Doze, 0) };
        return matches.Count == 1 ? matches.Values.Single()
            : new(matches.Count > 1 ? "Multiple matching emotes" : fileName, matches.Values.FirstOrDefault()?.Icon ?? 0, null, "");
    }

    private static bool IsFacePosePath(string path)
    {
        const string face = "/animation/f";
        var start = path.IndexOf(face, StringComparison.Ordinal);
        if (start < 0) return false;

        var relative = path.AsSpan(start + face.Length);
        return relative.Length > 4 && relative[..4].IndexOfAnyExceptInRange('0', '9') < 0
            && relative[4..].StartsWith("/nonresident/", StringComparison.Ordinal);
    }

    private EmoteDisplay GroundSit(int pose) => new($"Ground Sit · Pose {pose}", commands.GetValueOrDefault("/groundsit")?.Icon
        ?? commands.GetValueOrDefault("/sit")?.Icon ?? 0, null, "/groundsit", GroundSitPose: pose);
}
