namespace LalaLabs;

internal static class DozeLoopSelection
{
    internal static string SleepEntryNotice(bool enteredDoze) => enteredDoze
        ? "Sleep entry requested. Check the starting animation as your character lies down."
        : "This file changes the Sleep starting animation. Stand up, then press Test again to replay it.";
    internal const string Unavailable = "This character's available doze poses did not load the selected animation. It may belong to a different race or gender. Trigger it manually if you have a way to use that pose; the selected animation has not been automatically tested.";
    internal static bool Matches(IEnumerable<string> loaded,IEnumerable<string> expectedFiles)
    {
        var targets=expectedFiles.Select(Normalise).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return loaded.Any(p=>targets.Contains(Normalise(p)));
    }
    internal static bool IsTransition(string path)
    {
        var file=Path.GetFileNameWithoutExtension(path.Replace('\\','/'));
        return file.EndsWith("_start",StringComparison.OrdinalIgnoreCase) || file.Equals("idle",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool CanAdvance(int? current,int? leavingPose,IEnumerable<string> loaded,IEnumerable<string>? leavingPaths)
    {
        var paths=loaded.ToArray();
        if(!current.HasValue || current==leavingPose || paths.Length==0 || paths.Any(IsTransition))return false;
        // CurrentPose can advance while the old resource remains loaded. Do not
        // cycle again until we have actually observed the next animation.
        return leavingPaths is null || !paths.Select(Normalise).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(leavingPaths.Select(Normalise));
    }
    private static string Normalise(string path)=>path.Replace('\\','/');
}
