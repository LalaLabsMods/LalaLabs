using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawTailMovement(Vector2 window, Vector2 size)
    {
        if (tailMovementEdit is not { } edit || stage is not null) return;
        var scale = Scale;
        string? tooltip = null;
        var extra = (edit.Selection.CanRestore ? 29 : 0) + (edit.Selection.StartupUnchanged ? 48 : edit.Selection.Rows.Length > 1 ? 26 : 0) + (edit.Error is not null ? 28 : 0);
        var dimensions = new Vector2(Math.Min(290 * scale, size.X - 36 * scale), Math.Min((426 + extra) * scale, size.Y - 100 * scale));
        var origin = SnapToPixel(window + (size - dimensions) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(window, window + size, false);
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.01f, .02f, .035f, .48f), 14 * scale);
        draw.PopClipRect();
        draw.AddRectFilled(origin, origin + dimensions, Tint(.06f, .115f, .18f), 9 * scale);
        draw.AddRect(origin, origin + dimensions, Tint(.30f, .48f, .56f), 9 * scale);
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 12) * scale);
        using (fonts?.Header.Push()) ImGui.TextUnformatted("Tail Movement");
        var save = origin + new Vector2(dimensions.X - 63 * scale, 7 * scale);
        ImGui.SetCursorScreenPos(save);
        if (ImGui.InvisibleButton("##save-tail-defaults", new Vector2(26 * scale))) Run(SaveTailMovementDefaults);
        var saveHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.Save, save + new Vector2(13 * scale), saveHovered ? Accent : Muted);
        if (saveHovered) tooltip = "Save as default tail settings";
        var close = origin + new Vector2(dimensions.X - 33 * scale, 7 * scale);
        ImGui.SetCursorScreenPos(close);
        if (ImGui.InvisibleButton("##close-tail", new Vector2(26 * scale))) { Run(CancelTailMovement); return; }
        DrawGlyph(FontAwesomeIcon.Times, close + new Vector2(13 * scale), Muted);
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 36) * scale);
        using (fonts?.Small.Push()) ImGui.TextColored(Muted,
            FitSingleLine(edit.Emote.Name + " · " + ReviewOptionLabel(edit.Source.Option.Label).Name, dimensions.X - 28 * scale));
        draw.AddLine(origin + new Vector2(14, 57) * scale, origin + new Vector2(dimensions.X - 14 * scale, 57 * scale), Tint(.25f, .40f, .43f));
        ImGui.SetCursorScreenPos(origin + new Vector2(14, 65) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 2) * scale);
        var opened = ImGui.BeginChild("tail-movement-controls", new Vector2(dimensions.X - 28 * scale, dimensions.Y - 118 * scale),
            false, ImGuiWindowFlags.NoBackground);
        try
        {
            if (opened)
            {
                using var bodyFont = fonts?.Body.Push();
                ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted("Movement"); ImGui.SameLine(69 * scale); ImGui.SetNextItemWidth(-1);
                string Label(TailMovementStyle style) => style switch
                {
                    TailMovementStyle.Wag => "Wag", TailMovementStyle.SlowSwish => "Slow swish",
                    TailMovementStyle.HappyWag => "Happy wag", TailMovementStyle.TipFlick => "Tip flick",
                    TailMovementStyle.RelaxedFlick => "Relaxed flick", TailMovementStyle.PlayfulSwish => "Playful swish",
                    TailMovementStyle.UpDownSway => "Up/down sway",
                    TailMovementStyle.ExcitedSweep => "Excited sweep", TailMovementStyle.BigHappyWag => "Big happy wag",
                    TailMovementStyle.PlayfulFigureEight => "Playful figure-eight", TailMovementStyle.EagerWag => "Eager wag",
                    TailMovementStyle.HighSwish => "High swish", _ => "Gentle sway",
                };
                if (ImGui.BeginCombo("##tail-style", Label(edit.Style)))
                {
                    foreach (var style in Enum.GetValues<TailMovementStyle>())
                    {
                        var incompatible = style == TailMovementStyle.TipFlick && edit.Motion == TailMotionMode.WholeTail;
                        var locked = TailMovementSettings.RequiresMembership(style) && !supporterMembership.Latest.Active;
                        ImGui.BeginDisabled(incompatible || locked);
                        var styleLabel = FitSingleLine(Label(style), ImGui.GetContentRegionAvail().X - (locked ? 24 : 0) * scale);
                        if (ImGui.Selectable(styleLabel + "##tail-style-" + style, style == edit.Style)) { edit.Style = style; edit.Restoring = false; }
                        ImGui.EndDisabled();
                        if (locked)
                            DrawGlyph(FontAwesomeIcon.Lock, new Vector2(ImGui.GetItemRectMax().X - 11 * scale,
                                (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) / 2), Amber);
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        {
                            ImGui.BeginTooltip();
                            using (fonts?.Small.Push())
                            {
                            ImGui.TextUnformatted(style switch
                            {
                                TailMovementStyle.HappyWag => "A lively wag with a little bounce.",
                                TailMovementStyle.TipFlick => "Occasional flicks at the end of the tail.",
                                TailMovementStyle.RelaxedFlick => "Slow swishes with short rests between them.",
                                TailMovementStyle.PlayfulSwish => "Broad sweeps with a quicker return.",
                                TailMovementStyle.UpDownSway => "Gentle up-and-down movement.",
                                TailMovementStyle.ExcitedSweep => "Wide, quick sweeps with a little upward lift.",
                                TailMovementStyle.BigHappyWag => "Big, bouncy wags with gentle follow-through.",
                                TailMovementStyle.PlayfulFigureEight => "Broad sweeps tracing a loose figure-eight.",
                                TailMovementStyle.EagerWag => "Bursts of fast wags with a short rest between them.",
                                TailMovementStyle.HighSwish => "Broad, confident sweeps with the tail slightly raised.",
                                TailMovementStyle.Wag => "A steady side-to-side wag.",
                                TailMovementStyle.SlowSwish => "A slow, flowing swish.",
                                _ => "A gentle side-to-side sway.",
                            });
                            if (incompatible) ImGui.TextUnformatted("Choose Flexible motion to use Tip flick.");
                            if (locked) { ImGui.Spacing(); ImGui.TextColored(Amber, "Requires Ko-Fi membership"); }
                            }
                            ImGui.EndTooltip();
                        }
                    }
                    ImGui.EndCombo();
                }
                PadPlan(4);
                ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted("Motion"); ImGui.SameLine(69 * scale); ImGui.SetNextItemWidth(-1);
                var flexible = edit.Motion == TailMotionMode.Flexible;
                if (ImGui.BeginCombo("##tail-motion", flexible ? "Flexible" : "Whole tail"))
                {
                    if (ImGui.Selectable("Flexible", flexible)) { edit.Motion = TailMotionMode.Flexible; edit.Restoring = false; }
                    ImGui.BeginDisabled(edit.Style == TailMovementStyle.TipFlick);
                    if (ImGui.Selectable("Whole tail", !flexible)) { edit.Motion = TailMotionMode.WholeTail; edit.Restoring = false; }
                    ImGui.EndDisabled();
                    if (edit.Style == TailMovementStyle.TipFlick && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    { ImGui.BeginTooltip(); using (fonts?.Small.Push()) ImGui.TextUnformatted("Tip flick needs Flexible motion."); ImGui.EndTooltip(); }
                    ImGui.EndCombo();
                }
                if (ImGui.IsItemHovered()) tooltip = "Flexible bends along the tail. Whole tail swings it as one piece, keeping its starting shape.";
                PadPlan(10);
                var strength = (float)edit.Strength;
                Slider("Strength", "##tail-strength", ref strength, 0, 100, $"{edit.Strength}%");
                edit.Strength = (int)MathF.Round(strength);
                PadPlan(8);
                Slider("Speed", "##tail-speed", ref edit.Speed, .25f, 2, $"{edit.Speed:0.00}×");
                PadPlan(8);
                Slider("Tail Rotation", "##tail-rotation", ref edit.Rotation, -20, 75, $"{edit.Rotation:+0;-0;0}°");
                if (ImGui.IsItemHovered()) tooltip = "Raises or lowers the tail from its base. 0° keeps the default angle.";
                PadPlan(8);
                using (fonts?.Small.Push())
                {
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
                    ImGui.TextColored(Muted, "Replaces existing tail movement. Other animation movements are kept.");
                    ImGui.TextColored(Muted, "Requires an IVCS or similar skeleton with tail bones.");
                    if (edit.Selection.StartupUnchanged)
                    {
                        ImGui.TextColored(Muted,"Applies to the selected loop and linked versions.");
                        ImGui.TextColored(Muted,"Startup options will remain unchanged.");
                    }
                    else if (edit.Selection.Rows.Length > 1) ImGui.TextColored(Muted, "Includes matching startup, loop and linked versions.");
                    if (edit.Error is { } error) ImGui.TextColored(new Vector4(1, .76f, .36f, 1), error);
                    ImGui.PopTextWrapPos();
                }
                PadPlan(9);
                var label = edit.Preview ? "Update preview" : "Preview movement";
                ImGui.BeginDisabled(TailMovementSettings.RequiresMembership(edit.Style) && !supporterMembership.Latest.Active);
                if (DrawReviewButton(label + "##tail-preview", new Vector2(-1, 30 * scale))) Run(() => PreviewTailMovement());
                ImGui.EndDisabled();
                if (edit.Selection.CanRestore)
                {
                    PadPlan(5);
                    if (DrawReviewButton("Restore original tail##tail-restore", new Vector2(-1, 25 * scale))) Run(() => PreviewTailMovement(true));
                }
            }
        }
        finally { ImGui.EndChild(); ImGui.PopStyleVar(3); }
        var buttons = origin + new Vector2(14 * scale, dimensions.Y - 43 * scale);
        var width = dimensions.X - 28 * scale;
        ImGui.SetCursorScreenPos(buttons);
        if (DrawReviewButton("Cancel##tail-cancel", new Vector2(width * .34f, 30 * scale))) { Run(CancelTailMovement); return; }
        ImGui.SetCursorScreenPos(buttons + new Vector2(width * .34f + 8 * scale, 0));
        ImGui.BeginDisabled(!edit.Preview || !edit.Restoring && edit.Settings != edit.PreviewSettings || !livePosePreviews.Exists || testing is not null
            || edit.PreviewSettings is { } previewSettings && TailMovementSettings.RequiresMembership(previewSettings.Style) && !supporterMembership.Latest.Active);
        if (Primary("Keep changes##tail-keep", new Vector2(width * .66f - 8 * scale, 30 * scale), out _)) Run(KeepTailMovement);
        ImGui.EndDisabled();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) Run(CancelTailMovement);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
            && !ImGui.IsAnyItemHovered() && !ImGui.IsAnyItemActive())
        { chromeDragging = false; chromeDragStart = (ImGui.GetMousePos(), window); }
        if (tooltip is not null)
        {
            // Scrolling child controls render after the parent draw list. Place
            // the tooltip in a later sibling so it stays above those controls.
            var cursor = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(window + Vector2.One);
            var layer = ImGui.BeginChild("tail-tooltip-layer", size - new Vector2(2), false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try { if (layer) DrawWindowTooltip(tooltip, window, size); }
            finally { ImGui.EndChild(); ImGui.SetCursorScreenPos(cursor); }
        }

        void Slider(string label, string id, ref float value, float min, float max, string number)
        {
            var at = ImGui.GetCursorScreenPos(); var width = ImGui.GetContentRegionAvail().X;
            ImGui.TextUnformatted(label);
            ImGui.SetCursorScreenPos(at + new Vector2(width - ImGui.CalcTextSize(number).X, 0)); ImGui.TextColored(Accent, number);
            ImGui.SetCursorScreenPos(at + new Vector2(0, 17 * scale));
            var track = ImGui.GetCursorScreenPos(); var height = 20 * scale;
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero); ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Vector4.Zero); ImGui.PushStyleColor(ImGuiCol.SliderGrab, Vector4.Zero); ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Vector4.Zero);
            ImGui.SetNextItemWidth(width);
            var changed = ImGui.SliderFloat(id, ref value, min, max, "", ImGuiSliderFlags.AlwaysClamp | ImGuiSliderFlags.NoInput);
            ImGui.PopStyleColor(5);
            if (changed) edit.Restoring = false;
            var left = track + new Vector2(5 * scale, height / 2); var right = track + new Vector2(width - 5 * scale, height / 2);
            var marker = Vector2.Lerp(left, right, Math.Clamp((value - min) / (max - min), 0, 1)); var d = ImGui.GetWindowDrawList();
            d.AddLine(left, right, ImGui.GetColorU32(Muted with { W = .4f }), 3 * scale);
            d.AddLine(left, marker, ImGui.GetColorU32(Accent), 3 * scale);
            d.AddCircleFilled(marker, 4 * scale, ImGui.GetColorU32(Accent));
            d.AddCircle(marker, 4 * scale, ImGui.GetColorU32(new Vector4(.8f, .94f, 1, 1)));
        }
    }
}
