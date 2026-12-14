using Dalamud.Bindings.ImGui;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void CheckReviewSafety(ModEntry mod,Review current,CancellationToken token)
    {
        var originals=playbackSettings.EnableSafetyList?backups.OriginalRedirects(mod,current):null;
        AnimationSafetyList.Default.Apply(current,playbackSettings.EnableSafetyList,token,option=>originals?.GetValueOrDefault(option.Id));
    }
    private static string SafetyNoticeText(int count)
        => $"{count} animation {(count==1?"option":"options")} blocked by safety list";

    private void DrawSafetyNotice(Review current)
    {
        var count=current.SafetyBlockedCount;
        if(count<=0) return;
        DrawWarningBar(SafetyNoticeText(count));
        if(ImGui.IsItemHovered()) ShowTooltip("Matching animation options are hidden from LalaLabs because they are on the crash safety list. You can disable this filter in Settings. Existing Penumbra redirects are not changed.");
        PadPlan(6);
    }
    private void DrawSafetySettings()
    {
        using(fonts?.Action.Push()) ImGui.TextUnformatted("Animation Safety Block List");
        PadPlan(6);
        ImGui.BeginDisabled(settingsWrite is not null || stage is not null || testing is not null || expressCommand is not null || expressPreparation is not null);
        try
        {
            var enabled=playbackSettings.EnableSafetyList;
            if(ImGui.Checkbox("Enable Block List",ref enabled))
            {
                playbackSettings.EnableSafetyList=enabled;
                expressReady.Clear();
                SavePlaybackSettings();
                ReturnToMods();
            }
        }
        finally {ImGui.EndDisabled();}
        using(fonts?.Small.Push()) ImGui.TextWrapped("This list automatically blocks animations known to cause crashes from being tested, converted or viewed within LalaLabs.\n\nWe don't remove the animation and so you can still use them as normal directly via Penumbra.");
        PadPlan(18);ImGui.Separator();PadPlan(14);
    }
}
