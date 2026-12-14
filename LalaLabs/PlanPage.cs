using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const float PlanIconInset = 17;
    private const float PlanTextInset = 32;
    private bool showPlanDetails;
    private bool showAllPlanEmotes;
    private sealed record PlanSummary(Review Review, int Existing, int Ready, AnimationCase[] Blocked,
        bool Nofflebones, bool Ivcs, bool MentionsIvcs, EmoteDisplay[] Previews, bool Conditional);
    private PlanSummary? planSummary;

    private PlanSummary SummarizePlan(Review result)
    {
        if (planSummary is { } cached && ReferenceEquals(cached.Review, result)) return cached;
        var animations = result.Rows.Where(row => LalafellVersions.Enabled(result.Session, row.Animation)).Select(row => row.Animation).ToArray();
        var ready = animations.Where(animation => result.PreparationPending
            ? Conversion.IsOverviewCandidate(animation) : animation.Awaiting).ToArray();
        var existing = ready.Count(animation => result.PreparationPending ? animation.HadExistingLala : animation.ExistingTrial);
        var blocked = animations.Where(animation => !(result.PreparationPending
            ? Conversion.IsOverviewCandidate(animation) : animation.Awaiting) && !animation.LipSyncDeferred).ToArray();
        var trials = ready.SelectMany(animation => animation.PapTrials ?? []).ToArray();
        var nofflebones = trials.Any(trial => trial.Inspection == AutomaticConversion.NofflebonesInspection);
        var ivcs = trials.Any(trial => trial.Method is "YasStrip" or "YasStripAndSort");
        var description = result.Session.Documents.FirstOrDefault()?.Root["Description"]?.ToString() ?? "";
        var mentionsIvcs = Regex.IsMatch(description, @"\b(?:requires?|needs?)\s+(?:the\s+)?IVCS\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var previews = (ready.Length > 0 ? ready : animations).Select(Label)
            .Where(emote => emote.Emote is not null || emote.Command.Length > 0 || emote.ManualTestHint is not null)
            .DistinctBy(emote => (emote.Name, emote.Command)).ToArray();
        var conditional = result.Rows.Any(row => row.Animation.Awaiting && result.Conditions.Describe(row.Option) is not null);
        return planSummary = new(result, existing, ready.Length, blocked, nofflebones, ivcs, mentionsIvcs, previews, conditional);
    }

    private void DrawPlan()
    {
        if (modBatch is not null) { DrawBatchPlan(); return; }
        var result = review!;
        var (_, existing, ready, blocked, nofflebones, ivcs, mentionsIvcs, previews, conditional) = SummarizePlan(result);
        var toConvert = ready - existing;
        var scale = Scale;
        var actionHeight = (ready > 0 ? 86 : 58) * scale;
        var content = BeginPageScroll("scan-results", MathF.Max(1, ImGui.GetContentRegionAvail().Y - actionHeight));
        try
        {
            if (content)
            {
                PadPlan(7);
                DrawMascot(ready == 0 || blocked.Length > 0 ? MascotExpression.NeedsReview : MascotExpression.ReadyToTest, .67f);
                Heading(result.PreparationPending ? ready > 0 ? "Mod overview" : "No animation candidates"
                    : ready > 0 ? "Ready to review" : "No animations ready to test");
                CenterModName(result.Session.DisplayName, selected);
                DrawSafetyNotice(result);
                PadPlan(8);
                DrawPlanBreakdown(existing, toConvert, blocked);
                PadPlan(7);
                DrawEmotePreview(previews);

                if (conditional)
                    DrawPlanRequirement("Some tests need specific mod settings");

                if (ready > 0 && (nofflebones || ivcs || mentionsIvcs))
                {
                    if (nofflebones) DrawPlanRequirement("Test with Nofflebones Skeleton");
                    if (ivcs) DrawPlanRequirement("Test with an IVCS-compatible skeleton");
                    else if (mentionsIvcs) DrawPlanRequirement("The mod lists IVCS as a requirement");
                }
                PadPlan(5);
            }
        }
        finally
        {
            EndPageScroll();
        }

        var facialReview = ready == 0 && result.Rows.Any(row => FacialConversion.IsFace(row.Animation));
        var action = toConvert > 0 ? "Convert & review"
            : existing > 0 ? "Test existing support" : facialReview ? result.Rows.Any(row => row.Animation.IsLipSync) ? "Review lip sync" : "Review expressions" : "Choose another mod";
        ImGui.BeginDisabled(ready > 0 && PenumbraStatus != Readiness.Ready);
        bool clicked;
        try { clicked = DrawPlanPrimary(action); }
        finally { ImGui.EndDisabled(); }
        if (clicked)
        {
            if (facialReview && !result.PreparationPending) { plan = null; screen = Screen.Review; }
            else if (ready == 0 && !facialReview) Run(Browse);
            else Run(() => Apply(plan!, retry: false, existingOnly: toConvert == 0));
            return;
        }
        if (ready > 0 && DrawCenteredLink("Back to mods", FontAwesomeIcon.ChevronLeft)) Run(Browse);
    }

    private static string AnimationCount(int count) => count == 1 ? "1 animation" : $"{count} animations";

    private static void PadPlan(float pixels) => ImGui.SetCursorPosY(ImGui.GetCursorPosY() + pixels * Scale);

    private void CenterModName(string name, ModEntry? mod = null)
    {
        if (mod is not null)
        {
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var iconSize = new Vector2(20 * Scale, Math.Max(20 * Scale, ImGui.GetTextLineHeight()));
            var modSettings = screen == Screen.Review && modBatch is null && expressQueue is null && review is not null;
            var manageBackups = modBatch is null && expressQueue is null;
            var iconsWidth = iconSize.X * ((modSettings ? 2 : 1) + (manageBackups ? 1 : 0));
            var clippedName = FitSingleLine(name, Math.Max(1, width - iconsWidth - 4 * Scale));
            var groupWidth = ImGui.CalcTextSize(clippedName).X + iconsWidth + 4 * Scale;
            ImGui.SetCursorScreenPos(start + new Vector2((width - groupWidth) / 2, (iconSize.Y - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextColored(Muted, clippedName);
            if (clippedName != name && ImGui.IsItemHovered()) ShowTooltip(name);
            var button = start + new Vector2((width + groupWidth) / 2 - iconsWidth, 0);
            ImGui.SetCursorScreenPos(button);
            if (ImGui.InvisibleButton("##open-mod-penumbra", iconSize)) Run(() => penumbra.OpenMod(mod));
            var hovered = ImGui.IsItemHovered();
            DrawGlyph(FontAwesomeIcon.ExternalLinkAlt, button + iconSize / 2, hovered || ImGui.IsItemFocused() ? Accent : Muted);
            if (hovered) ShowTooltip("Open in Penumbra");
            if (modSettings)
            {
                button.X += iconSize.X;
                ImGui.SetCursorScreenPos(button);
                if (ImGui.InvisibleButton("##mod-test-settings", iconSize)) Run(OpenModTestSettings);
                DrawGlyph(FontAwesomeIcon.Cog, button + iconSize / 2, ImGui.IsItemHovered() || modTestSettingsOpen ? Accent : Muted);
                if (modTestEdits.Count > 0) ImGui.GetWindowDrawList().AddCircleFilled(button + new Vector2(iconSize.X - 3 * Scale, 3 * Scale), 2 * Scale, ImGui.GetColorU32(Accent));
                if (ImGui.IsItemHovered()) ShowTooltip("Mod Settings");
            }
            if(manageBackups)
            {
                button.X+=iconSize.X;
                ImGui.SetCursorScreenPos(button);
                if(ImGui.InvisibleButton("##manage-mod-backups",iconSize))Run(()=>OpenBackupManager(mod));
                DrawGlyph(FontAwesomeIcon.History,button+iconSize/2,ImGui.IsItemHovered()?Accent:Muted);
                if(ImGui.IsItemHovered())ShowTooltip("Manage backups");
            }
            ImGui.SetCursorScreenPos(start + new Vector2(0, iconSize.Y + ImGui.GetStyle().ItemSpacing.Y));
            return;
        }
        var clipped = FitSingleLine(name, ImGui.GetContentRegionAvail().X);
        Center(clipped, Muted);
        if (clipped != name && ImGui.IsItemHovered()) ShowTooltip(name);
    }

    private void DrawEmotePreview(EmoteDisplay[] emotes)
    {
        if (emotes.Length == 0) return;
        var scale = Scale;
        var shown = showAllPlanEmotes ? emotes.Length : Math.Min(2, emotes.Length);
        var width = ImGui.GetContentRegionAvail().X;
        var gap = 8 * scale;
        var tileWidth = shown == 1 ? width : (width - gap) / 2;
        var height = 53 * scale;
        for (var i = 0; i < shown; i += 2)
        {
            var start = ImGui.GetCursorScreenPos();
            DrawEmoteTile(emotes[i], start, new Vector2(tileWidth, height));
            if (i + 1 < shown)
                DrawEmoteTile(emotes[i + 1], start + new Vector2(tileWidth + gap, 0), new Vector2(tileWidth, height));
            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(new Vector2(width, height));
        }
        if (emotes.Length > 2 && DrawCenteredLink(showAllPlanEmotes ? "Show fewer emotes" : $"View all {emotes.Length} emotes",
                showAllPlanEmotes ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown))
            showAllPlanEmotes = !showAllPlanEmotes;
    }

    private void DrawEmoteTile(EmoteDisplay emote, Vector2 start, Vector2 size)
    {
        var scale = Scale;
        if (!ImGui.IsRectVisible(start, start + size)) return;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, Tint(.072f, .138f, .155f), 8 * scale);
        draw.AddRect(start, start + size, Tint(.23f, .44f, .40f), 8 * scale);
        var iconSize = 34 * scale;
        ImGui.SetCursorScreenPos(start + new Vector2(9 * scale, (size.Y - iconSize) / 2));
        DrawIcon(emote, iconSize);
        const float textInset = 51;
        var label = FitSingleLine(emote.Name, size.X - (textInset + 8) * scale);
        var text = SnapToPixel(start + new Vector2(textInset * scale, (size.Y - ImGui.GetTextLineHeight()) / 2));
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), text, ImGui.GetColorU32(ImGuiCol.Text), label);
        if (label != emote.Name && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, start + size))
            ShowTooltip(emote.Name);
    }

    private bool DrawWarningBar(string label,string? dismissId=null)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var textWidth = width - (PlanTextInset + 12) * scale;
        var textHeight = ImGui.CalcTextSize(label, false, textWidth).Y;
        var height = MathF.Max(35 * scale, textHeight + 14 * scale);
        var size = new Vector2(width, height);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, Tint(.12f, .22f, .21f), 7 * scale);
        draw.AddRect(start, start + size, Tint(.23f, .43f, .40f), 7 * scale);
        DrawGlyph(FontAwesomeIcon.ExclamationCircle, start + new Vector2(PlanIconInset * scale, height / 2), Amber);

        ImGui.SetCursorScreenPos(start + new Vector2(PlanTextInset * scale, (height - textHeight) / 2));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + textWidth);
        try { ImGui.TextColored(Amber, label); }
        finally { ImGui.PopTextWrapPos(); }
        ImGui.SetCursorScreenPos(start);
        if(dismissId is null)
        {
            ImGui.Dummy(size);
            return false;
        }
        var dismiss=ImGui.InvisibleButton("##dismiss-notice-"+dismissId,size);
        if(ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ShowTooltip("Dismiss notice");
        }
        return dismiss;
    }

    private void DrawPlanBreakdown(int existing, int toConvert, AnimationCase[] blocked)
    {
        var scale = Scale;
        var top = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = 28 * scale;
        var size = new Vector2(width, 3 * height);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(top, top + size, Tint(.072f, .138f, .155f), 8 * scale);
        draw.AddRect(top, top + size, Tint(.23f, .44f, .40f), 8 * scale);

        if (blocked.Length > 0)
        {
            ImGui.SetCursorScreenPos(top + new Vector2(0, 2 * height));
            if (ImGui.InvisibleButton("Need a closer look##scan-details", new Vector2(width, height)))
                showPlanDetails = !showPlanDetails;
            if (ImGui.IsItemHovered() || ImGui.IsItemFocused())
                draw.AddRectFilled(top + new Vector2(scale, 2 * height), top + size - new Vector2(scale),
                    Tint(.12f, .22f, .21f), 8 * scale, ImDrawFlags.RoundCornersBottom);
        }

        DrawRow(0, "Existing Lalafell support", existing, FontAwesomeIcon.CheckCircle, Accent);
        DrawRow(1, "Conversion candidates", toConvert, FontAwesomeIcon.WandMagicSparkles, Accent);
        DrawRow(2, "Need a closer look", blocked.Length, FontAwesomeIcon.ExclamationCircle, Amber);
        if (blocked.Length > 0)
            DrawGlyph(showPlanDetails ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                top + new Vector2(width - 15 * scale, 2.5f * height), Muted);

        ImGui.SetCursorScreenPos(top);
        ImGui.Dummy(size);
        if (showPlanDetails && blocked.Length > 0) DrawPlanDetails(blocked);

        void DrawRow(int index, string label, int count, FontAwesomeIcon icon, Vector4 color)
        {
            var row = top + new Vector2(0, index * height);
            if (index > 0)
                draw.AddLine(row + new Vector2(9 * scale, 0), row + new Vector2(width - 9 * scale, 0), Tint(.19f, .31f, .31f));
            var centerY = row.Y + height / 2;
            DrawGlyph(icon, new Vector2(row.X + 16 * scale, centerY), count == 0 ? Muted : color);
            var origin = new Vector2(row.X + 33 * scale, centerY - ImGui.GetTextLineHeight() / 2);
            var labelText = FitSingleLine(label, width - (index == 0 ? 123 : 104) * scale);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(origin), ImGui.GetColorU32(ImGuiCol.Text), labelText);
            if (index == 0)
            {
                var info = new Vector2(origin.X + ImGui.CalcTextSize(labelText).X + 11 * scale, centerY);
                var hitbox = new Vector2(8 * scale);
                var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(info - hitbox, info + hitbox);
                DrawGlyph(FontAwesomeIcon.InfoCircle, info, hovered ? Accent : Muted);
                if (hovered) ShowTooltip("Lalafell mappings were found. Validation and an in-game test are still required.");
            }
            using var numberFont = fonts?.Action.Push();
            var number = count.ToString("N0");
            var numberSize = ImGui.CalcTextSize(number);
            var numberOrigin = new Vector2(row.X + width - 32 * scale - numberSize.X, centerY - numberSize.Y / 2);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(numberOrigin),
                count == 0 ? ImGui.GetColorU32(Muted) : ImGui.GetColorU32(ImGuiCol.Text), number);
        }
    }

    private void DrawPlanDetails(AnimationCase[] blocked)
    {
        using var font = fonts?.Small.Push();
        ImGui.Indent(9 * Scale);
        try
        {
            foreach (var reason in blocked.GroupBy(animation => animation.SafetyBlocked ? "SafetyList" : animation.BlockReason))
            {
                var explanation = reason.Key switch
                {
                    "SafetyList" => "they are blocked by the animation safety list",
                    "NoEligibleSource" => "no compatible source was found",
                    "NoReadablePap" => "the available animation files could not be read",
                    "ConflictingLalaTargets" => "there are conflicting Lalafell mappings",
                    _ => "no usable conversion source was found",
                };
                ImGui.TextWrapped($"{AnimationCount(reason.Count())} skipped because {explanation}.");
            }
        }
        finally { ImGui.Unindent(9 * Scale); }
    }

    private void DrawPlanRequirement(string label)
    {
        var scale = Scale;
        using var font = fonts?.Small.Push();
        var start = ImGui.GetCursorScreenPos();
        DrawGlyph(FontAwesomeIcon.InfoCircle, start + new Vector2(PlanIconInset * scale, ImGui.GetTextLineHeight() / 2), Amber);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + PlanTextInset * scale);
        ImGui.TextColored(Amber, label);
    }

    private bool DrawPlanPrimary(string label)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, 44 * Scale);
        var clicked = Primary(label, size, out var labelWidth, semibold: true);
        var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
        DrawGlyph(FontAwesomeIcon.ArrowRight, center + new Vector2(labelWidth / 2 + 16 * Scale, 0), Ink);
        return clicked;
    }

    private bool DrawCenteredLink(string label, FontAwesomeIcon icon, float? contentWidth = null)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var text = ImGui.CalcTextSize(label);
        float iconWidth;
        using ((fonts?.Icon is { Available: true } local ? local : pi.UiBuilder.IconFontHandle).Push())
            iconWidth = ImGui.CalcTextSize(icon.ToIconString()).X;
        var padding = 12 * scale;
        var textOffset = padding + iconWidth + 6 * scale;
        var size = new Vector2(textOffset + text.X + padding, 27 * scale);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ((contentWidth ?? ImGui.GetContentRegionAvail().X) - size.X) / 2);
        var start = ImGui.GetCursorScreenPos();
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, Vector4.Zero);
        bool clicked;
        try { clicked = ImGui.Button(label, size); }
        finally { ImGui.PopStyleColor(4); }
        var color = ImGui.IsItemHovered() || ImGui.IsItemFocused() ? Accent : Muted;
        DrawGlyph(icon, start + new Vector2(padding + iconWidth / 2, size.Y / 2), color);
        var origin = SnapToPixel(start + new Vector2(textOffset, (size.Y - text.Y) / 2));
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin, ImGui.GetColorU32(color), label);
        return clicked;
    }
}
