using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawVfxAdjustment(Review current)
    {
        var state = current.Vfx ?? new VfxAdjustmentState();
        var membershipLocked = !supporterMembership.Latest.Active;
        if (!vfxPanelExpanded)
        {
            DrawCollapsedAdjustment("vfx", "VFX Adjustment", FontAwesomeIcon.Magic, VfxPanelInfo,
                ref vfxPanelExpanded, membershipLocked);
            return;
        }
        var scale = Scale;
        var width = ImGui.GetContentRegionAvail().X;
        var gutter = 12 * scale;
        var inner = Math.Max(1, width - 2 * gutter);
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var test = false;
        
        var panelBottom = start.Y;
        bool? sizeChange = null, positionChange = null;
        var heightChange = false;
        draw.ChannelsSplit(2);
        try
        {
            draw.ChannelsSetCurrent(1);
            DrawAdjustmentHeader("vfx", "VFX Adjustment", FontAwesomeIcon.Magic, VfxPanelInfo,
                start, width, ref vfxPanelExpanded, membershipLocked, out var clickedMenu);
            if (clickedMenu is { } menu) vfxOptionsMenu = menu;
            ImGui.SetCursorScreenPos(start + new Vector2(gutter, 43 * scale));
            using (fonts?.Small.Push())
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + inner);
                try { ImGui.TextColored(Muted, "Attempts to resize any detected VFX down to Lalafell size"); }
                finally { ImGui.PopTextWrapPos(); }
            }
            var divider = ImGui.GetCursorScreenPos().Y + 7 * scale;
            draw.AddLine(new(start.X + gutter, divider), new(start.X + width - gutter, divider), Tint(.22f, .36f, .36f));
            ImGui.SetCursorScreenPos(new(start.X + gutter, divider + 10 * scale));

            if (state.Attempted && (state.UnsupportedEffects > 0 || state.LimitedEffects > 0))
            {
                var message = state.UnsupportedEffects > 0
                    ? state.UnsupportedEffects == 1 ? "One detected VFX can't be adjusted yet. It has been left unchanged."
                        : $"{state.UnsupportedEffects} detected VFX can't be adjusted yet. They have been left unchanged."
                    : "Some detected VFX only support one adjustment.";
                if (state.UnsupportedEffects > 0 && state.LimitedEffects > 0)
                    message += " Some others only support one adjustment.";
                using var font = fonts?.Small.Push();
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + inner);
                try { ImGui.TextColored(Amber, message); }
                finally { ImGui.PopTextWrapPos(); }
                ImGui.Dummy(new Vector2(0, 5 * scale));
                ImGui.SetCursorScreenPos(new(start.X + gutter, ImGui.GetCursorScreenPos().Y));
            }

            ImGui.BeginDisabled(testing is not null || reloadPending || PenumbraStatus != Readiness.Ready);
            try
            {
                if (!state.Active)
                {
                    ImGui.BeginDisabled(membershipLocked);
                    if (DrawVfxAction("Attempt Adjustment", "##vfx-test", new Vector2(inner, 30 * scale), false, FontAwesomeIcon.Magic)) test = true;
                    ImGui.EndDisabled();
                }
                else
                {
                    ImGui.BeginDisabled(membershipLocked);
                    var half = Math.Max(1, (inner - 8 * scale) / 2);
                    ImGui.BeginDisabled(!state.SizeAvailable);
                    try
                    {
                        if (DrawVfxAction("Adjust Size", "##vfx-size", new Vector2(half, 30 * scale), state.AdjustSize,
                            state.AdjustSize ? FontAwesomeIcon.Check : null)) sizeChange = true;
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(state.SizeAvailable
                            ? "Fine-tune VFX size. Recommended: 50% of original." : state.SizeReason ?? "Size adjustment is not supported for these effects.");
                    }
                    finally { ImGui.EndDisabled(); }
                    ImGui.SameLine(0, 8 * scale);
                    ImGui.BeginDisabled(!state.PositionAvailable);
                    try
                    {
                        if (DrawVfxAction("Adjust Spread", "##vfx-position", new Vector2(half, 30 * scale), state.AdjustPosition,
                            state.AdjustPosition ? FontAwesomeIcon.Check : null)) positionChange = true;
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(state.PositionAvailable
                            ? "Adjust how far the VFX extends from its attachment points. Lower values bring it closer together."
                            : state.PositionReason ?? "Spread adjustment is not supported for these effects.");
                    }
                    finally { ImGui.EndDisabled(); }
                    PadPlan(7);
                    ImGui.SetCursorScreenPos(new Vector2(start.X + gutter + (inner - half) / 2, ImGui.GetCursorScreenPos().Y));
                    ImGui.BeginDisabled(!state.HeightAvailable);
                    try
                    {
                        if (DrawVfxAction("Adjust Height", "##vfx-height", new Vector2(half, 30 * scale), state.HeightOffset != 0,
                            state.HeightOffset != 0 ? FontAwesomeIcon.Check : null)) heightChange = true;
                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(state.HeightAvailable
                            ? "Move supported VFX up or down from their attachment. Other effects are left unchanged."
                            : state.HeightReason ?? "Height adjustment is not supported for these effects.");
                    }
                    finally { ImGui.EndDisabled(); }
                    ImGui.EndDisabled();
                    PadPlan(7);
                    using (fonts?.Small.Push()) Center(state.AdjustSize || state.AdjustPosition || state.HeightOffset != 0 ? "Test the affected emotes below." : "Choose an adjustment to begin.", Muted);
                }
            }
            finally { ImGui.EndDisabled(); }
            var bottom = ImGui.GetCursorScreenPos().Y + 9 * scale;
            panelBottom = bottom;
            draw.ChannelsSetCurrent(0);
            draw.AddRectFilled(start, new(start.X + width, bottom), Tint(.072f, .138f, .155f), 9 * scale);
            draw.AddRect(start, new(start.X + width, bottom), ImGui.GetColorU32(Accent with { W = .75f }), 9 * scale);
            ImGui.SetCursorScreenPos(new(start.X, bottom));
        }
        finally { draw.ChannelsMerge(); }
        if (membershipLocked && !state.Active)
        {
            var end = new Vector2(start.X + width, panelBottom);
            var bodyStart = start + new Vector2(0, 43 * scale);
            draw.AddRectFilled(bodyStart, end, Tint(.035f, .06f, .075f, .66f), 9 * scale);
            if (ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
                && ImGui.IsMouseHoveringRect(bodyStart, end))
                ShowTooltip("Experimental features require Ko-Fi membership");
        }
        ImGui.Dummy(new Vector2(width, 8 * scale));
        if (!membershipLocked && test) Run(() => ChangeVfxAdjustment(current, null, null, false, rescan: true));
        if (!membershipLocked && (sizeChange is not null || positionChange is not null)) OpenVfxTuning(current, sizeChange is not null);
        if (!membershipLocked && heightChange) OpenVfxHeightTuning(current);
    }

    private float DrawVfxExperimentalBadge(Vector2 start, float width, float gutter, float scale)
    {
        using var font = fonts?.Small.Push();
        const string label = "Experimental";
        var badgeWidth = ImGui.CalcTextSize(label).X + 14 * scale;
        var badge = start + new Vector2(width - gutter - badgeWidth, 14 * scale);
        return DrawExperimentalBadge(badge, scale);
    }

    private float DrawExperimentalBadge(Vector2 badge, float scale, string label = "Experimental")
    {
        using var font = fonts?.Small.Push();
        var badgeWidth = ImGui.CalcTextSize(label).X + 14 * scale;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(badge, badge + new Vector2(badgeWidth, 20 * scale), ImGui.GetColorU32(Amber with { W = .12f }), 7 * scale);
        draw.AddRect(badge, badge + new Vector2(badgeWidth, 20 * scale), ImGui.GetColorU32(Amber with { W = .55f }), 7 * scale);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(badge + new Vector2(7 * scale, (20 * scale - ImGui.GetTextLineHeight()) / 2)),
            ImGui.GetColorU32(Amber), label);
        return badgeWidth;
    }

    private bool DrawVfxAction(string label, string id, Vector2 size, bool selected, FontAwesomeIcon? icon)
    {
        using var font = fonts?.Action.Push();
        var start = ImGui.GetCursorScreenPos();
        var clicked = DrawReviewButton(id, size, selected);
        var iconSpace = icon is null ? 0 : 20 * Scale;
        label = FitSingleLine(label, Math.Max(1, size.X - iconSpace - 8 * Scale));
        var labelWidth = ImGui.CalcTextSize(label).X;
        var text = start + new Vector2((size.X - labelWidth - iconSpace) / 2 + iconSpace, (size.Y - ImGui.GetTextLineHeight()) / 2);
        if (icon is { } glyph) DrawGlyph(glyph, new(text.X - 12 * Scale, start.Y + size.Y / 2), Accent);
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(text), ImGui.GetColorU32(Accent), label);
        return clicked;
    }

    private void ChangeVfxAdjustment(Review current, bool? size, bool? position, bool revert, int? sizePercent = null, int? positionPercent = null,
        bool rescan = false, float? heightOffset = null)
    {
        if (modBatch is not null)
        {
            Notify("VFX Editing is not available when converting multiple mods", FontAwesomeIcon.ExclamationTriangle);
            return;
        }
        if (!supporterMembership.Latest.Active && !revert)
        {
            Notify("Experimental features require Ko-Fi membership", FontAwesomeIcon.Lock);
            return;
        }
        var mod = selected!;
        vfxPanelExpanded = true;
        RequirePenumbraReady(mod);
        EndTest();
        var token = OperationToken;
        screen = Screen.Convert;
        StartStage(revert ? "Reverting VFX adjustments…" : "Preparing VFX adjustments…", .14f, RunDisk(() =>
        {
            if (!supporterMembership.Latest.Active && !revert)
                throw new LalaTrainer.Core.UserNoticeException("Experimental features require Ko-Fi membership");
            var conversion = rescan ? VfxConversion.Rescan(current, token)
                : VfxConversion.Configure(current, token, size, position, revert, sizePercent, positionPercent, heightOffset);
            var changed = VfxConversion.HasWrites(current, conversion);
            if (!changed && backups.HasBackup(mod))
            {
                if (mod.IsMissing()) throw new ModInstallMissingException();
                backups.SaveReview(mod, conversion.Review);
            }
            return (Conversion: conversion, Changed: changed);
        }, writes: true), result =>
        {
            if (!supporterMembership.Latest.Active && !revert)
                throw new LalaTrainer.Core.UserNoticeException("Experimental features require Ko-Fi membership");
            if (result.Changed)
                Apply(result.Conversion, retry: true, afterApply: _ =>
                {
                    if (revert) Notify("Experimental VFX adjustments reverted.", FontAwesomeIcon.CheckCircle);
                });
            else
            {
                review = result.Conversion.Review;
                reviewSummary = null;
                screen = Screen.Review;
                if (revert) Notify("Experimental VFX adjustments reverted.", FontAwesomeIcon.CheckCircle);
            }
        }, Screen.Review);
    }
}

