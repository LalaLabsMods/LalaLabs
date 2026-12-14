using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly Dictionary<(string Mod, int Option, string Emote), LalafellGender> reviewGenders = [];
    private bool UpgradeReviewGender(ModEntry mod, Review current)
    {
        var originals = backups.OriginalRedirects(mod, current);
        var changed=Conversion.UpgradeGenders(current, playbackSettings.LalafellConversion, option => originals.GetValueOrDefault(option.Id));
        AnimationSafetyList.Default.Apply(current,playbackSettings.EnableSafetyList,OperationToken,option=>originals.GetValueOrDefault(option.Id));
        return changed;
    }
    private void DrawGenderSettings()
    {
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Lalafell conversion");
        PadPlan(6);
        var settings = playbackSettings.LalafellConversion;
        ImGui.BeginDisabled(settingsWrite is not null || testing is not null || stage is not null || expressCommand is not null);
        try
        {
            foreach (var gender in new[] { LalafellGender.Male, LalafellGender.Female })
            {
                var enabled = gender == LalafellGender.Male ? settings.Male : settings.Female;
                var only = enabled && !(gender == LalafellGender.Male ? settings.Female : settings.Male);
                ImGui.BeginDisabled(only);
                var changed = ImGui.Checkbox(gender == LalafellGender.Male ? "Convert animations to male lala" : "Convert animations to female lala", ref enabled);
                ImGui.EndDisabled();
                if (only && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Keep at least one gender enabled.");
                if (changed)
                {
                    if (gender == LalafellGender.Male) settings.Male = enabled; else settings.Female = enabled;
                    settings.Validate();
                    reviewLayoutRevision++;
                    SavePlaybackSettings();
                }
            }
            PadPlan(6);
            var linked = settings.LinkVersions;
            if (ImGui.Checkbox("Link male and female conversions", ref linked))
            {
                settings.LinkVersions = linked;
                reviewLayoutRevision++;
                SavePlaybackSettings();
            }
            if (ImGui.IsItemHovered()) ShowTooltip("Apply compatible conversions and adjustments to both male and female versions. Tests use your default gender. Click an animation’s chain icon to edit each version separately or use LivePose. Existing separate edits are kept.");
            using (fonts?.Small.Push())
            {
                ImGui.PushTextWrapPos();
                try { ImGui.TextColored(Muted, "Compatible changes apply to both. Unlink an animation to use LivePose."); }
                finally { ImGui.PopTextWrapPos(); }
            }
            PadPlan(6);
            ImGui.TextUnformatted("Default version");
            foreach (var gender in new[] { LalafellGender.Male, LalafellGender.Female })
            {
                if (gender == LalafellGender.Female) ImGui.SameLine();
                ImGui.BeginDisabled(!settings.Includes(gender));
                if (DrawReviewButton(gender.ToString(), new Vector2(95, 28) * Scale, settings.Default == gender))
                {
                    settings.Default = gender;
                    reviewLayoutRevision++;
                    SavePlaybackSettings();
                }
                ImGui.EndDisabled();
            }
        }
        finally { ImGui.EndDisabled(); }
        ImGui.PushTextWrapPos();
        ImGui.TextColored(Muted, "Set which gender is the default active option during mod conversion.");
        ImGui.PopTextWrapPos();
        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
    }

    private ReviewTest SelectReviewGender(Review current, ReviewTest test, string emote)
    {
        var settings = playbackSettings.LalafellConversion;
        InitializeGenderLinks(test);
        var key = (current.Session.Directory, test.Option.Id, emote);
        var gender = GenderLinked(test) ? settings.Default : reviewGenders.GetValueOrDefault(key, settings.Default);
        if (!settings.Includes(gender)) gender = settings.Default;
        var available = test.Animations.Where(a => a.Gender != LalafellGender.Shared).Select(a => a.Gender).Distinct().ToArray();
        if (!available.Contains(gender) && available.Length > 0) gender = available[0];
        return test.ForGender(gender);
    }

    private void DrawReviewGender(Review current, ReviewTest test, string emote, Vector2 position)
    {
        var gender = test.Animations.FirstOrDefault(a => a.Gender != LalafellGender.Shared)?.Gender ?? LalafellGender.Shared;
        var other = gender == LalafellGender.Male ? LalafellGender.Female : LalafellGender.Male;
        var settings = playbackSettings.LalafellConversion;
        var linked = GenderLinked(test);
        var canSwitch = gender != LalafellGender.Shared && settings.Includes(other) && test.Versions.Any(a => a.Gender == other);
        var members = LinkedMembers(test);
        var canRelink = !linked && canSwitch && settings is { LinkVersions: true, Male: true, Female: true }
            && members.Select(a => a.Gender).Distinct().Count() == 2;
        ImGui.SetCursorScreenPos(position);
        ImGui.BeginDisabled(testing is not null || reloadPending);
        try
        {
            var clicked = canSwitch ? DrawReviewButton("##editing-gender", new Vector2(28 * Scale))
                : ImGui.InvisibleButton("##editing-gender", new Vector2(28 * Scale));
            var relink = canRelink && ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right);
            DrawGlyph(linked ? FontAwesomeIcon.Link : gender switch
            {
                LalafellGender.Male => FontAwesomeIcon.Mars,
                LalafellGender.Female => FontAwesomeIcon.Venus,
                _ => FontAwesomeIcon.VenusMars,
            }, position + new Vector2(14 * Scale), canSwitch ? Accent : Muted);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ShowTooltip(linked ? "Male and female linked. Testing " + gender.ToString().ToLowerInvariant() + ". Click to unlink and edit separately."
                    : gender == LalafellGender.Shared ? "Emote shared between male and female"
                    : $"Editing {gender.ToString().ToLowerInvariant()}" + (canSwitch ? $", click to switch to {other.ToString().ToLowerInvariant()}" : "")
                        + (canRelink ? "\nRight-click to re-link. Current edits are kept; future adjustments apply to both."
                            : canSwitch && !settings.LinkVersions ? "\nEnable linked conversions in Settings to link genders." : ""));
            if (relink)
            {
                EndTest();
                foreach (var animation in members) animation.LinkedGender = true;
                SaveGenderLinkState(current, test.Option);
                reviewLayoutRevision++;
                reviewFilterRevision++;
                return;
            }
            if (clicked && canSwitch)
            {
                EndTest();
                if (linked)
                {
                    foreach (var animation in LinkedMembers(test))
                    {
                        animation.LinkedGender = false;
                        animation.LinkedGenderNotice = null;
                    }
                    SaveGenderLinkState(current, test.Option);
                    reviewLayoutRevision++;
                    reviewFilterRevision++;
                    return;
                }
                reviewGenders[(current.Session.Directory, test.Option.Id, emote)] = other;
                reviewLayoutRevision++;
                reviewFilterRevision++;
            }
        }
        finally { ImGui.EndDisabled(); }
    }
}
