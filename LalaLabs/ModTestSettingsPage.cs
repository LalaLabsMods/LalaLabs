using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool modTestSettingsOpen;
    private string? modTestSettingsDirectory;
    private Guid modTestSettingsCollection;
    private readonly Dictionary<string, IReadOnlyDictionary<string, bool>> modTestEdits = new(StringComparer.Ordinal);
    private ModOptionConditions? modTestConditions;
    private ModOptionConditions.ExtraGroup[] modTestGroups = [];
    private Dictionary<string, IReadOnlyList<string>> modTestBaseline = new();
    private Dictionary<string, IReadOnlyList<string>> modTestDisplayBaseline = new();
    private IReadOnlyDictionary<string, (string[] Options, int Kind)> modTestAvailable = new Dictionary<string, (string[], int)>();

    private void ClearModTestSettings()
    {
        modTestSettingsOpen = false; modTestSettingsDirectory = null;
        modTestSettingsCollection = Guid.Empty;
        modTestEdits.Clear(); modTestConditions = null;
        modTestGroups = [];
    }

    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>>? TestSettingEdits(ModEntry mod)
    {
        if (modTestSettingsDirectory != mod.Directory || modTestConditions is null) return null;
        if (modTestSettingsCollection != penumbra.EditingCollection) { ClearModTestSettings(); return null; }
        return modTestConditions.CaptureTestSettings(modTestBaseline, modTestAvailable, modTestEdits);
    }

    private void OpenModTestSettings()
    {
        if (screen != Screen.Review || modBatch is not null || expressQueue is not null || stage is not null || review is null || selected is null) return;
        RequirePenumbraReady(selected);
        var collection = penumbra.EditingCollection;
        if (modTestSettingsDirectory != selected.Directory || modTestSettingsCollection != collection) ClearModTestSettings();
        var data = penumbra.ReadTestSettings(selected);
        modTestBaseline = data.Settings; modTestDisplayBaseline = data.Effective; modTestAvailable = data.Available;
        modTestConditions = new(review.Session);
        modTestSettingsDirectory = selected.Directory;
        modTestSettingsCollection = collection;
        // Reopening after a mod edit must always give users a way to clear stale overrides.
        try { RefreshModTestSettings(); }
        catch (UserNoticeException) { modTestEdits.Clear(); RefreshModTestSettings(); }
        modTestSettingsOpen = true;
    }

    private void RefreshModTestSettings()
    {
        if (modTestConditions is null) return;
        var copy = new Dictionary<string, IReadOnlyList<string>>(modTestDisplayBaseline);
        modTestConditions.ApplyTestSettings(copy, modTestAvailable, modTestConditions.CaptureTestSettings(modTestBaseline, modTestAvailable, modTestEdits));
        modTestGroups = modTestConditions.TestSettings(copy, modTestAvailable);
    }

    private void ChangeModTestSetting(string group, string value, bool enabled, bool multi)
    {
        if (modTestConditions is null) return;
        if (modTestSettingsCollection != penumbra.EditingCollection)
        {
            ClearModTestSettings();
            throw new UserNoticeException("Your Penumbra collection changed. Reopen Mod Settings.");
        }
        var edits = modTestEdits.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var changes = multi && edits.TryGetValue(group, out var prior) ? new Dictionary<string, bool>(prior) : new Dictionary<string, bool>();
        changes[value] = enabled; edits[group] = changes;
        var settings = new Dictionary<string, IReadOnlyList<string>>(modTestDisplayBaseline);
        modTestConditions.ApplyTestSettings(settings, modTestAvailable, modTestConditions.CaptureTestSettings(modTestBaseline, modTestAvailable, edits));
        modTestEdits.Clear(); foreach (var item in edits) modTestEdits.Add(item.Key, item.Value);
        RefreshModTestSettings();
    }

    private void DrawModTestSettings(Vector2 window, Vector2 size)
    {
        if (screen != Screen.Review || modBatch is not null || expressQueue is not null || review is null || selected?.Directory != modTestSettingsDirectory)
        { modTestSettingsOpen = false; return; }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { modTestSettingsOpen = false; return; }
        var scale = Scale;
        var panelSize = new Vector2(Math.Min(size.X - 26 * scale, 410 * scale), Math.Min(size.Y - 85 * scale, 470 * scale));
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 10 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.32f, .49f, .60f), 10 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(16, 15) * scale);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Mod Settings");
        var close = panel + new Vector2(panelSize.X - 35 * scale, 10 * scale);
        ImGui.SetCursorScreenPos(close);
        if (ImGui.InvisibleButton("Close##mod-settings", new Vector2(24 * scale))) modTestSettingsOpen = false;
        DrawGlyph(FontAwesomeIcon.Times, close + new Vector2(12 * scale), Muted);
        ImGui.SetCursorScreenPos(panel + new Vector2(16, 48) * scale);
        var width = panelSize.X - 32 * scale;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(7, 5) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ThemeColor(.12f, .20f, .26f));
        ImGui.PushStyleColor(ImGuiCol.Border, Accent with { W = .65f });
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent);
        try
        {
            var open = ImGui.BeginChild("mod-settings-content", new Vector2(width, panelSize.Y - 107 * scale), false);
            try
            {
                if (open && modTestConditions is not null)
                {
                    using (fonts?.Small.Push())
                    {
                        ImGui.TextColored(Muted, FitSingleLine(selected!.Name, width));
                        ImGui.TextWrapped("Changes apply temporarily during tests and revert when the conversion process ends. Your saved Penumbra settings won't change.");
                        ImGui.Spacing();
                        ImGui.TextColored(Muted, "Changes take effect on the next Test or Re-test.");
                    }
                    var groups = modTestGroups;
                    if (groups.Length == 0) ImGui.TextWrapped("This mod has no option groups.");
                    var index = 0;
                    foreach (var group in groups)
                    {
                        ImGui.PushID(index++);
                        try
                        {
                            PadPlan(10); ImGui.TextWrapped(group.Name);
                            if (group.Multi)
                                foreach (var value in group.Values)
                                {
                                    var selectedValue = value.Selected;
                                    var label = FitSingleLine(value.Name, Math.Max(1, width - 52 * scale));
                                    ImGui.BeginDisabled(value.Locked is not null);
                                    var changed = ImGui.Checkbox(label + "##" + value.Name, ref selectedValue);
                                    var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                                    ImGui.EndDisabled();
                                    if (value.Locked is not null) DrawSettingLock(value.Locked, hovered);
                                    else if (hovered && label != value.Name) ImGui.SetTooltip(value.Name);
                                    if (changed) Run(() => ChangeModTestSetting(group.Name, value.Name, selectedValue, true));
                                }
                            else
                            {
                                var dropdownLock = group.Locked ?? (group.Values.All(v => v.Locked is not null)
                                    ? group.Values.FirstOrDefault()?.Locked : null);
                                ImGui.BeginDisabled(dropdownLock is not null);
                                ImGui.SetNextItemWidth(Math.Max(1, width - 25 * scale));
                                if (ImGui.BeginCombo("##selection", group.Values.FirstOrDefault(v => v.Selected)?.Name ?? "Choose"))
                                {
                                    foreach (var value in group.Values)
                                    {
                                        ImGui.BeginDisabled(value.Locked is not null);
                                        var changed = ImGui.Selectable(value.Name, value.Selected);
                                        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                                        ImGui.EndDisabled();
                                        if (value.Locked is not null) DrawSettingLock(value.Locked, hovered);
                                        if (changed) Run(() => ChangeModTestSetting(group.Name, value.Name, true, false));
                                    }
                                    ImGui.EndCombo();
                                }
                                var comboHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                                ImGui.EndDisabled();
                                if (dropdownLock is not null) DrawSettingLock(dropdownLock, comboHovered);
                            }
                        }
                        finally { ImGui.PopID(); }
                    }
                }
            }
            finally { ImGui.EndChild(); }
        }
        finally { ImGui.PopStyleColor(3); ImGui.PopStyleVar(2); }
        ImGui.SetCursorScreenPos(panel + new Vector2(16 * scale, panelSize.Y - 44 * scale));
        var buttonWidth = (width - 8 * scale) / 2;
        if (DrawReviewButton("Reset##mod-settings", new Vector2(buttonWidth, 30 * scale)))
        { modTestEdits.Clear(); RefreshModTestSettings(); }
        ImGui.SameLine(0, 8 * scale);
        if (DrawReviewButton("Done##mod-settings", new Vector2(buttonWidth, 30 * scale))) modTestSettingsOpen = false;
    }

    private void DrawSettingLock(string reason, bool hovered)
    {
        ImGui.SameLine();
        var at = ImGui.GetCursorScreenPos(); var height = ImGui.GetTextLineHeight();
        ImGui.Dummy(new Vector2(16 * Scale, height));
        DrawGlyph(FontAwesomeIcon.Lock, at + new Vector2(7 * Scale, height / 2), Muted with { W = .55f });
        if (hovered || ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 270 * Scale);
            ImGui.TextWrapped(reason);
            ImGui.PopTextWrapPos(); ImGui.EndTooltip();
        }
    }
}
