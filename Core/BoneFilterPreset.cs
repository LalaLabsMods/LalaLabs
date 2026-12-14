namespace LalaTrainer.Core;

// Portable selections: never persist rig-specific indices or animation paths.
public sealed class BoneFilterPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> Bones { get; set; } = [];
    public BoneFilterMode Mode { get; set; }

    // The caller persists the returned initialization state with the presets.
    // Once initialized, even an empty collection is an intentional user choice.
    public static bool AddStarterPresets(List<BoneFilterPreset> presets, bool initialized)
    {
        if (initialized) return false;
        if (!presets.Any(p => p.Id == "starter-remove-ears"
            || string.Equals(p.Name, "Remove Ears", StringComparison.OrdinalIgnoreCase)))
            presets.Add(new()
            {
                Id = "starter-remove-ears",
                Name = "Remove Ears",
                Bones = ["j_mimi_l", "j_mimi_r"],
                Mode = BoneFilterMode.RemoveAnimation,
            });
        return true;
    }

    public static List<BoneFilterPreset> Normalize(IEnumerable<BoneFilterPreset>? presets)
    {
        var result = new List<BoneFilterPreset>();
        foreach (var preset in presets ?? [])
        {
            if (preset is null || string.IsNullOrWhiteSpace(preset.Name)) continue;
            preset.Name = preset.Name.Trim();
            preset.Bones = (preset.Bones ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();
            if (!Enum.IsDefined(preset.Mode)) preset.Mode = BoneFilterMode.RemoveAnimation;
            if (string.IsNullOrWhiteSpace(preset.Id) || result.Any(p => p.Id == preset.Id)) preset.Id = Guid.NewGuid().ToString("N");
            result.Add(preset);
        }
        return result;
    }

    public (string[] Matched, string[] Unavailable) Match(IEnumerable<string> available)
    {
        var names = available.ToHashSet(StringComparer.Ordinal);
        return (Bones.Where(names.Contains).Distinct(StringComparer.Ordinal).ToArray(),
            Bones.Where(n => !names.Contains(n)).Distinct(StringComparer.Ordinal).ToArray());
    }
}
