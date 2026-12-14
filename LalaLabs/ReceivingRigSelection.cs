using System.Text.RegularExpressions;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record ReceivingRig(int Partial, string Path, int Bones);

internal static class ReceivingRigSelection
{
    internal static ReceivingRig Select(string animationPath, IReadOnlyList<ReceivingRig> rigs)
    {
        var part = Regex.Match(ModScanner.Normalize(animationPath), @"/animation/(?<kind>[afh])(?<id>\d{4})/",RegexOptions.CultureInvariant);
        if (!part.Success) throw new AnimationSafetyException("UnknownReceivingRig","This animation's receiving skeleton could not be identified safely. No test was started.");
        var kind = part.Groups["kind"].Value;
        // Human partial zero is the body. Its resolver may already return a
        // Penumbra-local path, so a '/skeleton/base/' substring is not identity.
        var matches = kind == "a"
            ? rigs.Where(r=>r.Partial == 0).ToArray()
            : rigs.Where(r=>ModScanner.Normalize(r.Path).Contains($"/skeleton/{(kind == "f" ? "face" : "hair")}/{kind}{part.Groups["id"].Value}/",StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1 || matches[0].Bones is < 1 or > 4096 || string.IsNullOrWhiteSpace(matches[0].Path))
        {
            var animationPart = kind + part.Groups["id"].Value;
            var file = Path.GetFileName(ModScanner.Normalize(animationPath));
            AnimationSafetyLog.Add(new("ReceivingRigSelection","Blocked","AmbiguousReceivingRig",
                $"Animation part {animationPart}; matching rigs: {matches.Length}; loaded partials: {rigs.Count}; "
                + $"primary body partials: {rigs.Count(r=>r.Partial==0)}; "
                + $"face partials: {rigs.Count(r=>ModScanner.Normalize(r.Path).Contains("/skeleton/face/",StringComparison.Ordinal))}; "
                + $"hair partials: {rigs.Count(r=>ModScanner.Normalize(r.Path).Contains("/skeleton/hair/",StringComparison.Ordinal))}.",""));
            throw new AnimationSafetyException("AmbiguousReceivingRig",
                $"The receiving rig for {animationPart} / {file} is unavailable or ambiguous ({matches.Length} matches). No test was started.");
        }
        return matches[0];
    }
}
