using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const string LipSyncMembershipTooltip = "Unlock advanced adjustments with Ko-Fi membership";
    private readonly ConditionalWeakTable<Review, Dictionary<string, LipSyncPendingSettings>> lipSyncDrafts = new();
    private static string LipDraftKey(ReviewTest test) => test.Option.Id + ":" + string.Join(',', test.LipSyncAdjustments.Select(a => a.Id).Order());
    private LipSyncPendingSettings LipDraft(Review current, ReviewTest test)
    {
        var drafts = lipSyncDrafts.GetOrCreateValue(current);
        var key = LipDraftKey(test);
        if (!drafts.TryGetValue(key, out var draft))
            drafts[key] = draft = new(test.LipSyncAdjustments.First());
        return draft;
    }
    private bool LipChangesPending(Review current, ReviewTest test) => test.LipSyncAdjustments.Length > 0
        && lipSyncDrafts.TryGetValue(current, out var drafts) && drafts.TryGetValue(LipDraftKey(test), out var draft)
        && draft.Pending(test.LipSyncAdjustments, test.LipSyncPrepared);

    private void CarryLipSyncDrafts(Review? previous, Review next)
    {
        if (previous is null || ReferenceEquals(previous, next) || !lipSyncDrafts.TryGetValue(previous, out var drafts)) return;
        var target = lipSyncDrafts.GetOrCreateValue(next);
        foreach (var (key, draft) in drafts)
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var optionId)) continue;
            var ids = parts[1].Split(',').Select(int.Parse).ToHashSet();
            var before = previous.Session.Options.FirstOrDefault(o => o.Id == optionId)?.Animations.Where(a => ids.Contains(a.Id)).OrderBy(a => a.Id).ToArray();
            var after = next.Session.Options.FirstOrDefault(o => o.Id == optionId)?.Animations.Where(a => ids.Contains(a.Id)).OrderBy(a => a.Id).ToArray();
            if (before is null || after is null || before.Length != ids.Count || after.Length != ids.Count) continue;
            if (before.Select(Applied).SequenceEqual(after.Select(Applied))) target[key] = draft;
            else target[key] = new(after.First()) { Expanded = draft.Expanded };
        }
        static string Applied(AnimationCase a) => $"{a.LipSyncFullFace}:{a.LipSyncConversionType}:{a.LipSyncResumeAfterChat}:{a.LipSyncMouthOpening}:{a.NaturalMouthOpening}:{a.LipSyncOuterLipFollow}";
    }

    private void DrawLipSyncSettings(Review current, ReviewTest test, float width)
    {
        if (test.LipSyncAdjustments.Length == 0) return;
        var draft = LipDraft(current, test);
        var animations = test.LipSyncAdjustments;
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        var begin = ImGui.GetCursorScreenPos();
        var pad = 12 * scale;
        var inner = width - pad * 2;
        var busy = testing is not null || reloadPending || PenumbraStatus != Readiness.Ready;
        var pending = draft.Pending(animations, test.LipSyncPrepared);
        var tuningChanged = draft.TuningChanged(animations);
        var applyLocked = tuningChanged && !supporterMembership.Latest.Active;
        bool discardClicked = false, applyClicked = false;
        ImGui.SetCursorScreenPos(begin + new Vector2(pad, 7 * scale));
        ImGui.BeginGroup();
        ImGui.BeginDisabled(busy);
        try
        {
            var top = ImGui.GetCursorScreenPos();
            var actionSize = 22 * scale;
            var actionGap = 4 * scale;
            var collapseX = top.X + inner - actionSize;
            var applyX = collapseX - actionSize - 9 * scale;
            var discardX = applyX - actionSize - actionGap;
            var titleWidth = discardX - top.X - 6 * scale;
            var clicked = ImGui.InvisibleButton("##lip-settings-disclosure", new(titleWidth, 29 * scale));
            using (fonts?.Header.Push())
            {
                var label = FitSingleLine("Lip-sync settings", titleWidth - (pending ? 10 * scale : 0));
                var titlePosition = SnapToPixel(top + new Vector2(0, 4 * scale));
                draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), titlePosition, ImGui.GetColorU32(Accent), label);
                if (pending)
                {
                    var dot = SnapToPixel(new Vector2(titlePosition.X + ImGui.CalcTextSize(label).X + 6 * scale, top.Y + 12 * scale));
                    draw.AddCircleFilled(dot, 2.5f * scale, ImGui.GetColorU32(Amber), 12);
                    if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(dot - new Vector2(5 * scale), dot + new Vector2(5 * scale)))
                        ShowTooltip("Changes not applied.");
                }
            }
            ImGui.SetCursorScreenPos(new Vector2(discardX, top.Y + 2 * scale));
            ImGui.BeginDisabled(!pending);
            discardClicked = DrawReviewButton("##discard-lip-settings", new(actionSize));
            DrawGlyph(FontAwesomeIcon.UndoAlt, new(discardX + actionSize / 2, top.Y + 2 * scale + actionSize / 2), Accent);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Discard unapplied changes.");
            ImGui.EndDisabled();
            ImGui.SetCursorScreenPos(new Vector2(applyX, top.Y + 2 * scale));
            ImGui.BeginDisabled(!pending || applyLocked);
            if (pending) applyClicked = Primary("##apply-lip-settings", new(actionSize), out _);
            else applyClicked = DrawReviewButton("##apply-lip-settings", new(actionSize));
            DrawGlyph(FontAwesomeIcon.Check, new(applyX + actionSize / 2, top.Y + 2 * scale + actionSize / 2), pending ? Ink : Accent);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ShowTooltip(applyLocked ? LipSyncMembershipTooltip : "Apply changes.");
            ImGui.EndDisabled();
            ImGui.SetCursorScreenPos(new Vector2(collapseX, top.Y + 2 * scale));
            if (ImGui.InvisibleButton("##lip-settings-chevron", new(actionSize))) clicked = true;
            DrawGlyph(draft.Expanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown,
                new(collapseX + actionSize / 2, top.Y + 2 * scale + actionSize / 2), Accent);
            if (clicked) draft.Expanded = !draft.Expanded;
            ImGui.SetCursorScreenPos(top + new Vector2(0, 29 * scale));
            if (draft.Expanded)
            {
                var labelWidth = 42 * scale;
                var gap = 5 * scale;
                var segmentWidth = (inner - labelWidth - gap) / 2;
                using (fonts?.Small.Push())
                {
                    var row = ImGui.GetCursorScreenPos();
                    draw.AddLine(row, row + new Vector2(inner, 0), ImGui.GetColorU32(Muted with { W = .35f }));
                    ImGui.Dummy(new Vector2(0, 7 * scale));
                    RowLabel("Area");
                    var mouthOnly = animations.Any(a => a.MouthOnlyLipSync);
                    ImGui.BeginDisabled(mouthOnly);
                    if (DrawReviewButton("Full Face", new(segmentWidth, 25 * scale), draft.FullFace))
                    { draft.FullFace = true; draft.Chosen = true; }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(mouthOnly
                        ? "This lip-sync format supports Mouth Only."
                        : "Use the original facial performance, including eyes and brows.");
                    ImGui.EndDisabled();
                    ImGui.SameLine(0, gap);
                    if (DrawReviewButton("Mouth Only", new(segmentWidth, 25 * scale), !draft.FullFace))
                    { draft.FullFace = false; draft.Chosen = true; }
                    if (ImGui.IsItemHovered()) ShowTooltip("Animate the mouth while leaving eyes and brows unchanged.");
                    RowLabel("Style");
                    ImGui.BeginDisabled(animations.Any(a => a.ManualVocalTiming is not null));
                    if (DrawReviewButton("Original", new(segmentWidth, 25 * scale), draft.Type == 1)) { draft.Type = 1; draft.Chosen = true; }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(animations.Any(a => a.ManualVocalTiming is not null)
                        ? "Created lip sync uses Natural mouth movements."
                        : "Type 1 · Original\n\nAllows adjusting the mouth and lips, but has sharper movements.");
                    ImGui.EndDisabled();
                    ImGui.SameLine(0, gap);
                    if (DrawReviewButton("##natural-lip-style", new(segmentWidth, 25 * scale), draft.Type == 2)) { draft.Type = 2; draft.Chosen = true; }
                    var typeTop = ImGui.GetItemRectMin();
                    var naturalSize = ImGui.CalcTextSize("Natural");
                    var badgeWidth = ImGui.CalcTextSize("NEW").X + 14 * scale;
                    var left = typeTop.X + (segmentWidth - naturalSize.X - badgeWidth - 5 * scale) / 2;
                    draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(new(left, typeTop.Y + (25 * scale - naturalSize.Y) / 2)), ImGui.GetColorU32(Accent), "Natural");
                    DrawExperimentalBadge(new(left + naturalSize.X + 5 * scale, typeTop.Y + 2.5f * scale), scale, "NEW");
                    if (ImGui.IsItemHovered()) ShowTooltip("Type 2 · Natural\n\nImproved, smoother mouth movements, but only mouth opening can be adjusted.");
                    PadPlan(6);
                    var chatLabel = "Continue after speaking in chat";
                    if (ImGui.CalcTextSize(chatLabel).X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X > inner)
                        chatLabel = "Continue after speaking\nin chat";
                    if (ImGui.Checkbox(chatLabel + "##pending-chat", ref draft.ResumeChat)) draft.Chosen = true;
                    if (ImGui.IsItemHovered()) ShowTooltip("Uses short clips so lip sync can resume after chat. Brief pauses may occur.");
                    var locked = !supporterMembership.Latest.Active;
                    PadPlan(5);
                    if (locked) DrawLipMembershipNotice(inner);
                    else
                    {
                        var sliderGap = 14 * scale;
                        var sliderWidth = (inner - sliderGap) / 2;
                        ImGui.BeginGroup();
                        if (draft.Type == 2) Slider("Mouth opening", "##pending-natural-opening", ref draft.NaturalOpening, sliderWidth, maximum: LipSyncAdjustment.MaximumMouthOpening);
                        else Slider("Mouth opening", "##pending-original-opening", ref draft.OriginalOpening, sliderWidth, maximum: LipSyncAdjustment.MaximumMouthOpening);
                        ImGui.EndGroup();
                        ImGui.SameLine(0, sliderGap);
                        ImGui.BeginGroup();
                        ImGui.BeginDisabled(draft.Type == 2);
                        var naturalFollow = 30;
                        if (draft.Type == 2) Slider("Outer lip", "##pending-natural-follow", ref naturalFollow, sliderWidth,
                            "Natural uses fixed outer lip movement. Choose Original to adjust it.");
                        else Slider("Outer lip", "##pending-lip-follow", ref draft.OuterFollow, sliderWidth);
                        ImGui.EndDisabled();
                        ImGui.EndGroup();
                    }
                }

                void RowLabel(string label)
                {
                    var at = ImGui.GetCursorScreenPos();
                    draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(at + new Vector2(0, 6 * scale)), ImGui.GetColorU32(Muted), label);
                    ImGui.Dummy(new Vector2(labelWidth - ImGui.GetStyle().ItemSpacing.X, 25 * scale));
                    ImGui.SameLine();
                }
                void Slider(string label, string id, ref int value, float sliderWidth, string? disabledHint = null, int maximum = 100)
                {
                    var at = ImGui.GetCursorScreenPos();
                    using (fonts?.Small.Push())
                    {
                        ImGui.TextUnformatted(label);
                        var percent = value + "%";
                        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(at + new Vector2(sliderWidth - ImGui.CalcTextSize(percent).X, 0)), ImGui.GetColorU32(Accent), percent);
                    }
                    ImGui.SetNextItemWidth(sliderWidth);
                    // Keep the native slider's keyboard/mouse behaviour, but render
                    // the mockup's thin rail and circular handle instead of a box.
                    ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.SliderGrab, Vector4.Zero);
                    ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Vector4.Zero);
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
                    ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, 10 * scale);
                    try
                    {
                        if (ImGui.SliderInt(id, ref value, 0, maximum, "", ImGuiSliderFlags.AlwaysClamp)) draft.Chosen = true;
                    }
                    finally { ImGui.PopStyleVar(2); ImGui.PopStyleColor(6); }
                    var a = ImGui.GetItemRectMin(); var b = ImGui.GetItemRectMax();
                    var left = a.X + 7 * scale; var right = b.X - 7 * scale;
                    var center = SnapToPixel(new Vector2(left + (right - left) * value / maximum, (a.Y + b.Y) / 2));
                    var rail = SnapToPixel(new Vector2(left, center.Y));
                    draw.AddRectFilled(rail - new Vector2(0, 1.5f * scale), new Vector2(right, center.Y + 1.5f * scale), ImGui.GetColorU32(Muted with { W = .45f }), 2 * scale);
                    draw.AddRectFilled(rail - new Vector2(0, 1.5f * scale), center + new Vector2(0, 1.5f * scale), ImGui.GetColorU32(Accent), 2 * scale);
                    draw.AddCircleFilled(center, 5 * scale, ImGui.GetColorU32(Accent), 24);
                    draw.AddCircle(center, 5 * scale, ImGui.GetColorU32(Vector4.Lerp(Accent, Vector4.One, .6f)), 24, scale);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(disabledHint ?? (!supporterMembership.Latest.Active
                        ? LipSyncMembershipTooltip : label == "Mouth opening" ? "Adjust how far the mouth opens." : "Help the surrounding lips follow the mouth opening."));
                }
            }
        }
        finally { ImGui.EndDisabled(); ImGui.EndGroup(); }
        var end = ImGui.GetItemRectMax();
        var height = end.Y - begin.Y + 8 * scale;
        draw.AddRect(begin, begin + new Vector2(width, height), ImGui.GetColorU32(Accent with { W = .4f }), 8 * scale);
        ImGui.SetCursorScreenPos(begin); ImGui.Dummy(new Vector2(width, height));
        if (discardClicked)
            lipSyncDrafts.GetOrCreateValue(current)[LipDraftKey(test)] = new(animations.First()) { Expanded = draft.Expanded };
        else if (applyClicked)
        {
            var full = draft.FullFace; var type = draft.Type; var chat = draft.ResumeChat;
            var adjustment = tuningChanged ? draft.Adjustment : null;
            Run(() => Retry(test.Option, animations.Select(a => a.Id).ToArray(), lipSyncFullFace: full,
                lipSyncConversionType: type, lipSyncResumeAfterChat: chat, lipSyncAdjustment: adjustment));
        }
    }

    private void DrawLipMembershipNotice(float width)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var at = SnapToPixel(ImGui.GetCursorScreenPos());
        var textWidth = Math.Max(1, width - 22 * scale);
        const string introduction = "Unlock advanced adjustments with";
        const string membership = "Ko-Fi membership";
        var firstHeight = ImGui.CalcTextSize(introduction, false, textWidth).Y;
        var lineHeight = ImGui.GetTextLineHeight();
        var height = firstHeight + lineHeight + 2 * scale;
        var clicked = ImGui.InvisibleButton("##lip-membership", new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        DrawGlyph(FontAwesomeIcon.Lock, at + new Vector2(7 * scale, firstHeight / 2), Muted);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), at + new Vector2(22 * scale, 0), ImGui.GetColorU32(Muted),
            introduction, textWidth);
        var link = SnapToPixel(at + new Vector2(22 * scale, firstHeight + 2 * scale));
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), link, ImGui.GetColorU32(Amber), membership);
        if (hovered)
            draw.AddLine(link + new Vector2(0, lineHeight), link + new Vector2(ImGui.CalcTextSize(membership).X, lineHeight), ImGui.GetColorU32(Amber));
        if (clicked) koFiPromptOpen = true;
    }
}
