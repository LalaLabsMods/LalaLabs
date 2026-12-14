using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record ReviewEmoteKey(uint? Id, string Name, string Command, string? UnidentifiedTarget);
    private sealed record ReviewSummary(Review Review, (ReviewEmoteKey Emote, ReviewTest[] Tests)[] Groups,
        int Tested, int Testable, int NeedsPlayback, bool Failed);
    private ReviewSummary? reviewSummary;
    private readonly Dictionary<ReviewTest, bool> disableAvailability = new(ReferenceEqualityComparer.Instance);
    private bool reviewCanRestore;

    private readonly HashSet<ReviewEmoteKey> openReviewDetails = [];
    private ReviewTest? activeReviewTest;
    private bool reviewConnectedLipSyncTest;
    private string? reviewPlaybackNote;
    private bool reviewManualTest;
    private const string UnattachedAnimationNotice = "This animation is not attached to an emote and must be triggered manually.\nIt may be that this is a fashion accessory animation";
    private static bool NeedsUnattachedAnimationNotice(EmoteDisplay emote) => emote.Emote is null
        && string.IsNullOrEmpty(emote.Command) && emote.ManualTestHint is null
        && emote.GroundSitPose is null && emote.StandingPose is null && emote.Furniture is null;
    private string reviewSearch = "";
    private string? reviewSearchMod;
    private bool showUnavailableReviewAnimations;
    private readonly HashSet<string> dismissedReviewNotices = new(StringComparer.Ordinal);
    private ReviewSummary? filteredReviewSource;
    private string filteredReviewQuery = "";
    private int filteredReviewRevision = -1;
    private readonly HashSet<ReviewStatusFilter> reviewStatusFilters = new(ReviewFilters.AllStatuses);
    private readonly HashSet<ReviewTypeFilter> reviewTypeFilters = new(ReviewFilters.AllTypes);
    private readonly HashSet<string> reviewEmoteFilters = new(StringComparer.Ordinal);
    private int reviewFilterRevision;
    private string reviewEmoteSearch = "";
    private (ReviewEmoteKey Emote, ReviewTest[] Tests)[] filteredReviewGroups = [];

    private (ReviewEmoteKey Emote, ReviewTest[] Tests)[] FilterReview(ReviewSummary summary)
    {
        var query = reviewSearch.Trim();
        if (query.Length == 0 && ReviewFilterCount == 0) return summary.Groups;
        if (ReferenceEquals(filteredReviewSource, summary) && filteredReviewQuery == query
            && filteredReviewRevision == reviewFilterRevision) return filteredReviewGroups;
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        filteredReviewGroups = summary.Groups.Select(group => (group.Emote, Tests: group.Tests.Where(test =>
        {
            var searchable = $"{group.Emote.Name} {group.Emote.Command} {test.Option.Label} {modBatch?.Owner(test.Option)?.Mod.Name}";
            var chosen = SelectReviewGender(modBatch?.Owner(test.Option)?.Review ?? summary.Review, test, group.Emote.Name);
            return terms.All(term => searchable.Contains(term, StringComparison.OrdinalIgnoreCase))
                && ReviewFilters.Matches(chosen, reviewStatusFilters, reviewTypeFilters)
                && (reviewEmoteFilters.Count == 0 || reviewEmoteFilters.Contains(ReviewEmoteFilterKey(group.Emote)));
        }).ToArray())).Where(group => group.Tests.Length > 0).ToArray();
        filteredReviewSource = summary;
        filteredReviewQuery = query;
        filteredReviewRevision = reviewFilterRevision;
        return filteredReviewGroups;
    }

    private void DrawReviewNotice(string id,string text)
    {
        if(dismissedReviewNotices.Contains(id)) return;
        if(DrawWarningBar(text,id)) dismissedReviewNotices.Add(id);
        PadPlan(6);
    }

    private float DrawReviewSearch(ReviewSummary? summary)
    {
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var height = 36 * scale;
        var clearVisible = !string.IsNullOrWhiteSpace(reviewSearch);
        var clearSize = new Vector2(28, 36) * scale;
        var inputWidth = ImGui.GetContentRegionAvail().X - 42 * scale - (clearVisible ? clearSize.X + 6 * scale : 0);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(34 * scale, MathF.Max(0, (height - ImGui.GetFontSize()) / 2)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ThemeColor(.078f, .137f, .157f));
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, BrowserIcon);
        ImGui.PushStyleColor(ImGuiCol.Border, ThemeColor(.22f, .34f, .37f));
        try
        {
            ImGui.SetNextItemWidth(Math.Max(1, inputWidth));
            ImGui.InputTextWithHint("##review-search", "Filter emotes and options", ref reviewSearch, 512);
        }
        finally { ImGui.PopStyleColor(3); ImGui.PopStyleVar(3); }
        DrawGlyph(FontAwesomeIcon.Search, start + new Vector2(17 * scale, height / 2), BrowserIcon);
        if (clearVisible)
        {
            ImGui.SameLine(0, 6 * scale);
            var button = ImGui.GetCursorScreenPos();
            if (DrawReviewButton("##clear-review-search", clearSize)) reviewSearch = "";
            if (ImGui.IsItemHovered()) ShowTooltip("Clear filter");
            DrawGlyph(FontAwesomeIcon.Times, button + clearSize / 2, Accent);
        }
        ImGui.SameLine(0, 6 * scale);
        var filterAt = ImGui.GetCursorScreenPos();
        var filterSize = new Vector2(36 * scale);
        if (DrawReviewButton("##review-filters", filterSize, ReviewFilterCount > 0)) reviewFiltersOpen = true;
        var contentBottom = ImGui.GetItemRectMax().Y;
        if (ImGui.IsItemHovered()) ShowTooltip(ReviewFilterCount == 0 ? "Filter animations" : $"Filter animations · {ReviewFilterCount} active");
        DrawGlyph(FontAwesomeIcon.Filter, filterAt + filterSize / 2, Accent);
        if (ReviewFilterCount > 0)
        {
            var draw = ImGui.GetWindowDrawList();
            var badge = filterAt + new Vector2(27, 9) * scale;
            draw.AddCircleFilled(badge, 8 * scale, ImGui.GetColorU32(Accent));
            using var small = fonts?.Small.Push();
            var number = ReviewFilterCount > 9 ? "9+" : ReviewFilterCount.ToString();
            draw.AddText(badge - ImGui.CalcTextSize(number) / 2, ImGui.GetColorU32(ThemeColor(.04f,.09f,.11f)), number);
        }
        if (summary is not null && (ReviewFilterCount > 0 || !string.IsNullOrWhiteSpace(reviewSearch)))
        {
            using var small = fonts?.Small.Push();
            ImGui.TextColored(Muted, $"Showing {FilterReview(summary).Sum(g => g.Tests.Length)} of {summary.Groups.Sum(g => g.Tests.Length)} animations");
            contentBottom = ImGui.GetItemRectMax().Y;
        }
        return contentBottom;
    }

    private ReviewSummary SummarizeReview(Review current)
    {
        if (reviewSummary is { } cached && ReferenceEquals(cached.Review, current)) return cached;
        disableAvailability.Clear();
        var groups = current.GroupTests(animation =>
        {
            var emote = Label(animation);
            var target = emote.Emote is null && emote.Command.Length == 0
                ? ModScanner.LalaKey(animation.TargetKeys.FirstOrDefault() ?? animation.Destination) : null;
            return new ReviewEmoteKey(emote.Emote?.RowId, emote.Name, emote.Command, target);
        }).ToArray();
        var tests = groups.SelectMany(group => group.Tests).ToArray();
        var tested = tests.Count(test => test.CompletionTested);
        var testable = tests.Count(test => test.CanTest || test.CompletionTested);
        var needsPlayback = tests.Count(test => !test.CompletionTested && test.Animations.Any(animation => animation.Awaiting
            && animation.PapTrials?.Any(trial => trial.Inspection == "ManualPlaybackCheck") == true));
        return reviewSummary = new(current, groups, tested, testable, needsPlayback, tests.Any(test => test.CompletionFailed));
    }

    private void DrawReview(bool canRestore)
    {
        reviewCanRestore = canRestore;
        var current = restorePending ? null : review;
        var summary = modBatch is not null ? SummarizeBatch() : current is null ? null : SummarizeReview(current);
        PrepareReviewSnapshot(summary);
        var searchMod = modBatch is not null ? "batch" : selected?.Directory;
        if (reviewSearchMod != searchMod)
        {
            reviewSearchMod = searchMod;
            reviewSearch = "";
            ClearReviewFilters();
            reviewFiltersOpen = false;
            showUnavailableReviewAnimations = false;
            dismissedReviewNotices.Clear();
            filteredReviewSource = null;
        }
        var groups = summary?.Groups ?? [];
        var tested = summary?.Tested ?? 0;
        var testable = summary?.Testable ?? 0;
        var needsReview = reloadPending || testable == 0 || summary?.Failed == true;

        var scale = Scale;
        var actionHeight = (canRestore ? 86 : 58) * scale;
        var content = BeginPageScroll("playback-results", MathF.Max(1, ImGui.GetContentRegionAvail().Y - actionHeight),
            flags: PromptOpen ? ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None);
        try
        {
            if (content)
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5 * scale);
                DrawMascot(needsReview ? MascotExpression.NeedsReview : MascotExpression.ReadyToTest, .67f);
                Heading(modBatch is not null ? "Editing multiple mods" : "Ready to test");
                if (modBatch is not null) Center($"{modBatch.Items.Count} mods · {AnimationCount(modBatch.Items.Sum(item => item.Review.Rows.Count()))}", Muted);
                else if (selected is { } mod) CenterModName(mod.Name, mod);
                Center(testable == 0 ? "No animations ready to test" : $"{tested} of {testable} tested", testable == 0 ? Muted : Accent);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 9 * scale);
                if(modBatch is null && current is { SafetyBlockedCount: >0 })
                    DrawReviewNotice("safety",SafetyNoticeText(current.SafetyBlockedCount));
                else if(modBatch is not null)
                    foreach(var item in modBatch.Items.Where(i=>i.Review.SafetyBlockedCount>0))
                    {
                        var id="safety:"+item.Mod.Directory;
                        if(dismissedReviewNotices.Contains(id)) continue;
                        using(fonts?.Small.Push()) ImGui.TextWrapped(item.Mod.Name);
                        DrawReviewNotice(id,SafetyNoticeText(item.Review.SafetyBlockedCount));
                    }
                if (summary is { NeedsPlayback: > 0 })
                {
                    var count = summary.NeedsPlayback;
                    DrawReviewNotice("playback",$"{AnimationCount(count)} {(count == 1 ? "needs" : "need")} an in-game playback check.");
                }
                if (ReviewHasLockedEmotes())
                {
                    DrawReviewNotice("bypass","Some emotes require a bypass plugin to test. Check that the bypass worked before marking a test as failed.");
                }

                if (reloadPending && !restorePending)
                {
                    ImGui.BeginDisabled(PenumbraStatus != Readiness.Ready);
                    try { if (ImGui.Button("Retry Penumbra reload")) Run(() => Reload(selected!)); }
                    finally { ImGui.EndDisabled(); }
                }

                if (modBatch is not null)
                {
                    DrawReviewNotice("batch-vfx-unavailable","VFX Editing is not available when converting multiple mods");
                    DrawBatchErrors();
                    DrawBatchRestores();
                }
                if (current is not null)
                {
                    if (modBatch is null && Relations(current).HasVfx)
                    {
                        DrawVfxAdjustment(current);
                        if (screen != Screen.Review) return;
                    }
                    if (modBatch is null && SummonConversion.HasDetected(current))
                    {
                        DrawSummonAdjustment(current);
                        if (screen != Screen.Review) return;
                    }
                    // Keep this toolbar in normal flow until it reaches the top
                    // of the scroll child, then pin it there. Clip list items
                    // below it so covered controls cannot receive mouse input.
                    var searchOrigin = ImGui.GetCursorScreenPos();
                    var pinned = searchOrigin.Y < ImGui.GetWindowPos().Y + 10 * scale;
                    var searchTop = pinned ? ImGui.GetWindowPos().Y + 10 * scale : searchOrigin.Y;
                    ImGui.SetCursorScreenPos(new Vector2(searchOrigin.X, searchTop));
                    if (pinned)
                    {
                        var toolbarHeight = (60 + ((ReviewFilterCount > 0 || !string.IsNullOrWhiteSpace(reviewSearch)) ? 24 : 0)) * scale;
                        // The scroll child starts on the header's one-pixel
                        // divider. Keep the pinned background below that stroke.
                        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(searchOrigin.X, ImGui.GetWindowPos().Y + 1),
                            new Vector2(searchOrigin.X + ImGui.GetContentRegionAvail().X, ImGui.GetWindowPos().Y + toolbarHeight),
                            ImGui.GetColorU32(ImGuiCol.WindowBg));
                    }
                    var searchContentBottom = DrawReviewSearch(summary);
                    // Measure from the visible controls, not the cursor: ImGui
                    // already adds ItemSpacing after each item. Match the 8px
                    // spacer plus ItemSpacing used by the adjustment panels.
                    var searchBottom = searchContentBottom + (pinned ? 10 * scale : 8 * scale + ImGui.GetStyle().ItemSpacing.Y);
                    ImGui.SetCursorScreenPos(new Vector2(searchOrigin.X, searchOrigin.Y + searchBottom - searchTop));
                    ImGui.PushClipRect(new Vector2(searchOrigin.X, searchBottom), ImGui.GetWindowPos() + ImGui.GetWindowSize(), true);
                    try
                    {
                    var displayedGroups = summary is null ? groups : FilterReview(summary);
                    PrepareReviewLayout(displayedGroups);
                    var unavailable = unavailableReviewTests;
                    if (displayedGroups.Length == 0)
                        ImGui.TextColored(Muted, "No matching emotes or options.");
                    foreach (var (emote, options) in actionableReviewGroups)
                    {
                        if(duplicateScrollTarget is {} target && options.Any(t=>t.Option.Id==target.Option && t.Versions.Any(a=>a.Id==target.Animation)
                            && string.Equals((modBatch?.Owner(t.Option)?.Review??current).Session.Directory,target.Directory,StringComparison.OrdinalIgnoreCase)))
                        {
                            openReviewDetails.Add(emote);
                            reviewCardHeights.Clear();reviewRowHeights.Clear();
                        }
                        if (SkipMeasuredReviewItem(reviewCardHeights, emote)) continue;
                        var cardTop = ImGui.GetCursorScreenPos().Y;
                        var first = options[0];
                        ImGui.PushID($"{modBatch?.Owner(first.Option)?.Mod.Directory}/{first.Option.Id}/{first.Animations[0].Id}");
                        try { DrawReviewCard(current, Label(first.Animations[0]), emote, options); }
                        finally { ImGui.PopID(); }
                        reviewCardHeights[emote] = ImGui.GetCursorScreenPos().Y - cardTop;
                        if (screen != Screen.Review) break;
                    }
                    if (screen == Screen.Review && unavailable.Length > 0)
                    {
                        PadPlan(8);
                        var count = unavailable.Length;
                        var text = $"{count} {(count == 1 ? "animation couldn’t" : "animations couldn’t")} be prepared";
                        var position = ImGui.GetCursorScreenPos();
                        if (DrawReviewButton("##unavailable-animations", new Vector2(-1, 30 * scale)))
                            showUnavailableReviewAnimations = !showUnavailableReviewAnimations;
                        DrawGlyph(showUnavailableReviewAnimations ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                            position + new Vector2(13, 15) * scale, Muted);
                        using (fonts?.Small.Push())
                            ImGui.GetWindowDrawList().AddText(position + new Vector2(27 * scale, (30 * scale - ImGui.GetTextLineHeight()) / 2),
                                ImGui.GetColorU32(Muted), FitSingleLine(text, ImGui.GetContentRegionAvail().X - 34 * scale));
                        if (modBatch is null && DrawReviewButton("Report preparation issue", new Vector2(-1, 30 * scale)))
                        {
                            OpenDiagnostics(selected, current);
                            helpOpen = true;
                            settingsOpen = false;
                        }
                        if (showUnavailableReviewAnimations)
                        {
                            PadPlan(6);
                            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
                            try
                            {
                                foreach (var (emote, test) in unavailable)
                                {
                                    if (SkipMeasuredReviewItem(reviewRowHeights, test)) continue;
                                    var unavailableTop = ImGui.GetCursorScreenPos().Y;
                                    var owner = modBatch?.Owner(test.Option)?.Mod.Name;
                                    ImGui.TextWrapped($"{emote.Name} · {ReviewOptionLabel(test.Option.Label).Name}{(owner is null ? "" : $" · {owner}")}");
                                    using var font = fonts?.Small.Push();
                                    var reasons = test.Versions.Select(animation => animation.BlockReason is { Length: > 0 } reason
                                            ? $"{animation.Status} ({reason})" : animation.Status)
                                        .Where(reason => !string.IsNullOrWhiteSpace(reason)).Distinct();
                                    ImGui.TextColored(Muted, string.Join("\n", reasons));
                                    if (modBatch is not null)
                                    {
                                        ImGui.PushID($"preparation-report-{test.Option.Id}-{test.Animations[0].Id}");
                                        try
                                        {
                                            if (DrawReviewButton("Report preparation issue", new Vector2(-1, 30 * scale)))
                                            {
                                                ActivateBatchOption(test.Option);
                                                OpenDiagnostics(selected, review);
                                                helpOpen = true;
                                                settingsOpen = false;
                                            }
                                        }
                                        finally { ImGui.PopID(); }
                                    }
                                    PadPlan(7);
                                    reviewRowHeights[test] = ImGui.GetCursorScreenPos().Y - unavailableTop;
                                }
                            }
                            finally { ImGui.PopTextWrapPos(); }
                        }
                    }
                    }
                    finally { ImGui.PopClipRect(); }
                }
            }
        }
        finally
        {
            EndPageScroll();
        }

        if (screen != Screen.Review) return;
        var done = Primary("Done", new Vector2(-1, 44 * scale), out var doneLabelWidth, semibold: true);
        if (testable > 0 && tested == testable)
        {
            var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            DrawGlyph(FontAwesomeIcon.Check, center + new Vector2(doneLabelWidth / 2 + 12 * scale, 0), new(.08f, .43f, .25f, 1));
        }
        if (done) { Run(ReturnToMods); return; }
        if (!canRestore)
        {
            if (modBatch is null && selected is { } noBackupMod && current is not null
                && ExpressStore.AlreadyConverted(current) && !backups.HasBackup(noBackupMod))
            {
                ImGui.BeginDisabled();
                DrawCenteredLink("Restore Original Mod", FontAwesomeIcon.UndoAlt);
                var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                ImGui.EndDisabled();
                if (hovered) ShowTooltip("The original backup was cleared. The original mod files can no longer be restored.");
            }
            return;
        }
        ImGui.BeginDisabled(testing is not null || PenumbraStatus != Readiness.Ready);
        try
        {
            if (DrawCenteredLink("Restore Original Mod", FontAwesomeIcon.UndoAlt))
            {
                restorePromptOpen = true;
            }
        }
        finally { ImGui.EndDisabled(); }
    }

    private void DrawReviewCard(Review current, EmoteDisplay emote, ReviewEmoteKey key,
        ReviewTest[] options)
    {
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var gutter = 12 * scale;
        var locked = emote.Emote is not null && !playback.IsUnlocked(emote);
        var facts = reviewCardFacts[key];
        var hasVfx = facts.Vfx;
        // Card background, row hover fills, then text and controls.
        draw.ChannelsSplit(3);
        try
        {
            draw.ChannelsSetCurrent(2);
            ImGui.SetCursorScreenPos(start + new Vector2(gutter, 10 * scale));
            DrawIcon(emote, 32 * scale);
            using (fonts?.Action.Push())
            {
                var name = FitSingleLine(emote.Name, width - ((locked ? 112 : 88) + (hasVfx ? 24 : 0)) * scale);
                var text = SnapToPixel(start + new Vector2(53 * scale, 26 * scale - ImGui.GetTextLineHeight() / 2));
                draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), text, ImGui.GetColorU32(ImGuiCol.Text), name);
            }

            if (hasVfx)
            {
                var center = start + new Vector2(width - (locked ? 80 : 53) * scale, 26 * scale);
                DrawGlyph(FontAwesomeIcon.Magic, center, Accent);
                var hitbox = new Vector2(10 * scale);
                if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(center - hitbox, center + hitbox))
                    ShowTooltip("This emote has detected VFX.");
            }

            if (locked)
            {
                var lockCenter = start + new Vector2(width - 53 * scale, 26 * scale);
                DrawGlyph(FontAwesomeIcon.Lock, lockCenter, Muted);
                var hitbox = new Vector2(10 * scale);
                if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(lockCenter - hitbox, lockCenter + hitbox))
                    ShowTooltip("Emote locked. Try testing with a bypass plugin.");
            }

            ImGui.SetCursorScreenPos(start + new Vector2(width - 36 * scale, 13 * scale));
            var expanded = openReviewDetails.Contains(key);
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            bool toggle;
            try { toggle = ImGui.Button("##emote-details", new Vector2(24, 26) * scale); }
            finally { ImGui.PopStyleColor(); }
            if (toggle)
            {
                if (expanded) openReviewDetails.Remove(key);
                else openReviewDetails.Add(key);
                expanded = !expanded;
                reviewLayoutRevision++;
            }
            if (ImGui.IsItemHovered()) ShowTooltip(expanded ? "Hide emote details" : "Show emote details");
            DrawGlyph(expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                start + new Vector2(width - 24 * scale, 26 * scale), Muted);

            ImGui.SetCursorScreenPos(start + new Vector2(0, 48 * scale));
            if (expanded)
            {
                PadPlan(8);
                ImGui.Indent(gutter);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(1, width - gutter * 2));
                try
                {
                    using var font = fonts?.Small.Push();
                    ImGui.TextColored(Muted, emote.ManualTestHint ?? (emote.Command.Length > 0
                        ? $"Emote command: {emote.Command}" : "Play this animation manually in game."));
                    if (facts.Nofflebones) ImGui.TextColored(Amber, "Requires Nofflebones Skeleton");
                    if (facts.Ivcs) ImGui.TextColored(Amber, "Requires IVCS-compatible skeleton");
                }
                finally { ImGui.PopTextWrapPos(); ImGui.Unindent(gutter); }
                PadPlan(6);
            }

            foreach (var test in options)
            {
                if(duplicateScrollTarget is {} target && test.Option.Id==target.Option && test.Versions.Any(a=>a.Id==target.Animation)
                    && string.Equals((modBatch?.Owner(test.Option)?.Review??current).Session.Directory,target.Directory,StringComparison.OrdinalIgnoreCase))
                {
                    ImGui.SetScrollY(Math.Max(0,ImGui.GetScrollY()+ImGui.GetCursorScreenPos().Y-ImGui.GetWindowPos().Y-58*scale));
                    duplicateScrollTarget=null;
                }
                if (SkipMeasuredReviewItem(reviewRowHeights, test)) continue;
                var optionTop = ImGui.GetCursorScreenPos().Y;
                var owner = modBatch?.Owner(test.Option);
                ImGui.PushID($"{owner?.Mod.Directory}/{test.Option.Id}");
                try
                {
                    var ownerReview = owner?.Review ?? current;
                    var chosen = SelectReviewGender(ownerReview, test, emote.Name);
                    if (chosen.Animations.Length > 0)
                    {
                        var rowStart = ImGui.GetCursorScreenPos();
                        DrawReviewOption(ownerReview, chosen, emote, width, gutter, expanded);
                        var rowEnd = new Vector2(rowStart.X + width, ImGui.GetCursorScreenPos().Y);
                        if (!PromptOpen && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(rowStart, rowEnd))
                        {
                            draw.ChannelsSetCurrent(1);
                            draw.AddRectFilled(rowStart + new Vector2(3, 1) * scale,
                                rowEnd - new Vector2(3, 1) * scale, ImGui.GetColorU32(Accent with { W = .065f }), 5 * scale);
                            draw.ChannelsSetCurrent(2);
                        }
                    }
                }
                finally { ImGui.PopID(); }
                reviewRowHeights[test] = ImGui.GetCursorScreenPos().Y - optionTop;
                if (screen != Screen.Review) break;
            }

            var bottom = ImGui.GetCursorScreenPos().Y;
            draw.ChannelsSetCurrent(0);
            var end = new Vector2(start.X + width, bottom);
            draw.AddRectFilled(start, end, Tint(.072f, .138f, .155f), 9 * scale);
            draw.AddRect(start, end, Tint(.22f, .36f, .36f), 9 * scale);
            DrawReviewCardSurface(start, end, options);
        }
        finally { draw.ChannelsMerge(); }
        ImGui.Dummy(new Vector2(0, 8 * scale));
    }

    private void DrawReviewOption(Review current, ReviewTest test, EmoteDisplay emote, float width, float gutter, bool expanded)
    {
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var active = ReferenceEquals(test.Animations[0], activeReviewTest?.Animations[0]);
        var disabledLala = LalafellToggle.IsDisabled(test);
        var (name, group) = ReviewOptionLabel(test.Option.Label);
        var condition = current.Conditions.Describe(test.Option);
        var facial = test.Animations.All(FacialConversion.IsFace);
        var lipSync = test.Animations.Any(animation => animation.IsLipSync);
        var lipSyncAdjustments = test.LipSyncAdjustments;
        var lipSyncPrepared = test.LipSyncPrepared;
        var needsLipSyncMode = lipSync && !lipSyncPrepared;
        var pendingLipChanges = lipSync && LipChangesPending(current, test);
        var face = test.Animations.FirstOrDefault(animation => animation.FaceAdjustmentCount > 0) ?? test.Animations.First();
        var vanillaIds = ExpressionConversion.StandaloneFaces(test).Select(animation => animation.Id).ToArray();
        var status = lipSync ? !lipSyncPrepared ? test.CanTest ? "Lip sync · Existing support" : "Lip sync · Choose a mode to convert"
                : lipSyncAdjustments.All(animation => animation.LipSyncFullFace) ? "Lip sync · Full Face"
                : lipSyncAdjustments.All(animation => !animation.LipSyncFullFace) ? "Lip sync · Mouth Only" : "Lip sync · Mixed adjustments"
            : facial && test.PlaybackAnimations.Length>0 && test.PlaybackAnimations.All(animation=>animation.FaceUsesVanilla)
                ? face.AttachedExpressionName is {} vanillaName ? $"Using vanilla · {vanillaName}" : "Using vanilla"
            : facial && face.FaceAdjustmentCount > 0 ? $"Adjustment method {face.FaceAdjustment + 1} of {face.FaceAdjustmentCount}"
            : test switch
        {
            { IsTested: true, Failed: true } => "Failed",
            { IsTested: true } => "Worked",
            { CanTest: false } => "Skipped",
            _ => condition ?? group,
        };
        var statusColor = test.IsTested ? test.Failed ? Amber : Accent : condition is not null && test.CanTest ? Amber : Muted;
        if (lipSync && lipSyncPrepared && lipSyncAdjustments.All(a => a.LipSyncConversionType == 2)) status += " · Natural";
        if (lipSync && lipSyncPrepared && lipSyncAdjustments.All(a => a.LipSyncResumeAfterChat)) status += " · Chat recovery";
        if ((!facial || lipSync && lipSyncAdjustments.All(animation => !animation.LipSyncFullFace))
            && test.PlaybackAnimations.FirstOrDefault(animation => animation.AttachedExpressionName is not null)?.AttachedExpressionName is { } expressionName)
            status = lipSync ? $"Mouth Only · {expressionName}" : $"Expression · {expressionName}";
        var retryIds = test.RetryIds;
        if(facial && !lipSync && test.IsTested && test.Failed) status="Failed";
        if (RetryResolution.Required(test))
        {
            DrawRetryResolution(test, emote, name, start, width, gutter);
            return;
        }
        if (disabledLala) { status = "Disabled for Lalafell"; statusColor = Muted; }
        var retry = test.OfferRetry;
        var skipped = test.RequiresConversionRestart;
        var attemptHint = retry && !active && !disabledLala && !skipped
            ? $"Test attempt {test.DisplayAttempt} - Press try again to attempt next fix"
            : !active && !disabledLala && !skipped && test.CanTest && !test.IsTested && !needsLipSyncMode
                && test.PlaybackAnimations.Any(a=>(a.ReviewTestAttempt is not null || a.Attempt>1) && !a.AlternativesExhausted)
                ? $"Test attempt {test.DisplayAttempt} - Press test to begin"
                : null;
        var connectedHint = active && lipSync && reviewConnectedLipSyncTest ? ConnectedLipSyncPlayback.Hint : null;
        if (lipSync) attemptHint = null;
        var linkedNotice = GenderLinked(test) ? LinkedMembers(test).Select(a => a.LinkedGenderNotice).FirstOrDefault(n => n is not null) : null;
        if (linkedNotice is not null) attemptHint = attemptHint is null ? linkedNotice : attemptHint + "\n" + linkedNotice;
        var showTestButton = active || test.CanTest || disabledLala || skipped || lipSync;
        var lipSyncExpression = test.LipSyncExpressionAvailable;
        var fullFaceExpression = lipSyncExpression && test.PlaybackAnimations.Any(animation => animation.LipSyncFullFace);
        var showExpressionButton = showTestButton && test.PlaybackAnimations.Length > 0
            && (lipSyncExpression || facial && !lipSync && ExpressionConversion.StandaloneFaces(test).Length>0
            || test.PlaybackAnimations.All(ExpressionConversion.IsBody)
            && !Relations(current).HasLinkedLipSync(test));
        if (!disableAvailability.TryGetValue(test, out var canDisable))
            disableAvailability[test] = canDisable = Relations(current).CanDisable(test);
        var ownerMod = modBatch?.Owner(test.Option)?.Mod;
        var canToggleLala = disabledLala ? ownerMod is not null ? backups.HasBackup(ownerMod) : reviewCanRestore : canDisable;
        var showOptionsButton = disabledLala || test.PlaybackAnimations.Length > 0 || canDisable
            || test.Animations.Length > 0;
        var buttonWidth = (active ? 68 : retry ? 82 : skipped ? 70 : 58) * scale;
        var labelWidth = width - 2 * gutter - 36 * scale - (showTestButton ? buttonWidth + 10 * scale : 0)
            - (showOptionsButton ? 36 * scale : 0);
        var draw = ImGui.GetWindowDrawList();
        draw.AddLine(start + new Vector2(gutter, 0), start + new Vector2(width - gutter, 0), Tint(.19f, .31f, .31f));
        var controlsHeight = ((status.Length > 0 ? 48 : 44) + (ownerMod is not null ? 17 : 0)) * scale;
        var hintHeight=0f;
        if(attemptHint is not null)
            using(fonts?.Small.Push()) hintHeight=ImGui.CalcTextSize(attemptHint,false,Math.Max(1,width-2*gutter)).Y+4*scale;
        var attemptHeight = hintHeight;
        if (connectedHint is not null)
            using (fonts?.Small.Push()) hintHeight += ImGui.CalcTextSize(connectedHint, false, Math.Max(1, width-2*gutter)).Y+4*scale;
        var rowHeight = controlsHeight+hintHeight;
        var controlAlignmentHeight=attemptHint is not null && ownerMod is not null ? controlsHeight-17*scale : controlsHeight;
        // The batch owner is drawn below this heading, even when status is empty.
        // Do not centre the heading across the space reserved for that owner/hints.
        var headingPos = start + new Vector2(gutter, status.Length > 0 || ownerMod is not null || hintHeight > 0
            ? 9 * scale : (controlsHeight - ImGui.GetTextLineHeight()) / 2);
        var label = FitSingleLine(name, labelWidth);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(headingPos), disabledLala ? ImGui.GetColorU32(Muted) : ImGui.GetColorU32(ImGuiCol.Text), label);
        if (status.Length > 0)
        {
            using var font = fonts?.Small.Push();
            var subtitle = FitSingleLine(status, labelWidth);
            var subtitlePos = SnapToPixel(headingPos + new Vector2(0, 17 * scale));
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), subtitlePos, ImGui.GetColorU32(statusColor), subtitle);
            if (subtitle != status && ImGui.IsWindowHovered()
                && ImGui.IsMouseHoveringRect(subtitlePos, subtitlePos + new Vector2(labelWidth, ImGui.GetTextLineHeight())))
                ShowTooltip(status);
        }
        if (label != name && ImGui.IsWindowHovered()
            && ImGui.IsMouseHoveringRect(headingPos, headingPos + new Vector2(labelWidth, ImGui.GetTextLineHeight())))
            ShowTooltip(name);
        if(attemptHint is not null)
        {
            using var font=fonts?.Small.Push();
            draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(headingPos+new Vector2(0,34*scale)),
                ImGui.GetColorU32(Amber),attemptHint,Math.Max(1,width-2*gutter));
        }
        if (connectedHint is not null)
        {
            using var font = fonts?.Small.Push();
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(headingPos+new Vector2(0,34*scale+attemptHeight)),
                ImGui.GetColorU32(Vector4.One), connectedHint, Math.Max(1,width-2*gutter));
        }
        if (ownerMod is not null)
        {
            using var font = fonts?.Small.Push();
            var modPosition = headingPos + new Vector2(0, 34 * scale+hintHeight);
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(modPosition), ImGui.GetColorU32(Muted), FitSingleLine(ownerMod.Name, labelWidth));
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(headingPos, modPosition + new Vector2(labelWidth, ImGui.GetTextLineHeight())))
                ShowTooltip(ownerMod.Name);
        }

        var genderButton = start + new Vector2(width - gutter - 28 * scale
            - (showTestButton ? buttonWidth + 8 * scale : 0) - (showOptionsButton ? 36 * scale : 0),
            (controlAlignmentHeight - 28 * scale) / 2);
        DrawReviewGender(current, test, emote.Name, genderButton);

        if (showOptionsButton)
            {
                var button = start + new Vector2(width - gutter - 28 * scale - (showTestButton ? buttonWidth + 8 * scale : 0),
                    (controlAlignmentHeight - 28 * scale) / 2);
                ImGui.SetCursorScreenPos(button);
                ImGui.BeginDisabled(testing is not null || reloadPending || PenumbraStatus != Readiness.Ready);
                try
                {
                    if (DrawReviewButton("##animation-options", new Vector2(28 * scale)))
                    {
                        ActivateBatchOption(test.Option);
                        animationMenu = new(test, emote, button, showExpressionButton && !fullFaceExpression && !disabledLala,
                            disabledLala ? "Restore for Lalafell before adjusting the expression."
                                : fullFaceExpression ? "Expression replacement supports mouth only mode"
                                : "Expression adjustment is unavailable for this option. Use the linked lip-sync option if present.",
                            test.PlaybackAnimations.Length > 0 && !disabledLala, canToggleLala);
                    }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Animation tools");
                    DrawGlyph(FontAwesomeIcon.SlidersH, button + new Vector2(14 * scale), Accent);
                }
                finally { ImGui.EndDisabled(); }
            }
        if (showTestButton)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(width - gutter - buttonWidth, (controlAlignmentHeight - 28 * scale) / 2));
            ImGui.BeginDisabled(disabledLala || needsLipSyncMode || pendingLipChanges || testing is not null || reloadPending || PenumbraStatus != Readiness.Ready);
            try
            {
                if (DrawReviewButton(skipped ? "Re-Test" : active ? "Re-test" : retry ? "Try again" : "Test", new Vector2(buttonWidth, 28 * scale)))
                {
                    if (!active && retry) Run(() => Retry(test.Option, retryIds));
                    else if (test.RequiresConversionRestart) Run(() => RestartReviewAnimation(test));
                    else Run(() => StartReviewTest(current, test, emote));
                }
                if ((needsLipSyncMode || pendingLipChanges) && !disabledLala && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ShowTooltip(pendingLipChanges ? "Apply your changes before testing." : "Choose lip-sync settings and press Apply changes before testing.");
                else if (!active && retry && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ShowTooltip("Request an alternative\nconversion attempt");
            }
            finally { ImGui.EndDisabled(); }
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, rowHeight));
        DrawBoneFilterIndicator(test, emote, width, gutter);
        if (lipSync && !disabledLala)
        {
            ImGui.Indent(gutter);
            if (active && playback.PositionView.Visible)
            {
                // Keep the playback rail just below the connected-animation hint,
                // clear of both the text above and the settings header below.
                DrawPlaybackPosition(ImGui.GetCursorScreenPos() + new Vector2(0, 9 * scale), width - gutter * 2);
                ImGui.Dummy(new Vector2(0, 8 * scale));
            }
            DrawLipSyncSettings(current, test, width - gutter * 2);
            ImGui.Unindent(gutter);
            ImGui.Dummy(new Vector2(0, 6 * scale));
        }
        if (!disabledLala && facial && !lipSync && (test.IsTested || active && reviewPlaybackNote is not null || !test.CanTest
            || test.Animations.Any(a=>a.FaceUsesVanilla)))
        {
            ImGui.Indent(gutter);
            ImGui.BeginDisabled(testing is not null || reloadPending || PenumbraStatus != Readiness.Ready);
            try
            {
                if (vanillaIds.Length > 0)
                {
                    if (DrawReviewButton("Use vanilla expression", new Vector2(160, 26) * scale))
                    {
                        OpenExpressionPicker(test,emote);
                        return;
                    }
                    if (ImGui.IsItemHovered()) ShowTooltip("Choose a vanilla Lalafell expression for this facial animation.");
                }
            }
            finally
            {
                ImGui.EndDisabled();
                ImGui.Unindent(gutter);
            }
            ImGui.Dummy(new Vector2(0, 6 * scale));
        }
        if (ReferenceEquals(test.Animations[0], activeReviewTest?.Animations[0]))
        {
            if (!lipSync) DrawActiveReviewTest(test, emote, gutter);
        }
        else if (expanded && !disabledLala)
        {
            ImGui.Indent(gutter);
            try
            {
                if (condition is not null && condition != status) ImGui.TextWrapped(condition);
                foreach (var detail in test.Animations.Where(animation => !animation.Awaiting).Select(animation => animation.Status).Distinct())
                    ImGui.TextWrapped(detail);
            }
            finally { ImGui.Unindent(gutter); }
        }
    }

    private static (string Name, string Group) ReviewOptionLabel(string label)
    {
        var split = label.IndexOf(" / ", StringComparison.Ordinal);
        if (split < 0) return (label.Length == 0 ? "Default" : label, "");
        var group = label[..split];
        var option = label[(split + 3)..];
        if (group == "Default" && option == "Always active") return (group, option);
        return (option, group.Equals(option, StringComparison.CurrentCultureIgnoreCase) ? "" : group);
    }

    private void StartReviewTest(Review current, ReviewTest test, EmoteDisplay emote, bool exactFiles = false, bool recordingRestart = false, LalafellGender? readyGender = null)
    {
        if (LipChangesPending(current, test))
            throw new UserNoticeException("Apply your lip-sync changes before testing.");
        ActivateBatchOption(test.Option);
        var mod = selected!;
        RequirePenumbraReady(mod);
        var testGender=readyGender??playback.AvailableTestGender;
        if(testGender is null)
        {
            StartStage("Waiting for your character to load…",.1f,playback.WaitForTestCharacter(OperationToken),gender=>
            {
                if(selected==mod&&ReferenceEquals(review,current))StartReviewTest(current,test,emote,exactFiles,recordingRestart,gender);
            },Screen.Review);
            return;
        }
        Playback.ValidateGender(test.PlaybackAnimations,testGender.Value);
        EndTest();
        var connected = test.PlaybackAnimations.Any(a => a.IsLipSync)
            ? ConnectedLipSyncPlayback.Select(current, test, testGender.Value) : null;
        if (connected is not null) emote = Label(connected.Animation);
        notice = "";
        notification = null;
        activeReviewTest = test;
        reviewConnectedLipSyncTest = connected is not null;
        reviewPlaybackNote = null;
        var animations = test.PlaybackAnimations;
        emote = Playback.PoseDisplay(emote,animations);
        reviewManualTest = !playback.CanPlayAutomatically(emote) || emote.Furniture is not null && !playbackSettings.SitDozeAnywhere;
        testToken = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        testToken.CancelAfter(TimeSpan.FromMinutes(5));
        var token = testToken.Token;
        var extraSettings = screen is Screen.Review or Screen.ManualLip && modBatch is null && expressQueue is null ? TestSettingEdits(mod) : null;
        testing = backgroundWork.Start(() => playback.Test(mod, current.Session, test.Option, animations, emote, reviewManualTest, playbackSettings.SitDozeAnywhere,
            () => RequirePenumbraReady(mod), token, exactFiles, connected, extraSettings, recordingRestart: recordingRestart));
        if (NeedsUnattachedAnimationNotice(emote)) Notify(UnattachedAnimationNotice, FontAwesomeIcon.InfoCircle);
    }

    private void DrawActiveReviewTest(ReviewTest test, EmoteDisplay emote, float gutter)
    {
        ImGui.Indent(gutter);
        try
        {
            DrawPlaybackPosition(ImGui.GetCursorScreenPos(), ImGui.GetContentRegionAvail().X - gutter);
            using var font = fonts?.Small.Push();
            DrawSkeletonNotes(test.PlaybackAnimations);
            var playbackNote = reviewPlaybackNote;
            if (playbackNote is { Length: > 0 } && (emote.GroundSitPose is not null || emote.StandingPose is not null || emote.Furniture is not null))
                ImGui.TextWrapped(playbackNote);
            else if (playbackNote is not null && reviewManualTest)
                ImGui.TextWrapped(NeedsUnattachedAnimationNotice(emote) ? UnattachedAnimationNotice : emote.ManualTestHint ?? (emote.Command.Length > 0
                    ? $"Play {emote.Command} in game." : "Play the emote or pose in game."));

            var scale = Scale;
            var width = ImGui.GetContentRegionAvail().X - gutter;
            var row = ImGui.GetCursorScreenPos();
            if (playbackNote is null) ImGui.TextColored(Muted, "Preparing test…");
            else ImGui.TextUnformatted("Did it play correctly?");
            if (playbackNote is not null && ImGui.IsItemHovered() && !reviewManualTest && emote.GroundSitPose is null && emote.StandingPose is null)
                ShowTooltip(playbackNote);

            const string endLabel = "End test";
            var endWidth = ImGui.CalcTextSize(endLabel).X + 4 * scale;
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(row + new Vector2(width - endWidth, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            bool end;
            try { end = ImGui.Button(endLabel, new Vector2(endWidth, ImGui.GetTextLineHeight())); }
            finally
            {
                ImGui.PopStyleColor(4);
                ImGui.PopStyleVar(2);
            }
            if (end) EndTestFromButton();
            if (playbackNote is null || end) return;

            var gap = 8 * scale;
            var size = new Vector2((width - gap) / 2, 34 * scale);
            var worked = DrawFeedbackButton("Worked", FontAwesomeIcon.Check, size, success: true);
            ImGui.SameLine(0, gap);
            var failed = DrawFeedbackButton("Didn’t work", FontAwesomeIcon.Times, size, success: false);
            ImGui.Dummy(new Vector2(0, 4 * scale));
            if (worked) Run(() => Feedback(test, AnimationFeedback.Worked));
            else if (failed) Run(() => Feedback(test, AnimationFeedback.Failed));
        }
        finally { ImGui.Unindent(gutter); }
    }

    private void EndTestFromButton()
    {
        var actor = penumbra.PreviewActor;
        EndTest();
        if (actor == 0) return;

        _ = framework.RunOnTick(() =>
        {
            if (!stopping) Cleanup(() => playback.Jump(actor));
        }, cancellationToken: lifetime.Token);
    }

    private bool DrawFeedbackButton(string label, FontAwesomeIcon icon, Vector2 size, bool success)
    {
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var hovering = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, start + size);
        var color = success ? Accent : hovering ? Amber : ThemeColor(.79f, .87f, .89f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * scale);
        ImGui.PushStyleColor(ImGuiCol.Text, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Border, success || hovering ? color : ThemeColor(.34f, .47f, .49f));
        ImGui.PushStyleColor(ImGuiCol.Button, ThemeColor(.086f, .16f, .17f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ThemeColor(.12f, .23f, .23f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ThemeColor(.15f, .28f, .28f));
        bool clicked;
        try { clicked = ImGui.Button(label, size); }
        finally
        {
            ImGui.PopStyleColor(5);
            ImGui.PopStyleVar(2);
        }

        var text = ImGui.CalcTextSize(label);
        var center = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
        var left = center.X - (text.X + 21 * scale) / 2;
        DrawGlyph(icon, new Vector2(left + 7 * scale, center.Y), color);
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(),
            SnapToPixel(new Vector2(left + 21 * scale, center.Y - text.Y / 2)), ImGui.GetColorU32(color), label);
        return clicked;
    }


}
