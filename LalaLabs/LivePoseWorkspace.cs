using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawLivePoseWorkspace(LivePoseEdit edit)
    {
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        // Available space changes as a window scrolls; use the viewport itself
        // so content height cannot grow on every frame while scrolled down.
        var height = ImGui.GetWindowSize().Y - 2 * ImGui.GetStyle().WindowPadding.Y;
        var manual = edit.ManualStep != LivePoseManualStep.None;
        var adjusting = edit.Capturing || edit.ResumeOffsetsPending || edit.Snapshot.Rotations.Length > 0 || edit.OffsetsCleared;
        var step = manual || edit.ResumeOffsetsPending ? 1 : edit.Preview ? 2 : adjusting ? 1 : 0;
        var section = manual ? 10 + (int)edit.ManualStep : step;
        if (edit.ScrollSection != section)
        {
            ImGui.SetScrollY(0);
            edit.ScrollSection = section;
        }
        var message = edit.Error ?? (edit.Snapshot.IgnoredFaceBones > 0 ? "Facial adjustments are excluded from capture." : null);
        var layout = LivePoseLayout.Fit(height / scale, step, 0, edit.Snapshot.Rotations.Length);
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => start + new Vector2(x * scale, y * scale);
        void Position(float x, float y) => ImGui.SetCursorScreenPos(At(x, y));
        var logicalWidth = width / scale;

        Position(0, 16);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##livepose-back", new Vector2(22, 26) * scale); }
        finally { ImGui.PopStyleColor(); }
        var backHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.ChevronLeft, At(11, 29), backHovered || ImGui.IsItemFocused() ? Accent : BrowserIcon);
        if (backHovered) ShowTooltip("Back");
        if (back) { Run(LeaveLivePoseEditor); return; }
        using (fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(At(27, 16) + new Vector2(0, (26 * scale - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted("Modify with LivePose");
        }
        Position(27, 44);
        using (fonts?.Small.Push())
        {
            var subtitle = $"{edit.Emote.Name} · {ReviewOptionLabel(edit.Test(edit.Original).Option.Label).Name}";
            ImGui.TextColored(Muted, FitSingleLine(subtitle, width - 27 * scale));
            if (ImGui.IsItemHovered()) ShowTooltip(subtitle);
        }

        if (manual)
        {
            var waitingMessageHeight = 0f;
            if (edit.Error is {} waitingError)
                using (fonts?.Small.Push())
                    waitingMessageHeight = ImGui.CalcTextSize(waitingError, false, Math.Max(1, Math.Min(width - 24 * scale, 380 * scale))).Y / scale + 6;
            var waitingHeight = Math.Max(height, ((edit.ManualStep == LivePoseManualStep.Resume ? 530 : 460) + waitingMessageHeight) * scale);
            DrawLivePoseWaiting(edit, start, width, waitingHeight);
            ImGui.SetCursorScreenPos(start + new Vector2(0, waitingHeight));
            ImGui.Dummy(Vector2.Zero);
            return;
        }

        var centers = new[] { 31f, logicalWidth / 2, logicalWidth - 31 };
        for (var i = 0; i < 2; i++)
            draw.AddLine(At(centers[i] + 11, 71), At(centers[i + 1] - 11, 71),
                ImGui.GetColorU32(i < step ? Accent with { W = .7f } : Muted with { W = .25f }), scale);
        for (var i = 0; i < 3; i++)
        {
            var center = At(centers[i], 71);
            var colour = i <= step ? Accent : Muted with { W = .55f };
            draw.AddCircleFilled(center, 10 * scale, ImGui.GetColorU32(i == step ? Accent : ThemeColor(.09f, .16f, .19f)), 24);
            draw.AddCircle(center, 10 * scale, ImGui.GetColorU32(colour), 24, scale);
            if (i < step) DrawGlyph(FontAwesomeIcon.Check, center, Accent);
            else
            {
                var number = (i + 1).ToString();
                draw.AddText(SnapToPixel(center - ImGui.CalcTextSize(number) / 2), ImGui.GetColorU32(i == step ? Ink : colour), number);
            }
            using var font = fonts?.Small.Push();
            var label = new[] { "Play", "Adjust", "Preview" }[i];
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(At(centers[i], 87) - new Vector2(ImGui.CalcTextSize(label).X / 2, 0)),
                ImGui.GetColorU32(i == step ? Accent : Muted), label);
        }

        var card = At(0, layout.CardTop);
        draw.AddRectFilled(card, card + new Vector2(width, layout.CardHeight * scale), Tint(.075f, .14f, .17f), 9 * scale);
        draw.AddRect(card, card + new Vector2(width, layout.CardHeight * scale), Tint(.25f, .41f, .40f), 9 * scale);
        if (step == 0)
        {
            Position(12, layout.CardTop + 9);
            using (fonts?.Small.Push())
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - 24 * scale);
                ImGui.TextUnformatted("Play the animation and reset LivePose. For short animations, freeze it to edit.");
                ImGui.PopTextWrapPos();
            }
            Position(12, layout.CardTop + 43);
            using (fonts?.Small.Push()) ImGui.TextColored(Accent, "Use /heels livepose to access posing");
            if (ImGui.IsItemHovered()) ShowTooltip("Requires simple heels plugin");
            Position(12, layout.CardTop + 65);
            ImGui.BeginDisabled(testing is not null);
            if (DrawReviewButton("Start Animation", new Vector2(width - 24 * scale, 30 * scale))) Run(StartLivePoseAnimation);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("You can also trigger the animation manually.");
        }
        else if (step == 1)
        {
            draw.AddCircleFilled(At(15, layout.CardTop + 18), 3 * scale, ImGui.GetColorU32(Accent));
            Position(25, layout.CardTop + 9);
            ImGui.TextUnformatted(edit.ResumeOffsetsPending ? "Restoring animation…" : edit.OffsetsCleared ? "Ready to resume" : "Capturing changes");
            Position(12, layout.CardTop + 33);
            using (fonts?.Small.Push()) ImGui.TextColored(Muted, edit.ResumeOffsetsPending ? "Wait before restoring LivePose edits." : "Edit while playing or frozen.");
            DrawLivePoseReplay(At(logicalWidth - 42, layout.CardTop + 12), false);
        }
        else
        {
            Position(12, layout.CardTop + 10);
            using (fonts?.Small.Push())
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - 96 * scale);
                ImGui.TextUnformatted("Check the animation with your adjustments baked in.");
                ImGui.PopTextWrapPos();
            }
            DrawLivePoseReplay(At(logicalWidth - 74, layout.CardTop + 14), true);
        }

        DrawGlyph(FontAwesomeIcon.InfoCircle, At(8, layout.RulesTop + 8), Muted);
        Position(22, layout.RulesTop);
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, "Rotation + Position · No scale · Face excluded");
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(At(0, layout.RulesTop), At(logicalWidth, layout.RulesTop + 18)))
            ShowTooltip("Edit while the animation plays or use Freeze in LivePose. Freezing is recommended for short animations.\nUnfreeze before Reset Pose or Undo when prompted. Do not stop the animation.\nRotate or move bones. Scale changes and IK are not supported.\nLeave LivePose's Position + Rotation propagation at its default.\nCaptured rotation and position offsets apply throughout the entire animation."
                +(edit.EditingScope is {} scope ? "\n"+scope : ""));
        Position(0, layout.RulesTop + 24);
        if (message is not null)
        {
            DrawGlyph(FontAwesomeIcon.ExclamationTriangle, At(8, layout.RulesTop + 29), Amber);
            Position(22, layout.RulesTop + 22);
            using (fonts?.Small.Push())
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Amber);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(1, width - 22 * scale));
                try { ImGui.TextUnformatted(message); }
                finally { ImGui.PopTextWrapPos(); ImGui.PopStyleColor(); }
            }
        }
        // Measure the actual wrapped warning and optional selector, including
        // changes made this frame, then let all later content follow them.
        if (message is not null) ImGui.Dummy(new Vector2(0, 4 * scale));
        DrawLivePoseConnections(edit, ImGui.GetCursorScreenPos(), width);
        var contextBottom = (ImGui.GetCursorScreenPos().Y - start.Y) / scale;
        layout = LivePoseLayout.Fit(height / scale, step, Math.Max(0, contextBottom - layout.RulesTop - 26) + 6,
            edit.Snapshot.Rotations.Length);
        DrawLivePoseBonePanel(edit, At(0, layout.PanelTop), width, layout.PanelHeight * scale);
        DrawLivePoseActions(edit, step, At(0, layout.ActionsTop), width);
        ImGui.SetCursorScreenPos(At(0, layout.Height));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawLivePoseReplay(Vector2 position, bool label)
    {
        ImGui.SetCursorScreenPos(position);
        ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null || stage is not null);
        var size = new Vector2(label ? 62 : 30, 30) * Scale;
        var clicked = DrawReviewButton(label ? "Replay" : "##livepose-replay", size);
        if (!label) DrawGlyph(FontAwesomeIcon.RedoAlt, position + size / 2, Accent);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Restart the animation. You can also trigger it manually.");
        if (clicked) Run(StartLivePoseAnimation);
    }

    private void DrawLivePoseBonePanel(LivePoseEdit edit, Vector2 position, float width, float height)
    {
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(position, position + new Vector2(width, height), Tint(.065f, .12f, .15f), 9 * scale);
        draw.AddRect(position, position + new Vector2(width, height), Tint(.25f, .41f, .40f), 9 * scale);
        draw.AddRectFilled(position + Vector2.One, position + new Vector2(width - 1, 27 * scale), Tint(.11f, .19f, .23f), 9 * scale, ImDrawFlags.RoundCornersTop);
        ImGui.SetCursorScreenPos(position + new Vector2(12, 6) * scale);
        using (fonts?.Small.Push()) ImGui.TextUnformatted($"Adjusted bones · {edit.Snapshot.Rotations.Length}");
        var listPosition = position + new Vector2(8, 29) * scale;
        var listSize = new Vector2(width - 16 * scale, Math.Max(1, height - 33 * scale));
        if (edit.Snapshot.Rotations.Length == 0)
        {
            var center = listPosition + listSize / 2;
            if (listSize.Y > 55 * scale) DrawGlyph(FontAwesomeIcon.Bone, center - new Vector2(0, 14 * scale), Accent with { W = .6f });
            using var font = fonts?.Small.Push();
            const string empty = "Your adjustments will appear here";
            var label = FitSingleLine(empty, listSize.X);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(center - ImGui.CalcTextSize(label) / 2 + new Vector2(0, listSize.Y > 55 * scale ? 12 * scale : 0)),
                ImGui.GetColorU32(Muted), label);
            return;
        }
        ImGui.SetCursorScreenPos(listPosition);
        var index = 0;
        foreach (var rotation in edit.Snapshot.Rotations)
        {
            ImGui.SetCursorScreenPos(listPosition + new Vector2(0, index++ * 30 * scale));
            var row = ImGui.GetCursorScreenPos();
            var rowWidth = listSize.X;
            var rowDraw = ImGui.GetWindowDrawList();
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(row, row + new Vector2(rowWidth, 29 * scale)))
                rowDraw.AddRectFilled(row, row + new Vector2(rowWidth, 29 * scale), ImGui.GetColorU32(Accent with { W = .06f }), 4 * scale);
            DrawGlyph(FontAwesomeIcon.Bone, row + new Vector2(10, 14) * scale, Muted);
            using (fonts?.Small.Push())
            {
                var degrees = rotation.Position.LengthSquared()>.00000001f
                    ? (rotation.Degrees>.001f?$"{rotation.Degrees:0.#}° · ":"")+$"{rotation.Position.Length()*100:0.#} cm"
                    : $"{rotation.Degrees:0.0}°";
                var degreesWidth = ImGui.CalcTextSize(degrees).X;
                var name = edit.Bones.GetValueOrDefault(rotation.Bone)?.Label ?? rotation.Bone;
                rowDraw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(row + new Vector2(27, 7) * scale),
                    ImGui.GetColorU32(ImGuiCol.Text), FitSingleLine(name, rowWidth - degreesWidth - 42 * scale));
                rowDraw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(row + new Vector2(rowWidth - degreesWidth - 4 * scale, 7 * scale)), ImGui.GetColorU32(Accent), degrees);
                if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(row, row + new Vector2(rowWidth, 29 * scale))) ShowTooltip($"{name}\n{rotation.Bone}\nRotation: {rotation.Degrees:0.##}°\nPosition offset: X {rotation.Position.X:0.####}, Y {rotation.Position.Y:0.####}, Z {rotation.Position.Z:0.####}");
            }
            rowDraw.AddLine(row + new Vector2(26 * scale, 29 * scale), row + new Vector2(rowWidth, 29 * scale), Tint(.18f, .28f, .30f));
            ImGui.Dummy(new Vector2(rowWidth, 30 * scale));
        }
    }

    private void DrawLivePoseActions(LivePoseEdit edit, int step, Vector2 position, float width)
    {
        var scale = Scale;
        ImGui.SetCursorScreenPos(position);
        if (step == 0)
        {
            ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null || edit.ResumeOffsetsPending);
            if (DrawLivePosePrimary("Begin capture", FontAwesomeIcon.Circle, width)) Run(BeginLivePoseCapture);
            ImGui.EndDisabled();
        }
        else if (step == 1)
        {
            using (fonts?.Small.Push()) Center(edit.ApplyAllAnimations ? "Applies across compatible mod animations." : edit.ApplyConnected ? "Applies to the startup and loop."
                : edit.EditingScope is null ? "Applies throughout the animation." : "Applies throughout the main clip.", Muted);
            ImGui.SetCursorScreenPos(position + new Vector2(0, 20 * scale));
            var recover = edit.OffsetsCleared && !edit.ResumeOffsetsPending;
            ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null || edit.ResumeOffsetsPending || !recover && (!edit.Capturing || edit.Error is not null || edit.Snapshot.Rotations.Length == 0));
            if (DrawLivePosePrimary(recover ? "Resume editing" : "Preview changes", recover ? FontAwesomeIcon.Edit : FontAwesomeIcon.Play, width))
                Run(recover ? ReturnLivePoseOffsets : PreviewLivePose);
            ImGui.EndDisabled();
        }
        else
        {
            ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null || !livePosePreviews.Exists);
            if (DrawLivePosePrimary("Keep changes", FontAwesomeIcon.Check, width)) Run(KeepLivePoseChanges);
            ImGui.EndDisabled();
            ImGui.SetCursorScreenPos(position + new Vector2(0, 42 * scale));
            if (DrawReviewButton("Back to editing", new Vector2(width, 28 * scale))) Run(BackToLivePoseEditing);
        }
        ImGui.SetCursorScreenPos(position + new Vector2(0, (step == 2 ? 76 : step == 1 ? 60 : 42) * scale));
        if (edit.RecoveryFailed && livePosePreviews.Exists)
        {
            if (DrawCenteredLink("Recovery options", FontAwesomeIcon.ExclamationTriangle)) livePoseAbandonPrompt = true;
        }
        else if (DrawCenteredLink(step == 0 ? "Back to animations" : "Discard changes", FontAwesomeIcon.ChevronLeft))
            Run(step == 0 ? LeaveLivePoseEditor : DiscardLivePoseChanges);
    }

    private bool DrawLivePosePrimary(string label, FontAwesomeIcon icon, float width)
    {
        var clicked = Primary("##livepose-main-action", new Vector2(width, 36 * Scale), out _);
        var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
        using var font = fonts?.Action.Push();
        var text = ImGui.CalcTextSize(label);
        var left = center.X - (text.X + 24 * Scale) / 2;
        DrawGlyph(icon, new Vector2(left + 7 * Scale, center.Y), Ink);
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(new Vector2(left + 24 * Scale, center.Y - text.Y / 2)),
            ImGui.GetColorU32(Ink), label);
        return clicked;
    }
}
