namespace LalaLabs;

internal static class StandingPose
{
    internal static int? Find(string path)
    {
        path = path.Replace('\\', '/').ToLowerInvariant();
        // The default standing stance lives in the resident library rather than
        // an emote/pose00 file, but still corresponds to /cpose index zero.
        if (path.Contains("/animation/a0001/bt_common/resident/",StringComparison.Ordinal)
            && path.EndsWith("/resident/idle.pap",StringComparison.Ordinal)) return 0;
        if (!path.Contains("/animation/a0001/bt_common/emote/", StringComparison.Ordinal)
            || !path.EndsWith(".pap", StringComparison.Ordinal)) return null;
        var file = Path.GetFileNameWithoutExtension(path);
        if (!file.StartsWith("pose", StringComparison.Ordinal) || file.Length < 6
            || !char.IsAsciiDigit(file[4]) || !char.IsAsciiDigit(file[5])) return null;
        var suffix = file[6..];
        return suffix is "" or "_start" or "_loop" or "_center_loop"
            ? (file[4] - '0') * 10 + file[5] - '0' : null;
    }
}
