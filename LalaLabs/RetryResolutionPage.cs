using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawRetryResolution(ReviewTest test, EmoteDisplay emote, string name, Vector2 start, float width, float gutter)
    {
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        const string status = "No alternatives available for this test";
        string statusLabel;
        Vector2 statusSize;
        using (fonts?.Small.Push())
        {
            statusLabel = FitSingleLine(status, (width - gutter * 2) * .65f);
            statusSize = ImGui.CalcTextSize(statusLabel);
        }
        draw.AddLine(start + new Vector2(gutter, 0), start + new Vector2(width - gutter, 0), Tint(.19f, .31f, .31f));
        ImGui.SetCursorScreenPos(start + new Vector2(gutter, 9 * scale));
        var titleHeight = ImGui.GetTextLineHeight();
        var nameLabel = FitSingleLine(name, width - gutter * 2 - statusSize.X - 12 * scale);
        ImGui.TextUnformatted(nameLabel);
        if (ImGui.IsItemHovered() && modBatch?.Owner(test.Option)?.Mod is { } owner) ShowTooltip(owner.Name);
        else if (ImGui.IsItemHovered() && nameLabel != name) ShowTooltip(name);
        using (fonts?.Small.Push())
        {
            ImGui.SetCursorScreenPos(start + new Vector2(width - gutter - statusSize.X,
                9 * scale + (titleHeight - statusSize.Y) / 2));
            ImGui.TextColored(Amber, statusLabel);
            if (ImGui.IsItemHovered() && statusLabel != status) ShowTooltip(status);
        }
        ImGui.SetCursorScreenPos(start + new Vector2(gutter, 32 * scale));
        var vanillaIds=ExpressionConversion.StandaloneFaces(test).Select(a=>a.Id).ToArray();
        ImGui.BeginDisabled(testing is not null || reloadPending || PenumbraStatus != Readiness.Ready);
        try
        {
            if(vanillaIds.Length>0)
            {
                if(DrawReviewButton("Use vanilla expression",new Vector2(width-gutter*2,28*scale)))
                    OpenExpressionPicker(test,emote);
                ImGui.SetCursorScreenPos(start+new Vector2(gutter,64*scale));
            }
            DrawRetryResolutionButtons(width - gutter * 2, restart => Run(() => RecoverReviewAnimation(test, restart)));
        }
        finally { ImGui.EndDisabled(); }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, (vanillaIds.Length>0 ? 100 : 68) * scale));
    }

    private void DrawRetryResolutionButtons(float width, Action<bool> recover)
    {
        var half = (width - 8 * Scale) / 2;
        if (DrawReviewButton("Revert and skip", new Vector2(half, 28 * Scale))) recover(false);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Reverts the changes and skips this animation");
        ImGui.SameLine(0, 8 * Scale);
        if (DrawReviewButton("Revert & Re-Test", new Vector2(half, 28 * Scale))) recover(true);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Reverts the changes and allows you to cycle through the conversion again");
    }

    private void RecoverReviewAnimation(ReviewTest test, bool restart, bool fromMenu = false)
    {
        ActivateBatchOption(test.Option);
        var mod = selected!;
        var current = review!;
        InitializeGenderLinks(test);
        if (GenderLinked(test)) test = new ReviewTest(test.Option, test.Animations.Concat(LinkedMembers(test)).Distinct().ToArray());
        var ids = fromMenu ? RetryResolution.MenuIds(test) : RetryResolution.FailedIds(test);
        if (ids.Length == 0) return;
        RequirePenumbraReady(mod);
        EndTest();
        var pendingFeedback = feedbackWrite;
        screen = Screen.Convert;
        StartStage(restart ? "Reverting and preparing this animation…" : "Reverting this animation…", .18f, RunDisk(() =>
        {
            pendingFeedback?.GetAwaiter().GetResult();
            return restart ? RetryResolution.RevertAndPrepareRestart(current,mod,backups,test.Option.Id,ids,OperationToken,
                RetargetPredictivePap,facialConversion.ForPreparation(OperationToken))
                : RetryResolution.Revert(current, mod, backups, test.Option.Id, ids, false, OperationToken);
        }), conversion => Apply(conversion, retry: true, reapplyAdjustments: false, recordConversion: false,
            afterApply: ready =>
            {
                reviewSummary = batchSummary = null;
                var prepared=ready.Session.Options.Single(o=>o.Id==test.Option.Id).Animations.Any(a=>ids.Contains(a.Id) && ReviewTest.HasPlaybackMapping(a));
                Notify(restart ? prepared ? "Animation prepared. Press Test to play it." : "Animation reverted, but no supported conversion could be prepared."
                    : "Animation reverted and skipped.",restart && !prepared ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.CheckCircle);
            }), Screen.Review);
    }

    private void RestartReviewAnimation(ReviewTest test)
    {
        ActivateBatchOption(test.Option);
        RequirePenumbraReady(selected);
        EndTest();
        var current = review!;
        var ids = test.Animations.Where(a => a.RestartConversion || a.ConversionSkipped).Select(a => a.Id).ToArray();
        screen = Screen.Convert;
        StartStage("Starting conversion again…", .18f, RunDisk(() => RetryResolution.PrepareRestart(current,
            test.Option.Id, ids, OperationToken, RetargetPredictivePap, facialConversion.ForPreparation(OperationToken))), conversion =>
            Apply(conversion, retry: true, afterApply: _ =>
            {
                reviewSummary = batchSummary = null;
            }), Screen.Review);
    }
}
