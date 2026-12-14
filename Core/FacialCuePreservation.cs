using System.Text;

namespace LalaTrainer.Core;

// Scoped to one writer. Preserve only identified native face resources; a custom
// replacement needs its own retarget path, not trust in a matching model header.
internal sealed class FacialCuePreservation(Func<string, byte[]?> readGame, CancellationToken token)
{
    internal static void VerifyResource(byte[] animation, byte[] skeleton, string animationHash, string skeletonHash,
        YasMotionTransfer.FaceRig receivingRig, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ModScanner.Hash(animation) != animationHash || ModScanner.Hash(skeleton) != skeletonHash)
            throw new AnimationSafetyException("FacialCueChanged", "The original face animation or skeleton changed after validation. Choose a replacement expression or prepare it again.");
        PapInspector.PrepareSafeAnimation(animation, "BeforeFacialCuePlayback", token, receivingRig, repair: false);
    }

    private readonly Dictionary<(string Race, string Motion, string Library), List<ValidatedFacialResource>> cache = new();

    internal List<ValidatedFacialResource> ValidateForBody(string race, LalafellGender gender,
        PapInspector.ScheduledFacialCue cue, Func<string, byte[], bool> redirectMatches)
    {
        token.ThrowIfCancellationRequested();
        // A shared body path can be c1101 on either character. Each face race
        // needs its own native PAP/skeleton proof; never reuse the male proof.
        if (race is not ("c1101" or "c1201")) return [];
        return gender == LalafellGender.Shared
            ? new[] { "c1101", "c1201" }.SelectMany(target => Validate(target, cue, redirectMatches)).ToList()
            : Validate(race, cue, redirectMatches);
    }

    internal List<ValidatedFacialResource> Validate(string race, PapInspector.ScheduledFacialCue cue,
        Func<string, byte[], bool> redirectMatches)
    {
        token.ThrowIfCancellationRequested();
        if (race is not ("c1101" or "c1201") || cue.Library.Length is < 1 or > 100
            || cue.Library.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || cue.Motion != "cfxf_" + cue.Library) return [];
        var key = (race, cue.Motion, cue.Library);
        if (!cache.TryGetValue(key, out var resources))
        {
            resources = [];
            // Include both clans' face skeleton IDs. Some appearances resolve
            // to a shared low ID; retain the exact resource path in either case.
            foreach (var id in new[] { 1, 2, 3, 4, 101, 102, 103, 104 })
            {
                token.ThrowIfCancellationRequested();
                var face = $"f{id:D4}";
                var path = $"chara/human/{race}/animation/{face}/nonresident/{cue.Library}.pap";
                var skeletonPath = $"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb";
                try
                {
                    var bytes = readGame(path); var skeleton = readGame(skeletonPath);
                    if (bytes is not { Length: >= 66 and <= 8 * 1024 * 1024 } || skeleton is not { Length: > 0 and <= 2 * 1024 * 1024 }) continue;
                    var rig = PapInspector.ReadFaceRig(skeleton);
                    var info = PapInspector.InspectDiagnostic(bytes, PapInspector.AnimationEditValueLimit);
                    var motion = info.Motions.SingleOrDefault();
                    if (info.PapAnimationCount != 1 || info.DeclaredModel != race.ToUpperInvariant() || info.ModelType != 0 || info.Variant != 0
                        || motion is not { Blend: 1 } || motion.Binding != $"{race}{face}_0:mdl:j_kao"
                        || Encoding.ASCII.GetString(bytes, info.InfoOffset, 32).TrimEnd('\0') != cue.Motion) continue;
                    PapInspector.PrepareSafeAnimation(bytes, "FacialCueValidation", token, rig, repair: false);
                    resources.Add(new(path, info.FileHash, skeletonPath, ModScanner.Hash(skeleton)));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or OverflowException
                    or KeyNotFoundException or FormatException or IndexOutOfRangeException or NullReferenceException) { }
            }
            if (cache.Count >= 128) cache.Clear();
            cache[key] = resources;
        }
        // Check selected-option overrides separately from cached native evidence.
        foreach (var resource in resources)
        {
            token.ThrowIfCancellationRequested();
            var bytes = readGame(resource.GamePath); var skeleton = readGame(resource.SkeletonPath);
            if (bytes is null || skeleton is null || ModScanner.Hash(bytes) != resource.Hash || ModScanner.Hash(skeleton) != resource.SkeletonHash
                || !redirectMatches(resource.GamePath, bytes)
                || !redirectMatches(resource.SkeletonPath, skeleton)) return [];
        }
        return resources.ToList();
    }
}
