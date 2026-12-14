using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class VanillaModSlot
{
    internal VanillaModSource? Source;
    internal int Race, Gender, Pose;
    internal string[] Genders => Race == 0 ? ["Male & female", "Male", "Female"] : ["Male", "Female"];
    internal uint CopyModel => Source?.Expression != false ? 0 : Race == 0 && Gender == 0 ? 0
        : Gender == (Race == 0 ? 2 : 1) ? VanillaModCreation.CopyRaces[Race].Female : VanillaModCreation.CopyRaces[Race].Male;
    internal string CopyLabel => Source?.Expression == true ? "Lalafell expression"
        : VanillaModCreation.CopyRaces[Race].Name.Replace("Hyur · ", "", StringComparison.Ordinal) + " · " + Genders[Gender];
    internal VanillaModSource? Selection => Source is {} source
        ? VanillaModCreation.SelectPose(source, Pose) with { CopyModel = CopyModel } : null;
}

internal static partial class VanillaModCreation
{
    internal const string DuplicateSelectionNotice = "Only one version of each animation can be included. Choose a different animation.";

    internal static bool SameAnimation(VanillaModSource first, VanillaModSource second)
    {
        if(first.Id==second.Id||first.Name.Equals(second.Name,StringComparison.OrdinalIgnoreCase))return true;
        static string Family(string timeline)
        {
            timeline=ModScanner.Normalize(timeline);
            foreach(var suffix in new[]{"_start","_loop"})
                if(timeline.EndsWith(suffix,StringComparison.Ordinal))return timeline[..^suffix.Length];
            return timeline;
        }
        return first.Timelines.Select(Family).Intersect(second.Timelines.Select(Family),StringComparer.Ordinal).Any();
    }

    internal static void ValidateSelections(IReadOnlyList<VanillaModSource> sources)
    {
        if(sources.Count is <1 or >3)throw new UserNoticeException("Choose between one and three different animations.");
        for(var i=0;i<sources.Count;i++)
            if(sources.Take(i).Any(previous=>SameAnimation(previous,sources[i])))
                throw new UserNoticeException(DuplicateSelectionNotice);
    }

    internal static void ValidateTargets(IReadOnlyList<IReadOnlyCollection<string>> mappings)
    {
        var paths=new HashSet<string>(StringComparer.Ordinal);
        foreach(var selection in mappings)
            foreach(var path in selection)
                if(!paths.Add(ModScanner.Normalize(path)))
                    throw new UserNoticeException("Two selected animations replace the same game animation. Choose different animations. No mod was created.");
    }
}
