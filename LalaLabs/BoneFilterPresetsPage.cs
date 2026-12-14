using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private string? bonePresetId;
    private string[] bonePresetUnavailable = [];
    private string bonePresetName = "";
    private string bonePresetEdit = "";

    private void LoadBonePreset(BoneFilterPreset preset, BoneFilterPicker picker)
    {
        bonePresetId = preset.Id;
        boneFilterMode = preset.Mode;
        var match = preset.Match(picker.Bones.Where(b => b.Identified &&
            (preset.Mode == BoneFilterMode.HoldNeutral || b.Animated)).Select(b => b.Name));
        selectedFilterBones.Clear();
        selectedFilterBones.UnionWith(match.Matched);
        bonePresetUnavailable = match.Unavailable;
    }

    private void DrawBonePresets(BoneFilterPicker picker, Vector2 start, float width)
    {
        var scale = Scale;
        var presets = playbackSettings.BoneFilterPresets;
        var selected = presets.FirstOrDefault(p => p.Id == bonePresetId);
        using var font = fonts?.Body.Push();
        ImGui.SetCursorScreenPos(start + new Vector2(0, 6 * scale));
        ImGui.TextColored(Muted, "Preset");
        ImGui.SetCursorScreenPos(start + new Vector2(47 * scale, 0));
        PushBoneComboStyle(scale);
        try
        {
            ImGui.SetNextItemWidth(width - 113 * scale);
            if (ImGui.BeginCombo("##bone-presets", selected?.Name ?? "Custom selection"))
            {
                if (ImGui.Selectable("Custom selection", selected is null))
                {
                    bonePresetId = null;
                    bonePresetUnavailable = [];
                }
                if (presets.Count == 0) ImGui.TextDisabled("Save a selection to create a preset.");
                foreach (var preset in presets)
                    if (ImGui.Selectable(preset.Name + "##" + preset.Id, preset == selected)) LoadBonePreset(preset, picker);
                ImGui.EndCombo();
            }

            ImGui.SetCursorScreenPos(start + new Vector2(width - 60 * scale, 0));
            if (BonePresetIcon("save-preset", FontAwesomeIcon.Save, "Save selection as a new preset",
                settingsWrite is null && selectedFilterBones.Count > 0))
            {
                bonePresetEdit = "Save";
                bonePresetName = "";
            }
            ImGui.SetCursorScreenPos(start + new Vector2(width - 28 * scale, 0));
            if (BonePresetIcon("manage-presets", FontAwesomeIcon.EllipsisH, "Manage selected preset", selected is not null && settingsWrite is null))
            { bonePresetEdit = ""; ImGui.OpenPopup("bone-preset-manage"); }
            var menuWidth = Math.Min(width, 190 * scale);
            ImGui.SetNextWindowSize(new Vector2(menuWidth, 0), ImGuiCond.Always);
            ImGui.SetNextWindowPos(SnapToPixel(start + new Vector2(width - menuWidth, 32 * scale)), ImGuiCond.Always);
            if (ImGui.BeginPopup("bone-preset-manage"))
            {
                if (selected is not null)
                {
                    if (ImGui.Selectable("Rename")) { bonePresetEdit = "Rename"; bonePresetName = selected.Name; }
                    ImGui.BeginDisabled(selectedFilterBones.Count == 0);
                    if (ImGui.Selectable("Update from selection")) { bonePresetEdit = "Update"; bonePresetName = selected.Name; }
                    ImGui.EndDisabled();
                    if (ImGui.Selectable("Delete")) { bonePresetEdit = "Delete"; bonePresetName = selected.Name; }
                }
                ImGui.EndPopup();
            }

        }
        finally { PopBoneComboStyle(); }
    }

    private void DrawBonePresetDialog(Vector2 window, Vector2 size)
    {
        if (bonePresetEdit.Length == 0) return;
        var scale = Scale;
        var presets = playbackSettings.BoneFilterPresets;
        var selected = presets.FirstOrDefault(p => p.Id == bonePresetId);
        using var font = fonts?.Body.Push();
        var dialogWidth = Math.Min(size.X - 48 * scale, 300 * scale);
        var naming = bonePresetEdit is "Save" or "Rename";
        var duplicateName = presets.Any(p => p.Id != (bonePresetEdit == "Rename" ? selected?.Id : null)
            && string.Equals(p.Name, bonePresetName.Trim(), StringComparison.OrdinalIgnoreCase));
        var confirmation = bonePresetEdit == "Delete" ? "Delete this preset? Animations already using it stay unchanged."
            : "Replace this preset with the current selection and action?";
        var line = ImGui.GetTextLineHeight();
        var frame = line + 12 * scale;
        var contentWidth = dialogWidth - 16 * scale;
        var messageHeight = naming
            ? frame + (duplicateName ? 6 * scale + ImGui.CalcTextSize("A preset with this name already exists.", false, contentWidth).Y : 0)
            : line + 6 * scale + ImGui.CalcTextSize(confirmation, false, contentWidth).Y;
        var dialogSize = new Vector2(dialogWidth, 16 * scale + line + messageHeight + frame + 12 * scale);
        var origin = SnapToPixel(window + (size - dialogSize) / 2);
        var draw = ImGui.GetWindowDrawList();
        // The overlay child has an inset clip rectangle; temporarily use the full
        // plugin rectangle so the tint also reaches the header, footer and edges.
        draw.PushClipRect(window, window + size, false);
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One,
            ImGui.GetColorU32(new Vector4(.015f, .025f, .04f, .18f)), 14 * scale);
        draw.PopClipRect();
        ImGui.SetCursorScreenPos(origin);
        PushBoneComboStyle(scale);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(.078f, .135f, .19f, 1));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, scale);
        var opened = ImGui.BeginChild("bone-preset-dialog", dialogSize, true,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (opened)
            {
                ImGui.TextUnformatted(bonePresetEdit + " preset");
                if (bonePresetEdit is "Save" or "Rename")
                {
                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    ImGui.InputTextWithHint("##preset-name", "Preset name", ref bonePresetName, 80);
                }
                else
                {
                    ImGui.TextUnformatted(FitSingleLine(bonePresetName, ImGui.GetContentRegionAvail().X));
                    ImGui.TextWrapped(confirmation);
                }
                var name = bonePresetName.Trim();
                var duplicate = presets.Any(p => p.Id != (bonePresetEdit == "Rename" ? selected?.Id : null)
                    && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                var invalid = (bonePresetEdit is "Save" or "Rename") && (name.Length == 0 || duplicate);
                if (duplicate && bonePresetEdit is "Save" or "Rename") ImGui.TextWrapped("A preset with this name already exists.");
                ImGui.BeginDisabled(invalid || settingsWrite is not null);
                var confirm = ImGui.Button(bonePresetEdit + "##confirm-preset");
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.Button("Cancel##preset")) bonePresetEdit = "";
                if (confirm)
                {
                    if (bonePresetEdit == "Save")
                    {
                        selected = new BoneFilterPreset { Name = name, Bones = selectedFilterBones.Order(StringComparer.Ordinal).ToList(), Mode = boneFilterMode };
                        presets.Add(selected);
                        bonePresetId = selected.Id;
                    }
                    else if (selected is not null)
                    {
                        if (bonePresetEdit == "Delete") { presets.Remove(selected); bonePresetId = null; }
                        else if (bonePresetEdit == "Rename") selected.Name = name;
                        else { selected.Bones = selectedFilterBones.Order(StringComparer.Ordinal).ToList(); selected.Mode = boneFilterMode; }
                    }
                    bonePresetUnavailable = [];
                    SavePlaybackSettings();
                    bonePresetEdit = "";
                }
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
            PopBoneComboStyle();
        }
        // Overlay clicks move the parent without dismissing or submitting this dialog.
        var mouse = ImGui.GetMousePos();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && mouse.X >= window.X && mouse.Y >= window.Y
            && mouse.X < window.X + size.X && mouse.Y < window.Y + size.Y
            && !(mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X < origin.X + dialogSize.X && mouse.Y < origin.Y + dialogSize.Y))
        {
            chromeDragging = false;
            chromeDragStart = (mouse, window);
        }
    }
    private bool BonePresetIcon(string id, FontAwesomeIcon icon, string tooltip, bool enabled)
    {
        var position = ImGui.GetCursorScreenPos();
        ImGui.BeginDisabled(!enabled);
        var clicked = ImGui.InvisibleButton("##" + id, new Vector2(28 * Scale));
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        var colour = enabled ? Accent : Muted with { W = .4f };
        var draw = ImGui.GetWindowDrawList();
        draw.AddRect(position, position + new Vector2(28 * Scale), ImGui.GetColorU32(colour with { W = .5f }), 6 * Scale);
        DrawGlyph(icon, position + new Vector2(14 * Scale), colour);
        if (hovered) ShowTooltip(tooltip);
        return clicked;
    }
}
