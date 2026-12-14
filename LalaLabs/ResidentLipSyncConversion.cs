using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed partial class FacialConversion
{
    private static readonly Regex ResidentFacePath = new(@"^chara/human/c\d{4}/animation/f\d{4}/resident/face\.pap$", RegexOptions.CultureInvariant);
    private static string ResidentTarget(string source, string library, LalafellGender gender)
        => LalafellVersions.Target(ModScanner.Normalize(source).Replace("/resident/face.pap", $"/nonresident/{library}.pap", StringComparison.Ordinal), gender);

    private void FindLegacyStandaloneLipSyncs(Review review)
    {
        var inspected = new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, animation) in review.Rows.Where(r => r.Animation.IsLipSync && r.Animation.ResidentLipClip is null))
        {
            animation.LegacyLipSync = animation.Candidates.SelectMany(c => c.SourceKeys).Any(key =>
            {
                token.ThrowIfCancellationRequested();
                if (ModScanner.Files(review.Session,option)[key]?.GetValue<string>() is not { } relative) return false;
                if (inspected.TryGetValue(relative,out var found)) return found;
                try
                {
                    var path = SampleCollector.ResolveLocalPap(review.Session.Directory,relative);
                    return inspected[relative] = new FileInfo(path).Length <= 8*1024*1024
                        && PapInspector.IsLegacyMouthClip(File.ReadAllBytes(path));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException
                    or KeyNotFoundException or InvalidCastException)
                { return inspected[relative] = false; }
            });
            if (!animation.LegacyLipSync) continue;
            animation.LipSyncFullFace = false;
        }
    }

    private void RemoveUnavailableLipTargets(Review review)
        => RemoveUnavailableLipTargets(review.Rows.Select(row => row.Animation));

    private void RemoveUnavailableLipTargets(IEnumerable<AnimationCase> animations)
    {
        var rows = animations.Where(a => a.IsLipSync && a.TargetKeys.Count > 0).ToArray();
        foreach (var group in rows.GroupBy(a => Path.GetFileNameWithoutExtension(a.TargetKeys[0])))
        {
            // Authored race-specific variants do not all have a Lalafell face.
            // Partial existing Lalafell support can coexist with additional
            // source-race variants. Filter those rows too; existing support does
            // not make every generated face ID a valid receiving skeleton.
            var available = group.SelectMany(a => a.TargetKeys).Distinct().Where(target =>
            {
                token.ThrowIfCancellationRequested();
                var face = FacePath().Match(target).Groups["face"].Value;
                var race = FacePath().Match(target).Groups["race"].Value;
                return readGameFile($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb") is { Length: >0 };
            }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // If game data is unavailable altogether, leave the normal preparation
            // error in place rather than classifying every row as an absent variant.
            if (available.Count == 0) continue;
            foreach (var animation in group)
            {
                var targets = animation.TargetKeys.Where(available.Contains).ToList();
                if (targets.Count == 0)
                { animation.ConversionSkipped = true; animation.Status = "No matching Lalafell face variant."; }
                else animation.TargetKeys = targets;
            }
        }
    }

    private void FindResidentLipSyncs(Review review)
    {
        ResetMissingResidentMappings(review);
        var residents = review.Rows.Where(row => !row.Animation.SafetyBlocked && row.Animation.ResidentLipClip is null && row.Animation.TargetKeys.Count > 0
            && row.Animation.TargetKeys.All(k => ResidentFacePath.IsMatch(ModScanner.Normalize(k)))).ToArray();
        if (residents.Length == 0) return;
        var calls = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var inspected = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        byte[] Read(string relative, int limit = 8 * 1024 * 1024)
        {
            var path = SampleCollector.ResolveLocalPap(review.Session.Directory, relative);
            if (new FileInfo(path).Length > limit) throw new InvalidDataException("Resident lip-sync source exceeds the size limit.");
            return File.ReadAllBytes(path);
        }
        foreach (var (option, body) in review.Rows.Where(row => !row.Animation.SafetyBlocked && ExpressionConversion.IsBody(row.Animation)))
        foreach (var key in body.Candidates.SelectMany(c => c.SourceKeys).Concat(body.TargetKeys).Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (ModScanner.Files(review.Session, option)[key]?.GetValue<string>() is not { } path) continue;
            try
            {
                if (!inspected.TryGetValue(path, out var names)) inspected[path] = names = PapInspector.ScheduledLipClips(Read(path, PapInspector.AnimationEditByteLimit));
                foreach (var name in names)
                {
                    if (!calls.TryGetValue(name, out var targets)) calls[name] = targets = new(StringComparer.OrdinalIgnoreCase);
                    targets.UnionWith(body.TargetKeys);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { }
        }
        inspected.Clear();
        var uncompressedPaths=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (option, animation) in residents)
        {
            var matches = new HashSet<string>(StringComparer.Ordinal);
            var uncompressedMatches=new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in animation.Candidates.SelectMany(c => c.SourceKeys).Concat(animation.TargetKeys).Distinct())
            {
                token.ThrowIfCancellationRequested();
                if (ModScanner.Files(review.Session, option)[key]?.GetValue<string>() is not { } path) continue;
                try
                {
                    if (!inspected.TryGetValue(path, out var names))
                    {
                        var bytes=Read(path);inspected[path]=names=PapInspector.ResidentLipClips(bytes);
                        var info=PapInspector.InspectDiagnostic(bytes,allowPredictivePadding:true);
                        uncompressedPaths[path]=info.Motions.Where(m=>m.Codec=="hkaInterleavedUncompressedAnimation")
                            .Select(m=>System.Text.Encoding.ASCII.GetString(bytes,info.InfoOffset+m.Index*40,32).TrimEnd('\0')).ToHashSet();
                    }
                    matches.UnionWith(names.Where(calls.ContainsKey));
                    uncompressedMatches.UnionWith(uncompressedPaths[path]);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException) { }
            }
            // Do not guess between multiple custom performances in one bundle.
            if (matches.Count != 1) continue;
            var clip = matches.Single();
            var library = $"llr_{option.Id:x}_{clip[5..]}";
            if (library.Length > 26) continue;
            animation.ResidentLipClip = clip;
            animation.ResidentLipUncompressed=uncompressedMatches.Contains(clip);
            animation.IsLipSync = true;
            animation.LipSyncFullFace = false;
            animation.LipSyncBodyTargets = calls[clip].Order(StringComparer.Ordinal).ToList();
            ResetResidentPreparation(animation);
            var targets = animation.TargetKeys.Select(k => ResidentTarget(k, library, animation.Gender)).Where(target =>
            {
                var face = FacePath().Match(target).Groups["face"].Value;
                var race = LalafellVersions.Race(animation.Gender);
                return readGameFile($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb") is { Length: > 0 };
            }).ToList();
            if (targets.Count == 0)
            {
                animation.ConversionSkipped = true;
                animation.Status = "No matching Lalafell face variant.";
            }
            else animation.TargetKeys = targets;
            animation.HadExistingLala = false;
            animation.FaceVanillaAvailable = false;
        }
    }

    internal static void ResetMissingResidentMappings(Review review)
    {
        foreach (var (option, animation) in review.Rows.Where(r => r.Animation.ResidentLipClip is not null))
        {
            var files = ModScanner.Files(review.Session,option);
            if ((animation.Awaiting || animation.PapTrials is { Count: > 0 })
                && animation.TargetKeys.Any(k => files[k] is null)) ResetResidentPreparation(animation);
        }
    }

    private static void ResetResidentPreparation(AnimationCase animation)
    {
        // A resident bundle's prepared status cannot be reused after changing its
        // target to a new private mouth library which has not been generated yet.
        animation.Awaiting = animation.ExistingTrial = animation.Worked = animation.Checked = false;
        animation.AlternativesExhausted = animation.RestartConversion = false;
        animation.Feedback = AnimationFeedback.NotTested;
        animation.PapTrials = null; animation.PreparedTargetHashes = null; animation.PapContentFingerprint = null;
        animation.GeneratedKeys.Clear(); animation.FaceSources = null; animation.ExpressionBasePaths = null;
        animation.FaceRetargetUnavailable = animation.FaceUsesVanilla = animation.LipSyncFullFace = false;
        animation.FaceAdjustment = 0; animation.FaceAdjustmentCount = 1;
        animation.LipSyncDeferred = true;
        animation.Status = "Choose Mouth Only to prepare this resident lip sync.";
    }

    private byte[] PrepareResidentMouth(byte[] bytes, AnimationCase animation, string library,
        YasMotionTransfer.FaceRig target, string binding)
    {
        if (animation.LipSyncFullFace) throw new InvalidDataException("Legacy lip-sync libraries support Mouth Only. Full Face is unavailable.");
        var isolated = animation.ResidentLipClip is not null
            ? PapInspector.ExtractResidentLip(bytes, animation.ResidentLipClip, library, token)
            : PapInspector.ExtractLegacyMouth(bytes);
        // The supported legacy 22-bone definitions are retained game assets. They
        // are used only for decoding, never installed over a player's skeleton.
        var model = PapInspector.InspectDiagnostic(isolated, allowPredictivePadding:true).DeclaredModel.ToLowerInvariant();
        var legacyFace = model switch { "c0101" => "f0206", "c0701" => "f0203", "c0801" => "f0204",
            _ => throw new InvalidDataException("No verified legacy mouth reference is available for this source race.") };
        var legacyPath = $"chara/human/{model}/skeleton/face/{legacyFace}/skl_{model}{legacyFace}.sklb";
        var skeleton = GameFile(legacyPath);
        var rig = PapInspector.ReadFaceRig(skeleton);
        var info = PapInspector.InspectDiagnostic(isolated, allowPredictivePadding:true);
        var sampled=info.Motions.Single().Codec=="hkaInterleavedUncompressedAnimation"
            ? PapInspector.ReadResidentMouthFrames(isolated,rig,token)
            : sampleFace is null ? throw new InvalidDataException("Resident mouth sampling is unavailable.")
            : preparationCache is null ? sampleFace(isolated, info, skeleton, token)
                : preparationCache.Sample(isolated, info, skeleton, sampleFace, token);
        var prepared=PapInspector.RetargetResidentMouth(isolated, rig, target, binding, sampled.Poses, sampled.Bones,
            animation.LipSyncConversionType == 2 ? 1 : animation.LipSyncMouthOpening / 100f,
            animation.LipSyncConversionType == 2 ? 0 : animation.LipSyncOuterLipFollow / 100f, token);
        if (animation.LipSyncConversionType == 2)
            prepared = PapInspector.NaturalMouth(prepared, target, animation.NaturalMouthOpening / 100f, PapInspector.NaturalMouthDefaultFollow, token);
        return animation.ResidentLipUncompressed ? PapInspector.MakeResidentLipAdditive(prepared,target,token) : prepared;
    }

    private static byte[] ResidentBodyTemplate(Conversion conversion,TestOption lipOption,AnimationCase lip,CancellationToken token)
    {
        foreach(var (option,body) in conversion.Review.Rows.Where(r=>ExpressionConversion.IsBody(r.Animation)
            // Always-active content can supply a schedule for a separate optional
            // face value. Never borrow one from a mutually exclusive sibling value.
            && (r.Option.Id==lipOption.Id || r.Option.NodePath.Length==0 || r.Option.NodePath is ["DefaultData"])
            && r.Animation.TargetKeys.Any(k=>lip.LipSyncBodyTargets?.Contains(k)==true))
            .OrderBy(r=>r.Option.Id==lipOption.Id?0:1))
        foreach(var key in body.Candidates.SelectMany(c=>c.SourceKeys).Concat(body.TargetKeys).Distinct())
        {
            token.ThrowIfCancellationRequested();
            var relative=body.Candidates.Select(c=>c.SourceFiles?.GetValueOrDefault(key)).FirstOrDefault(p=>p is not null)
                ?? ModScanner.Files(conversion.Review.Session,option)[key]?.GetValue<string>();
            if(relative is null)continue;
            var bytes=conversion.Writer.ReadPreparedAsset(relative);
            if(!PapInspector.ScheduledLipClips(bytes).Contains(lip.ResidentLipClip))continue;
            _=PapInspector.ResidentLipCompanions(bytes,lip.ResidentLipClip!);
            var local=SampleCollector.ResolveLocalPap(conversion.Review.Session.Directory,relative);
            if(File.Exists(local))conversion.Writer.TrackFaceSource(local,ModScanner.Hash(bytes));
            return bytes;
        }
        throw new InvalidDataException("The uncompressed resident mouth performance has no matching body schedule in this option.");
    }
}
