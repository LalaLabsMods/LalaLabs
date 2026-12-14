using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawLivePoseWaiting(LivePoseEdit edit, Vector2 start, float width, float height)
    {
        var scale = Scale;
        var resume = edit.ManualStep == LivePoseManualStep.Resume;
        var unfreeze = edit.WaitingForUnfreeze;
        var draw = ImGui.GetWindowDrawList();
        var logicalHeight = height / scale;
        var logicalWidth = width / scale;
        Vector2 At(float x, float y) => start + new Vector2(x, y) * scale;
        void Position(float x, float y) => ImGui.SetCursorScreenPos(At(x, y));
        void Centered(string text, float y, Vector4 colour)
        {
            var fitted = FitSingleLine(text, width - 8 * scale);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(),
                SnapToPixel(At(logicalWidth / 2, y) - new Vector2(ImGui.CalcTextSize(fitted).X / 2, 0)),
                ImGui.GetColorU32(colour), fitted);
        }

        // The header remains common to the workspace. Everything beneath it is
        // a single external action, rather than another adjustment step.
        var errorHeight = 0f;
        var errorWidth = Math.Max(1, Math.Min(width - 24 * scale, 380 * scale));
        if (edit.Error is { } waitingError)
            using (fonts?.Small.Push())
                errorHeight = ImGui.CalcTextSize(waitingError, false, errorWidth).Y / scale + 6;
        var groupHeight = edit.Error is null ? (resume ? 210 : 228) : (resume ? 218 : 236);
        var heroBottom = logicalHeight - (resume ? 146 : 88);
        var spacing = Math.Min(1, Math.Max(.75f, (heroBottom - 64 - errorHeight - 44) / groupHeight));
        var top = Math.Max(64, (64 + heroBottom - groupHeight * spacing - errorHeight - 44) / 2);
        float Y(float offset) => top + offset * spacing;
        var iconCenter = At(logicalWidth / 2, Y(32));
        var pulse = .85f + .15f * MathF.Sin((float)ImGui.GetTime() * 1.8f);
        for (var i = 6; i >= 1; i--)
            draw.AddCircleFilled(iconCenter, (32 + i * 7) * scale,
                ImGui.GetColorU32(Accent with { W = .012f * pulse }), 48);
        IntroductionGlyph(unfreeze ? FontAwesomeIcon.Play : resume ? FontAwesomeIcon.UndoAlt : FontAwesomeIcon.RedoAlt,
            iconCenter, Accent, 4);

        using (fonts?.Heading.Push())
        {
            Centered(unfreeze ? "Unfreeze animation" : resume ? "Press Undo" : "Press Reset Pose", Y(77), ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
            Centered("in LivePose", Y(105), ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
        }
        using (fonts?.Small.Push())
            Centered(resume ? "Bring back your previous adjustments."
                : edit.ManualStep == LivePoseManualStep.FreshReset ? "A fresh capture starts after reset."
                : "Your adjustments are saved.", Y(140), Muted);

        using (fonts?.Small.Push())
        {
            Centered("Do not stop the animation.", Y(162), Amber);
            if (unfreeze) Centered(resume ? "Then press Undo." : "Then press Reset Pose.", Y(180), Muted);
            else if (!resume) Centered(edit.ApplyConnected ? "Reset both parts if either still has changes." : "Only press Reset Pose in LivePose.", Y(180), Muted);
        }

        var status = unfreeze ? "Waiting to unfreeze…" : resume ? "Waiting for your pose…" : "Waiting for reset…";
        var statusY = Y(resume ? 194 : 212);
        var statusSize = ImGui.CalcTextSize(status);
        var statusLeft = start.X + (width - statusSize.X - 27 * scale) / 2;
        var spinnerCenter = new Vector2(statusLeft + 8 * scale, At(0, statusY).Y + statusSize.Y / 2);
        draw.AddCircle(spinnerCenter, 7 * scale, ImGui.GetColorU32(Accent with { W = .15f }), 32, 2 * scale);
        var angle = (float)ImGui.GetTime() * 2.7f;
        for (var i = 0; i < 20; i++)
        {
            var a = angle + i * MathF.PI * 1.4f / 20;
            var b = angle + (i + 1) * MathF.PI * 1.4f / 20;
            draw.AddLine(spinnerCenter + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 7 * scale,
                spinnerCenter + new Vector2(MathF.Cos(b), MathF.Sin(b)) * 7 * scale,
                ImGui.GetColorU32(Accent with { W = .35f + .65f * i / 20 }), 2 * scale);
        }
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(new Vector2(statusLeft + 27 * scale, At(0, statusY).Y)),
            ImGui.GetColorU32(Accent), status);

        if (edit.Error is { } error)
        {
            var errorY = Y(resume ? 218 : 236);
            using (fonts?.Small.Push())
            {
                var textWidth = Math.Min(errorWidth, ImGui.CalcTextSize(error, false, errorWidth).X);
                Position((width - textWidth) / (2 * scale), errorY);
                ImGui.PushStyleColor(ImGuiCol.Text, Amber);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + errorWidth);
                try { ImGui.TextUnformatted(error); }
                finally { ImGui.PopTextWrapPos(); ImGui.PopStyleColor(); }
            }
        }

        var restartWidth = Math.Min(width - 24 * scale, 210 * scale);
        Position((width - restartWidth) / (2 * scale), Y(resume ? 218 : 236) + errorHeight + 8);
        ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null || stage is not null);
        var restart = DrawReviewButton(testing is not null ? "Starting animation…" : "Start Animation", new Vector2(restartWidth, 34 * scale));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ShowTooltip("Reapply and start the animation selected for this LivePose session.");
        if (restart) { Run(StartLivePoseAnimation); return; }

        if (resume)
        {
            var dividerY = logicalHeight - 140;
            draw.AddLine(At(12, dividerY), At(logicalWidth - 12, dividerY), Tint(.23f, .36f, .40f));
            using (fonts?.Small.Push()) Centered("Prefer to begin again?", logicalHeight - 126, Muted);
            var buttonWidth = Math.Min(width, 190 * scale);
            Position((width - buttonWidth) / (2 * scale), logicalHeight - 101);
            ImGui.BeginDisabled(!supporterMembership.Latest.Active || testing is not null);
            var clicked = DrawReviewButton("##livepose-start-fresh", new Vector2(buttonWidth, 34 * scale));
            var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            using (fonts?.Action.Push())
            {
                const string label = "Start fresh";
                var textSize = ImGui.CalcTextSize(label);
                var left = center.X - (textSize.X + 25 * scale) / 2;
                DrawGlyph(FontAwesomeIcon.RedoAlt, new Vector2(left + 7 * scale, center.Y), Accent);
                draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(new Vector2(left + 25 * scale, center.Y - textSize.Y / 2)),
                    ImGui.GetColorU32(Accent), label);
            }
            ImGui.EndDisabled();
            if (clicked) { Run(StartFreshLivePoseCapture); return; }
            Position(0, logicalHeight - 51);
            if (DrawCenteredLink("Discard changes", FontAwesomeIcon.ChevronLeft, width)) Run(DiscardLivePoseChanges);
        }
        else
        {
            using var font = fonts?.Body.Push();
            var buttonSize = ImGui.CalcTextSize("Cancel") + new Vector2(28, 12) * scale;
            ImGui.SetCursorScreenPos(new Vector2(start.X + (width - buttonSize.X) / 2, At(0, logicalHeight - 55).Y));
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.Text, Accent);
            bool cancel;
            try { cancel = ImGui.Button("Cancel", buttonSize); }
            finally { ImGui.PopStyleColor(4); }
            if (cancel) Run(CancelLivePoseManualStep);
        }
    }
}
