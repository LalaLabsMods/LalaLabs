using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawSummonAdjustment(Review current)
    {
        var state = current.Summons!;
        var locked = !supporterMembership.Latest.Active;
        if (!summonPanelExpanded)
        {
            DrawCollapsedAdjustment("summon", "Lemure Adjustment", FontAwesomeIcon.Ghost, SummonPanelInfo,
                ref summonPanelExpanded, locked);
            return;
        }
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var gutter = 12 * scale;
        var inner = Math.Max(1, width - gutter * 2);
        var draw = ImGui.GetWindowDrawList();
        var scan = false;
        var infoHovered = false;
        bool? editSize = null;
        var ready = state.Scanned || state.Sizing || state.Position || state.Position2;
        float bottom = start.Y;
        draw.ChannelsSplit(2);
        try
        {
            draw.ChannelsSetCurrent(1);
            infoHovered = DrawAdjustmentHeader("summon", "Lemure Adjustment", FontAwesomeIcon.Ghost, SummonPanelInfo,
                start, width, ref summonPanelExpanded, locked, out var clickedMenu);
            if (clickedMenu is { } menu) summonDiagnosticMenu = menu;
            ImGui.SetCursorScreenPos(start + new Vector2(gutter, 43 * scale));
            using (fonts?.Small.Push()) ImGui.TextColored(Muted, "Fine-tune summon size and position.");
            var divider = ImGui.GetCursorScreenPos().Y + 7 * scale;
            draw.AddLine(new(start.X + gutter, divider), new(start.X + width - gutter, divider), Tint(.22f, .36f, .36f));
            ImGui.SetCursorScreenPos(new(start.X + gutter, divider + 10 * scale));
            ImGui.BeginDisabled(testing is not null || reloadPending || stage is not null || PenumbraStatus != Readiness.Ready);
            try
            {
                if (!ready)
                {
                    ImGui.BeginDisabled(locked);
                    scan = DrawVfxAction("Attempt Adjustment", "##summon-attempt", new(inner, 30 * scale), false, FontAwesomeIcon.Magic);
                    ImGui.EndDisabled();
                }
                else
                {
                    using (fonts?.Small.Push())
                    {
                        var label = state.Scanned && !state.SizeAvailable && !state.PositionAvailable ? "No supported adjustments found. You can create a report."
                            : state.Sizing || state.Position || state.Position2 ? "Test the affected emotes below." : "Choose an adjustment to begin.";
                        var textWidth = Math.Max(1, inner);
                        var textSize = ImGui.CalcTextSize(label, false, textWidth);
                        var textTop = ImGui.GetCursorScreenPos().Y;
                        ImGui.SetCursorScreenPos(new(start.X + gutter + Math.Max(0, (inner - textSize.X) / 2), textTop));
                        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + textWidth);
                        try { ImGui.TextColored(state.Unsupported > 0 ? Amber : Muted, label); }
                        finally { ImGui.PopTextWrapPos(); }
                        ImGui.SetCursorScreenPos(new(start.X + gutter, textTop + textSize.Y + 8 * scale));
                    }
                    var half = Math.Max(1, (inner - 8 * scale) / 2);
                    ImGui.BeginDisabled(locked || state.Scanned && !state.SizeAvailable);
                    if (DrawVfxAction("Adjust Size", "##summon-size", new(half, 30 * scale), state.Sizing, state.Sizing ? FontAwesomeIcon.Check : null)) editSize = true;
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(locked ? "Experimental features require Ko-Fi membership"
                        : state.Scanned && !state.SizeAvailable ? state.SizeReason ?? "Size adjustment is not supported for this summon." : "Set summon size from 10% to 120% of its original size.");
                    ImGui.EndDisabled();
                    ImGui.SameLine(0, 8 * scale);
                    ImGui.BeginDisabled(locked || state.Scanned && !state.PositionAvailable);
                    if (DrawVfxAction("Adjust Position", "##summon-position", new(half, 30 * scale), state.Position, state.Position ? FontAwesomeIcon.Check : null)) editSize = false;
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(locked ? "Experimental features require Ko-Fi membership"
                        : state.Scanned && !state.PositionAvailable ? state.PositionReason ?? "Position adjustment is not supported for this summon." : "Fine-tune sideways, height and forward/back offsets.");
                    ImGui.EndDisabled();

                }
            }
            finally { ImGui.EndDisabled(); }
            bottom = ImGui.GetCursorScreenPos().Y + 10 * scale;
            draw.ChannelsSetCurrent(0);
            draw.AddRectFilled(start, new(start.X + width, bottom), Tint(.072f, .138f, .155f), 9 * scale);
            draw.AddRect(start, new(start.X + width, bottom), ImGui.GetColorU32(Accent with { W = .75f }), 9 * scale);
        }
        finally { draw.ChannelsMerge(); }
        if (locked && !ready)
        {
            var bodyStart = start + new Vector2(0, 43 * scale);
            draw.AddRectFilled(bodyStart, new(start.X + width, bottom), Tint(.035f, .06f, .075f, .66f), 9 * scale);
            if (!infoHovered && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(bodyStart, new(start.X + width, bottom)))
                ShowTooltip("Experimental features require Ko-Fi membership");
        }
        ImGui.SetCursorScreenPos(new(start.X, bottom)); ImGui.Dummy(new Vector2(width, 8 * scale));
        if (editSize is { } sizing && !locked) OpenSummonTuning(current, sizing);
        if (scan && !locked) Run(() => ScanSummonAdjustments(current));
    }

    private void ScanSummonAdjustments(Review current)
    {
        if (modBatch is not null || !supporterMembership.Latest.Active) return;
        summonPanelExpanded = true;
        var mod = selected!; RequirePenumbraReady(mod); EndTest();
        var token = OperationToken; screen = Screen.Convert;
        StartStage("Checking summon adjustment support…", .14f, RunDisk(() =>
        {
            if (!supporterMembership.Latest.Active) throw new LalaTrainer.Core.UserNoticeException("Experimental features require Ko-Fi membership");
            var scanned = SummonConversion.ScanCapabilities(current, token, DecodePredictiveSummon);
            if (backups.HasBackup(mod)) backups.SaveReview(mod, scanned);
            return scanned;
        }), scanned => { review = scanned; reviewSummary = null; screen = Screen.Review; }, Screen.Review);
    }

    private void ChangeSummonAdjustment(Review current, bool? sizing, bool? position, int? percent, Vector3? offset)
    {
        var undoOnly = sizing == false && position == false;
        if (modBatch is not null || !supporterMembership.Latest.Active && !undoOnly) return;
        summonPanelExpanded = true;
        var mod = selected!; RequirePenumbraReady(mod); EndTest();
        var token = OperationToken; screen = Screen.Convert;
        StartStage(undoOnly ? "Reverting summon adjustments…" : "Preparing summon adjustments…", .14f, RunDisk(() =>
        {
            if (!supporterMembership.Latest.Active && !undoOnly) throw new LalaTrainer.Core.UserNoticeException("Experimental features require Ko-Fi membership");
            var conversion = SummonConversion.Configure(current, token, sizing, position, false, DecodePredictiveSummon, percent, offset);
            var changed = VfxConversion.HasWrites(current, conversion);
            if (!changed && backups.HasBackup(mod)) backups.SaveReview(mod, conversion.Review);
            return (Conversion: conversion, Changed: changed);
        }, writes: true), result =>
        {
            if (!supporterMembership.Latest.Active && !undoOnly)
                throw new LalaTrainer.Core.UserNoticeException("Experimental features require Ko-Fi membership");
            if (result.Changed) Apply(result.Conversion, retry: true, recordConversion: false);
            else { review = result.Conversion.Review; reviewSummary = null; screen = Screen.Review; }
        }, Screen.Review);
    }
}
