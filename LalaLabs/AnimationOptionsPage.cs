using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record AnimationMenu(ReviewTest Test, EmoteDisplay Emote, Vector2 Position, bool ExpressionAvailable,
        string ExpressionHint, bool BonesAvailable, bool LalafellToggleAvailable)
    {
        internal Task<BoneFilterConversion.Compatibility>? Compatibility;
        internal Task<AudioAdjustmentConversion.Selection>? Audio;
        internal bool ResetScroll = true;
        internal bool ShowPresets;
        internal bool ShowRevert;
        internal BoneFilterPreset? ChosenPreset;
    }
    private AnimationMenu? animationMenu;
    private sealed record BoneFilterPicker(ReviewTest Test, EmoteDisplay Emote, BoneFilterConversion.Bone[] Bones,
        AnimationSkeletonEditor? Skeletons = null);
    private BoneFilterPicker? boneFilterPicker;
    private readonly HashSet<string> selectedFilterBones = new(StringComparer.Ordinal);
    private BoneFilterMode boneFilterMode;
    private string boneFilterSearch = "";
    private string boneFilterRegion = "All";
    private int boneFilterView;
    private bool showUnavailableBones;

    private void DrawAnimationMenu(Vector2 window, Vector2 size, bool focus)
    {
        if (animationMenu is not { } menu) return;
        if (focus) ImGui.SetWindowFocus();
        var lipSync = menu.Test.Animations.Any(animation => animation.IsLipSync);
        var hasFilters=!lipSync && menu.Test.PlaybackAnimations.Any(animation=>animation.BoneFilter is not null);
        // Inspect only the selected row, once per opened menu. Rendering never reads
        // PAPs or skeletons; the conversion service caches validated content hashes.
        if (!lipSync && menu.BonesAvailable && menu.Compatibility is null && review is { } current)
        {
            var token = lifetime.Token;
            AnimationSkeletonEditor scope;
            try { scope=CaptureAnimationSkeletonEditor(menu.Test.PlaybackAnimations,token); }
            catch(Exception ex)
            {
                menu.Compatibility=Task.FromResult(new BoneFilterConversion.Compatibility(ex.Message,ex.Message));
                return;
            }
            menu.Compatibility = backgroundWork.Start(() => Task.Run(() =>
            {
                try { return scope.Editor.CheckCompatibility(current, menu.Test, token); }
                catch (OperationCanceledException) { return new("Compatibility check cancelled.", "Compatibility check cancelled."); }
                catch (Exception ex)
                {
                    log.Debug(ex, "Animation editing compatibility check failed");
                    return new("Compatibility could not be checked. Reopen the mod and try again.", "Compatibility could not be checked. Reopen the mod and try again.");
                }
            }, token));
        }
        var compatibility = menu.Compatibility is { IsCompletedSuccessfully: true } completed ? completed.Result : null;
        var checking = menu.Compatibility is { IsCompleted: false };
        var failure = menu.Compatibility is { IsFaulted: true } failed ? failed.Exception?.GetBaseException().Message : null;
        var bonesReason = !menu.BonesAvailable ? "Prepare or restore the Lalafell animation before editing it."
            : checking ? "Checking this animation's editing compatibility…"
            : failure ?? compatibility?.BonesReason ?? (compatibility is null ? "Animation compatibility could not be checked. Reopen this menu to try again." : null);
        var livePoseReason = compatibility?.LivePoseReason ?? (compatibility is null ? bonesReason : null);
        if (GenderLinked(menu.Test)) livePoseReason = "Unlink male and female versions before using LivePose.";
        var livePoseLocked = !supporterMembership.Latest.Active;
        livePoseReason ??= !menu.BonesAvailable || menu.Test.PlaybackAnimations.Length == 0
            || !menu.Test.PlaybackAnimations.All(ExpressionConversion.IsBody)
                ? "Select a prepared body animation. Facial animations are excluded."
                : !LivePoseAvailable ? "Enable Simple Heels LivePose to modify this animation." : null;
        var canLivePose = livePoseReason is null && !livePoseLocked;
        var disabled = LalafellToggle.IsDisabled(menu.Test);
        var canRevert = !disabled && menu.Test.Animations.Length > 0
            && testing is null && !reloadPending && PenumbraStatus == Readiness.Ready;
        var duplicateReview=modBatch?.Owner(menu.Test.Option)?.Review??review;
        if(menu.Audio is null && duplicateReview is {} audioReview)
        {
            var token=lifetime.Token;
            menu.Audio=backgroundWork.Start(()=>Task.Run(()=>AudioAdjustmentConversion.Inspect(audioReview,menu.Test,manualLipGame,token),token));
        }
        var duplicateReason=expressQueue is not null ? "Finish Express mode and open this mod normally to duplicate an option."
            : duplicateReview is null ? "Open this mod before duplicating an option." : OptionDuplication.Unavailable(duplicateReview,menu.Test);
        var action=DrawAnimationToolsPanel(menu,window,size,focus,lipSync,hasFilters,disabled,canRevert,
            bonesReason,livePoseReason,canLivePose,livePoseLocked,compatibility?.Scope,duplicateReason);
        var expression=action==AnimationToolAction.Expression;
        var bones=action==AnimationToolAction.Bones;
        var quickPreset=action==AnimationToolAction.BonePreset ? menu.ChosenPreset : null;
        var livePose=action==AnimationToolAction.LivePose;
        var resetFilters=action==AnimationToolAction.ResetFilters;
        var duplicate=action==AnimationToolAction.Duplicate;
        var toggle=action==AnimationToolAction.Toggle;
        var revert=action==AnimationToolAction.Revert;
        var restart=action==AnimationToolAction.Restart;
        if (expression) { animationMenu = null; OpenExpressionPicker(menu.Test, menu.Emote); }
        else if (quickPreset is not null) { animationMenu = null; Run(() => OpenBoneFilters(menu.Test, menu.Emote, quickPreset)); }
        else if (bones) { animationMenu = null; Run(() => OpenBoneFilters(menu.Test, menu.Emote)); }
        else if (livePose) { animationMenu = null; livePoseConfirm = (menu.Test, menu.Emote); }
        else if (action == AnimationToolAction.Tail) { animationMenu = null; Run(() => OpenTailMovement(menu.Test, menu.Emote)); }
        else if (action == AnimationToolAction.AttachVfx) { animationMenu=null;Run(()=>OpenVfxLibrary(menu.Test,menu.Emote)); }
        else if (action == AnimationToolAction.CreateLip) { animationMenu = null; Run(() => OpenManualLip(menu.Test, menu.Emote)); }
        else if (action == AnimationToolAction.QuickEmote) { Run(()=>AddQuickEmote(menu.Test,menu.Emote)); }
        else if (resetFilters) { animationMenu=null;Run(()=>ApplyBoneFilters(new(menu.Test,menu.Emote,[]),[],BoneFilterMode.RemoveAnimation)); }
        else if (duplicate) {animationMenu=null;Run(()=>OpenDuplicateAnimation(menu.Test,menu.Emote));}
        else if (action==AnimationToolAction.AdjustAudio) {animationMenu=null;Run(()=>OpenAudioAdjustment(menu.Test));}
        else if (toggle)
        {
            if (disabled) { animationMenu = null; Run(() => ChangeLalafellSupport(menu.Test)); }
            else { ActivateBatchOption(menu.Test.Option); lalafellDisablePrompt = menu.Test; }
        }
        else if (revert || restart)
        {
            animationMenu = null;
            Run(() => RecoverReviewAnimation(menu.Test, restart, fromMenu: true));
        }
    }

    private void OpenBoneFilters(ReviewTest test, EmoteDisplay emote, BoneFilterPreset? quickPreset = null)
    {
        if (test.Animations.Any(animation => animation.IsLipSync)) return;
        ActivateBatchOption(test.Option);
        if (review is not { } current || test.PlaybackAnimations.Length == 0) return;
        RequirePenumbraReady(selected);
        var scope = CaptureAnimationSkeletonEditor(current.Rows.Where(r=>r.Animation.BoneFilter is not null)
            .Select(r=>r.Animation).Concat(test.PlaybackAnimations),OperationToken);
        screen = Screen.Analyse;
        StartStage("Reading animation bones…", .3f, RunDisk(() => BoneFilterConversion.ForEditor(false, () =>
        {
            var compatibility = scope.Editor.CheckCompatibility(current, test, OperationToken);
            if (compatibility.BonesReason is { } reason) throw new InvalidDataException(reason);
            return scope.Editor.InspectCatalog(current, test, OperationToken);
        })), catalog =>
        {
            var bones = catalog.Bones;
            if (quickPreset is not null)
            {
                screen = Screen.Review;
                var match = quickPreset.Match(bones.Where(bone => bone.Identified
                    && (quickPreset.Mode == BoneFilterMode.HoldNeutral || bone.Animated)).Select(bone => bone.Name));
                if (match.Matched.Length == 0)
                    throw new UserNoticeException("None of this preset’s bones are available for this animation. No changes were made.");
                var presetNotice = match.Unavailable.Length > 0
                    ? $"Preset applied to {match.Matched.Length} bones. {match.Unavailable.Length} unavailable bones were skipped." : null;
                ApplyBoneFilters(new(test, emote, bones, scope), match.Matched, quickPreset.Mode, presetNotice);
                return;
            }
            selectedFilterBones.Clear();
            var available = bones.Where(bone => bone.Identified).Select(bone => bone.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var name in test.Animations.SelectMany(animation => animation.BoneFilter?.Bones ?? []))
                if (available.Contains(name)) selectedFilterBones.Add(name);
            boneFilterMode = test.Animations.Select(animation => animation.BoneFilter).FirstOrDefault(filter => filter is not null)?.Mode ?? BoneFilterMode.RemoveAnimation;
            boneFilterSearch = "";
            boneFilterRegion = "All";
            boneFilterView = 0;
            showUnavailableBones = false;
            bonePresetId = null;
            bonePresetUnavailable = [];
            bonePresetEdit = "";
            boneFilterPicker = new(test, emote, bones,scope);
            screen = Screen.Review;
        }, Screen.Review);
    }

    private void DrawBoneFilterPicker(Vector2 window, Vector2 size, bool focus)
    {
        if (boneFilterPicker is not { } picker) return;
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            if (bonePresetEdit.Length > 0) bonePresetEdit = "";
            else boneFilterPicker = null;
            return;
        }
        var scale = Scale;
        var panelSize = new Vector2(Math.Min(440 * scale, size.X - 24 * scale), Math.Min(700 * scale, size.Y - 76 * scale));
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var padding = 14 * scale;
        var width = panelSize.X - 2 * padding;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.BeginDisabled(bonePresetEdit.Length > 0);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Bone Filters");
        ImGui.SameLine(0, 8 * scale);
        var info = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##bone-filter-info", new Vector2(20 * scale));
        DrawGlyph(FontAwesomeIcon.InfoCircle, info + new Vector2(10 * scale), Muted);
        if (ImGui.IsItemHovered()) ShowTooltip($"{picker.Emote.Name} · {ReviewOptionLabel(picker.Test.Option.Label).Name}");
        DrawBonePresets(picker, panel + new Vector2(padding, 43 * scale), width);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 81 * scale));
        var regionWidth = Math.Max(116 * scale, width * .35f);
        var searchWidth = width - regionWidth - 6 * scale;
        var searchStart = ImGui.GetCursorScreenPos();
        var clearSearch = boneFilterSearch.Length > 0;
        ImGui.SetNextItemWidth(searchWidth - (clearSearch ? 27 * scale : 0));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(29, 6) * scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.10f, .17f, .24f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.34f, .48f, .60f, 1));
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Muted);
        using (fonts?.Body.Push())
        try { ImGui.InputTextWithHint("##bone-search", "Search bone name or code", ref boneFilterSearch, 256); }
        finally { ImGui.PopStyleColor(3); ImGui.PopStyleVar(3); }
        DrawGlyph(FontAwesomeIcon.Search, searchStart + new Vector2(14, 14) * scale, Muted);
        if (clearSearch)
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding + searchWidth - 24 * scale, 81 * scale));
            var clear = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("##clear-bone-search", new Vector2(24, 27) * scale)) boneFilterSearch = "";
            if (ImGui.IsItemHovered()) ShowTooltip("Clear search");
            DrawGlyph(FontAwesomeIcon.Times, clear + new Vector2(12, 13.5f) * scale, Accent);
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding + searchWidth + 6 * scale, 81 * scale));
        using (fonts?.Body.Push())
        {
            PushBoneComboStyle(scale);
            ImGui.SetNextItemWidth(regionWidth);
            if (ImGui.BeginCombo("##bone-region", boneFilterRegion == "All" ? "All regions" : boneFilterRegion))
            {
                try
                {
                    foreach (var region in BoneFilterConversion.Regions)
                        if (ImGui.Selectable(region == "All" ? "All regions" : region, boneFilterRegion == region)) boneFilterRegion = region;
                    ImGui.Separator();
                    ImGui.Checkbox("Show unavailable", ref showUnavailableBones);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show bones that are not mapped or animated here.\nUnidentified bones are preserved unchanged.");
                }
                finally { ImGui.EndCombo(); }
            }
            PopBoneComboStyle();
        }
        bool Editable(BoneFilterConversion.Bone bone) => bone.Identified && (boneFilterMode == BoneFilterMode.HoldNeutral || bone.Animated);
        var filtered = picker.Bones.Where(bone =>
            (showUnavailableBones || Editable(bone) || selectedFilterBones.Contains(bone.Name))
            && (boneFilterView != 1 || selectedFilterBones.Contains(bone.Name))
            && (boneFilterView != 2 || playbackSettings.FavouriteBones.Contains(bone.Name))
            && (boneFilterRegion == "All" || BoneFilterConversion.Region(bone) == boneFilterRegion)
            && BoneFilterConversion.MatchesSearch(bone, boneFilterSearch))
            .OrderBy(bone => bone.Label).ToArray();
        var tabWidth = width / 3;
        using (fonts?.Body.Push())
        {
            var views = new[] { "All", $"Selected ({selectedFilterBones.Count})", "Favourites" };
            for (var i = 0; i < views.Length; i++)
            {
                var tab = panel + new Vector2(padding + tabWidth * i, 118 * scale);
                ImGui.SetCursorScreenPos(tab);
                if (ImGui.InvisibleButton(views[i] + "##bone-view", new Vector2(tabWidth, 29 * scale))) boneFilterView = i;
                var hovered = ImGui.IsItemHovered();
                var labelWidth = ImGui.CalcTextSize(views[i]).X;
                draw.AddText(SnapToPixel(tab + new Vector2((tabWidth - labelWidth) / 2, (26 * scale - ImGui.GetTextLineHeight()) / 2)),
                    ImGui.GetColorU32(boneFilterView == i || hovered ? Accent : Muted), views[i]);
                if (boneFilterView == i) draw.AddRectFilled(tab + new Vector2(9, 27) * scale,
                    tab + new Vector2(tabWidth - 9 * scale, 30 * scale), ImGui.GetColorU32(Accent), 2 * scale);
            }

        }
        draw.AddLine(panel + new Vector2(padding, 152 * scale), panel + new Vector2(panelSize.X - padding, 152 * scale), Tint(.25f, .41f, .40f));
        var listTop = 160 * scale;
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, listTop));
        var opened = ImGui.BeginChild("bone-list", new Vector2(width, Math.Max(32 * scale, panelSize.Y - listTop - 126 * scale)));
        try
        {
            if (opened)
            {
                if (filtered.Length == 0) ImGui.TextColored(Muted, boneFilterView == 2
                    ? "No matching favourites. Use a star to save a bone." : "No matching bones.");
                var rowIndex = 0;
                foreach (var bone in filtered)
                {
                    ImGui.PushID(bone.Name);
                    try
                    {
                        var row = ImGui.GetCursorScreenPos();
                        var rowWidth = ImGui.GetContentRegionAvail().X;
                        var rowHeight = 32 * scale;
                        var rowDraw = ImGui.GetWindowDrawList();
                        var chosen = selectedFilterBones.Contains(bone.Name);
                        var editable = Editable(bone);
                        var selectionWidth = rowWidth - 32 * scale;
                        ImGui.BeginDisabled(!editable && !chosen);
                        var toggleBone = ImGui.InvisibleButton("##bone", new Vector2(selectionWidth, rowHeight));
                        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                        ImGui.EndDisabled();
                        if (toggleBone)
                        {
                            bonePresetUnavailable = [];
                            chosen = !chosen;
                            if (chosen) selectedFilterBones.Add(bone.Name);
                            else selectedFilterBones.Remove(bone.Name);
                        }
                        var rowColour = chosen ? Accent with { W = .08f } : hovered ? Accent with { W = .05f }
                            : new Vector4(.35f, .50f, .65f, rowIndex % 2 == 0 ? .035f : 0);
                        rowDraw.AddRectFilled(row, row + new Vector2(rowWidth, rowHeight), ImGui.GetColorU32(rowColour), 4 * scale);
                        var box = row + new Vector2(6, 7) * scale;
                        var boxSize = new Vector2(18 * scale);
                        var colour = editable || chosen ? Accent : Muted with { W = .45f };
                        rowDraw.AddRectFilled(box, box + boxSize, chosen ? ImGui.GetColorU32(Accent) : Tint(.06f, .10f, .15f), 3 * scale);
                        rowDraw.AddRect(box, box + boxSize, ImGui.GetColorU32(colour), 3 * scale, ImDrawFlags.None, 1.5f * scale);
                        if (chosen)
                        {
                            var ink = Tint(.04f, .10f, .15f);
                            rowDraw.AddLine(box + new Vector2(4, 9) * scale, box + new Vector2(8, 13) * scale, ink, 2 * scale);
                            rowDraw.AddLine(box + new Vector2(8, 13) * scale, box + new Vector2(14, 5) * scale, ink, 2 * scale);
                        }
                        var label = FitSingleLine(bone.Label, selectionWidth - 38 * scale);
                        rowDraw.AddText(row + new Vector2(34 * scale, (rowHeight - ImGui.GetTextLineHeight()) / 2),
                            ImGui.GetColorU32(editable || chosen ? new Vector4(.91f, .95f, .97f, 1) : Muted with { W = .5f }), label);
                        if (hovered) ShowTooltip($"{bone.Label}\n{bone.Name}" + (!bone.Identified
                            ? "\nNot mapped to this animation’s verified skeleton."
                            : !bone.Animated ? "\nNot animated in this clip. Hold neutral pose can add a neutral track." : ""));
                        ImGui.SetCursorScreenPos(row + new Vector2(rowWidth - 28 * scale, 0));
                        var favourite = playbackSettings.FavouriteBones.Contains(bone.Name);
                        ImGui.BeginDisabled(settingsWrite is not null);
                        var toggleFavourite = ImGui.InvisibleButton("##favourite", new Vector2(28 * scale, rowHeight));
                        var favouriteHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                        ImGui.EndDisabled();
                        if (toggleFavourite)
                        {
                            if (favourite) playbackSettings.FavouriteBones.Remove(bone.Name);
                            else playbackSettings.FavouriteBones.Add(bone.Name);
                            favourite = !favourite;
                            SavePlaybackSettings();
                        }
                        if (favouriteHovered) ShowTooltip(favourite ? "Remove from favourites" : "Add to favourites");
                        DrawGlyph(FontAwesomeIcon.Star, row + new Vector2(rowWidth - 14 * scale, rowHeight / 2), favourite ? Amber : Muted with { W = .5f });
                        ImGui.SetCursorScreenPos(row + new Vector2(0, rowHeight));
                        rowIndex++;
                    }
                    finally { ImGui.PopID(); }
                }
            }
        }
        finally { ImGui.EndChild(); }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, panelSize.Y - 114 * scale));
        using (fonts?.Body.Push()) ImGui.TextColored(Muted, bonePresetUnavailable.Length == 0
            ? $"{selectedFilterBones.Count} bones selected" : $"{selectedFilterBones.Count} matched · {bonePresetUnavailable.Length} unavailable");
        if (bonePresetUnavailable.Length > 0 && ImGui.IsItemHovered()) ShowTooltip("Unavailable here:\n" + string.Join("\n", bonePresetUnavailable));
        var reset = panel + new Vector2(panelSize.X - padding - 46 * scale, panelSize.Y - 118 * scale);
        ImGui.SetCursorScreenPos(reset);
        if (ImGui.InvisibleButton("##reset-bone-selection", new Vector2(46, 24) * scale)) { selectedFilterBones.Clear(); bonePresetUnavailable = []; bonePresetId = null; }
        using (fonts?.Body.Push()) draw.AddText(reset + new Vector2(5, 4) * scale, ImGui.GetColorU32(Accent), "Reset");
        draw.AddLine(panel + new Vector2(padding, panelSize.Y - 92 * scale), panel + new Vector2(panelSize.X - padding, panelSize.Y - 92 * scale), Tint(.25f, .41f, .40f));
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, panelSize.Y - 81 * scale));
        using (fonts?.Body.Push()) ImGui.TextColored(Muted, "Selected bones:");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding + 108 * scale, panelSize.Y - 86 * scale));
        using (fonts?.Body.Push())
        {
            PushBoneComboStyle(scale);
            ImGui.SetNextItemWidth(width - 108 * scale);
            if (ImGui.BeginCombo("##bone-behaviour", boneFilterMode == BoneFilterMode.RemoveAnimation ? "Remove animation" : "Hold neutral pose"))
            {
                try
                {
                    if (ImGui.Selectable("Remove animation", boneFilterMode == BoneFilterMode.RemoveAnimation))
                    {
                        boneFilterMode = BoneFilterMode.RemoveAnimation;
                        bonePresetUnavailable = [];
                        var animated = picker.Bones.Where(bone => bone.Animated).Select(bone => bone.Name).ToHashSet();
                        selectedFilterBones.RemoveWhere(name => !animated.Contains(name));
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove movement from selected bones. Parent movement still applies.");
                    if (ImGui.Selectable("Hold neutral pose", boneFilterMode == BoneFilterMode.HoldNeutral)) { boneFilterMode = BoneFilterMode.HoldNeutral; bonePresetUnavailable = []; }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Hold selected bones in their neutral pose. Parent movement still applies.");
                }
                finally { ImGui.EndCombo(); }
            }
            PopBoneComboStyle();
        }
        if (ImGui.IsItemHovered()) ShowTooltip(boneFilterMode == BoneFilterMode.RemoveAnimation
            ? "Remove movement from selected bones. Parent movement still applies."
            : "Hold selected bones in their neutral pose. Parent movement still applies.");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, panelSize.Y - 48 * scale));
        var cancel = DrawReviewButton("Cancel", new Vector2(width * .34f, 34 * scale));
        ImGui.SameLine(0, 8 * scale);
        var noPresetMatch = bonePresetUnavailable.Length > 0 && selectedFilterBones.Count == 0;
        ImGui.BeginDisabled(noPresetMatch);
        var apply = Primary("Apply", new Vector2(width * .66f - 8 * scale, 34 * scale), out _);
        ImGui.EndDisabled();
        if (noPresetMatch && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("None of this preset’s bones are available here. Choose another preset or select bones manually.");
        if (cancel || apply) boneFilterPicker = null;
        if (apply)
        {
            var bones = selectedFilterBones.ToArray();
            var mode = boneFilterMode;
            Run(() => ApplyBoneFilters(picker, bones, mode));
        }
        ImGui.EndDisabled();
        if (bonePresetEdit.Length > 0)
        {
            windowTooltip = null;
            DrawBonePresetDialog(window, size);
        }
        else if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)
            && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && !ImGui.IsAnyItemHovered() && !ImGui.IsAnyItemActive())
        {
            chromeDragging = false;
            chromeDragStart = (ImGui.GetMousePos(), window);
        }
        if (windowTooltip is { } tooltip)
        {
            var cursor = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(window + Vector2.One);
            var layer = ImGui.BeginChild("bone-tooltip-layer", size - new Vector2(2), false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try { if (layer) DrawWindowTooltip(tooltip, window, size); }
            finally { ImGui.EndChild(); ImGui.SetCursorScreenPos(cursor); }
        }
    }

    private void PushBoneComboStyle(float scale)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 6) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6) * scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.10f, .17f, .24f, 1));
        ImGui.PushStyleColor(ImGuiCol.Border, Accent with { W = .65f });
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(.91f, .95f, .97f, 1));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(.078f, .135f, .19f, 1));
        ImGui.PushStyleColor(ImGuiCol.Header, Accent with { W = .18f });
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Accent with { W = .28f });
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Accent with { W = .36f });
        ImGui.PushStyleColor(ImGuiCol.Button, Accent with { W = .12f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Accent with { W = .24f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Accent with { W = .32f });
    }

    private static void PopBoneComboStyle() { ImGui.PopStyleColor(10); ImGui.PopStyleVar(7); }

    private void ApplyBoneFilters(BoneFilterPicker picker, string[] bones, BoneFilterMode mode, string? presetNotice = null)
    {
        ActivateBatchOption(picker.Test.Option);
        if (review is not { } current) return;
        RequirePenumbraReady(selected);
        EndTest();
        var scope=picker.Skeletons??CaptureAnimationSkeletonEditor(current.Rows.Select(r=>r.Animation),OperationToken);
        var linkedFollowUp = LinkedFollowUp(picker.Test, (applied, peer, primary) =>
            BoneFilterConversion.ForEditor(false, () =>
            {
                var available = scope.Editor.List(applied, peer, OperationToken)
                    .Where(b => b.Identified && (mode == BoneFilterMode.HoldNeutral || b.Animated)).Select(b => b.Name).ToHashSet();
                var matching = bones.Where(available.Contains).ToArray();
                if (matching.Length == 0 && bones.Length > 0) throw new UserNoticeException("The selected bones are unavailable for this gender.");
                var result = scope.Editor.Change(applied, peer, matching, mode, OperationToken);
                foreach (var animation in result.Review.Session.Options.Single(o => o.Id == peer.Option.Id).Animations.Where(a => peer.Animations.Any(p => p.Id == a.Id)))
                    animation.LinkedGenderNotice = matching.Length != bones.Length ? $"Some selected bones are unavailable for {animation.Gender.ToString().ToLowerInvariant()} Lalafell" : null;
                try { scope.References.VerifyFiles(OperationToken); scope.References.TrackSources(result.Writer); }
                catch { result.Writer.Dispose(); throw; }
                return result;
            }), beforeCommit: () => VerifyEditingScopeOnFramework(scope, OperationToken));
        VerifyEditingScope(scope);
        screen = Screen.Convert;
        StartStage(bones.Length == 0 ? "Removing bone filters…" : "Preparing bone filters…", .2f,
            RunDisk(() => BoneFilterConversion.ForEditor(false, () =>
            {
                scope.References.VerifyFiles(OperationToken);
                var conversion=scope.Editor.Change(current, picker.Test, bones, mode, OperationToken);
                try { scope.References.VerifyFiles(OperationToken);scope.References.TrackSources(conversion.Writer); }
                catch { conversion.Writer.Dispose();throw; }
                return conversion;
            })), conversion =>
            {
                try
                {
                    VerifyEditingScope(scope);
                    Action<Review>? afterApply = linkedFollowUp;
                    if (presetNotice is not null) afterApply = ready => { Notify(presetNotice); linkedFollowUp?.Invoke(ready); };
                    Apply(conversion,retry:true,afterApply:afterApply,beforeCommit:()=>VerifyEditingScopeOnFramework(scope,OperationToken));
                }
                catch {conversion.Writer.Dispose();throw;}
            }, Screen.Review);
    }

    private void DrawBoneFilterIndicator(ReviewTest test, EmoteDisplay emote, float width, float gutter)
    {
        var states = test.Animations.Select(animation => animation.BoneFilter).OfType<BoneFilterState>().Where(state => state.Bones.Count > 0).ToArray();
        if (states.Length == 0) return;
        var count = states.SelectMany(state => state.Bones).Distinct().Count();
        var action = states.All(state => state.Mode == BoneFilterMode.HoldNeutral) ? "held neutral" : states.All(state => state.Mode == BoneFilterMode.RemoveAnimation) ? "excluded" : "filtered";
        var start = ImGui.GetCursorScreenPos() + new Vector2(gutter, 0);
        ImGui.SetCursorScreenPos(start);
        ImGui.BeginDisabled(testing is not null || reloadPending || LalafellToggle.IsDisabled(test));
        var clicked = ImGui.InvisibleButton("##active-bone-filter", new Vector2(width - 2 * gutter, 24 * Scale));
        ImGui.EndDisabled();
        using var font = fonts?.Small.Push();
        DrawGlyph(FontAwesomeIcon.Bone, start + new Vector2(7, 12) * Scale, Accent);
        ImGui.GetWindowDrawList().AddText(start + new Vector2(22 * Scale, (24 * Scale - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(Accent), $"Bone filter · {count} bones {action}");
        if (clicked) Run(() => OpenBoneFilters(test, emote));
    }
}
