using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool ExpressHeading(string text, Action? back = null)
    {
        PadPlan(14);
        var start = ImGui.GetCursorScreenPos();
        var clicked = false;
        if (back is not null)
        {
            var backSize = new Vector2(22, 26) * Scale;
            ImGui.BeginDisabled(ExpressBusyCommand);
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            try { clicked = ImGui.Button("##back-express", backSize); }
            finally { ImGui.PopStyleColor(); ImGui.EndDisabled(); }
            DrawGlyph(FontAwesomeIcon.ChevronLeft, start + backSize / 2, ImGui.IsItemHovered() ? Accent : BrowserIcon);
            using var font = fonts?.Heading.Push();
            ImGui.SetCursorScreenPos(start + new Vector2(27 * Scale, (backSize.Y - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted(text);
            ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + Math.Max(backSize.Y, ImGui.GetTextLineHeight())));
        }
        else using (fonts?.Heading.Push()) ImGui.TextUnformatted(text);
        PadPlan(10);
        if (clicked) Run(back!);
        return clicked;
    }
    private bool ExpressFullButton(string text) => DrawReviewButton(text, new Vector2(ImGui.GetContentRegionAvail().X, 36 * Scale));
    private void ExpressBusy()
    {
        PadPlan(10);
        DrawExpressSpinner(ImGui.GetCursorScreenPos() + new Vector2(9, 9) * Scale);
        ImGui.Indent(25 * Scale);
        ImGui.TextWrapped(Volatile.Read(ref expressProgress) ?? "Saving changes…");
        ImGui.Unindent(25 * Scale);
        if (Volatile.Read(ref samplingProgress) is { Length: > 0 } sampling)
        {
            ImGui.TextColored(Muted, sampling);
            ImGui.ProgressBar(Math.Max(0, Volatile.Read(ref samplingFraction)), new Vector2(-1, 8 * Scale), "");
        }
        PadPlan(10);
        var cancelling = operationCancellation?.IsCancellationRequested == true;
        ImGui.BeginDisabled(cancelling);
        if (ExpressFullButton(cancelling ? "Cancelling…" : "Cancel"))
        {
            CancelOperation();
            expressScanToken?.Cancel();
        }
        ImGui.EndDisabled();
    }
    private void DrawExpressSetup()
    {
        if (ExpressHeading("Express Convert", ReturnToMods)) return;
        if (ExpressBusyCommand) { ExpressBusy(); return; }
        ImGui.TextWrapped("Test and repair your emote mods, one animation at a time.");
        PadPlan(6);
        var featureWidth = ImGui.GetContentRegionAvail().X;
        var featureHeight = DrawConversionFeatureGrid(ImGui.GetCursorScreenPos(), featureWidth, multi: false);
        ImGui.Dummy(new Vector2(featureWidth, featureHeight));
        using (fonts?.Small.Push())
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            try
            {
                ImGui.TextWrapped("Open a mod normally for these features.");
                ImGui.TextWrapped("Completed mods are skipped. Blocked animations are checked again after plugin updates.");
            }
            finally { ImGui.PopStyleColor(); }
        }
        PadPlan(12);
        ImGui.Checkbox("Include existing Lalafell support", ref expressIncludeExisting);
        if (ImGui.IsItemHovered()) ShowTooltip("Test and prepare animations that claim Lalafell support, with repair attempts where needed. When off, those animation rows are excluded; other animations in mixed mods remain eligible.");
        PadPlan(12);
        var half = (ImGui.GetContentRegionAvail().X - 6 * Scale) / 2;
        if (DrawReviewButton("All Mods", new Vector2(half, 30 * Scale), expressAllFolders)) expressAllFolders = true;
        ImGui.SameLine(0, 6 * Scale);
        ImGui.BeginDisabled(expressFolderError is not null);
        if (DrawReviewButton("Choose Folders", new Vector2(half, 30 * Scale), !expressAllFolders)) expressAllFolders = false;
        var chooseHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        if (chooseHovered) ShowTooltip("Include only specific folders from your Penumbra mods");
        if (expressFolderError is not null)
        {
            expressAllFolders = true;
            using var font = fonts?.Small.Push();
            ImGui.TextWrapped("Folder selection is unavailable: " + expressFolderError);
        }
        if (!expressAllFolders)
        {
            PadPlan(8);
            var clear = expressFolderSearch.Length > 0;
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - (clear ? 30 * Scale : 0));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, Scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 6) * Scale);
            ImGui.PushStyleColor(ImGuiCol.Border, Accent with { W = .55f });
            try { ImGui.InputTextWithHint("##express-folder-search", "Search Penumbra folders", ref expressFolderSearch, 256); }
            finally { ImGui.PopStyleColor(); ImGui.PopStyleVar(2); }
            if (clear)
            {
                ImGui.SameLine(0, 4 * Scale);
                var position = ImGui.GetCursorScreenPos();
                if (DrawReviewButton("##clear-express-folder-search", new Vector2(26 * Scale))) expressFolderSearch = "";
                DrawGlyph(FontAwesomeIcon.Times, position + new Vector2(13 * Scale), Accent);
                if (ImGui.IsItemHovered()) ShowTooltip("Clear search");
            }
            using (fonts?.Small.Push()) ImGui.TextColored(Muted, $"{expressSelectedFolders.Count} folders selected · Includes subfolders");
        }
        var room = Math.Max(50 * Scale, ImGui.GetContentRegionAvail().Y - 100 * Scale);
        var opened = BeginPageScroll("express-folder-list", room);
        try
        {
            if (opened && !expressAllFolders) DrawExpressFolderChoices();
        }
        finally { EndPageScroll(); }
        var count = ExpressScopeMods().Count();
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, $"{count} emote mods in scope · Converted mods excluded");
        ImGui.BeginDisabled(count == 0 || !supporterMembership.Latest.Active || PenumbraStatus != Readiness.Ready);
        var start = Primary("Scan & build queue", new Vector2(ImGui.GetContentRegionAvail().X, 36 * Scale), out _);
        ImGui.EndDisabled();
        if (start) StartExpressQueue();
        if (DrawCenteredLink("Back to mods", FontAwesomeIcon.ChevronLeft)) Run(ReturnToMods);
    }

    private void DrawExpressFolderChoices()
    {
        var terms = expressFolderSearch.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matching = expressFolders.Where(folder => terms.All(term => folder.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (matching.Length == 0)
        {
            using var font = fonts?.Small.Push();
            ImGui.TextColored(Muted, expressFolders.Length == 0 ? "No Penumbra folders are available." : "No matching folders.");
        }
        foreach (var folder in matching)
        {
            ImGui.PushID(folder);
            try
            {
                var chosen = expressSelectedFolders.Contains(folder);
                var inherited = !chosen && ExpressStore.InFolders(folder, expressSelectedFolders);
                var start = ImGui.GetCursorScreenPos();
                var size = new Vector2(ImGui.GetContentRegionAvail().X, 32 * Scale);
                var clicked = ImGui.InvisibleButton("##express-folder", size);
                var hovered = ImGui.IsItemHovered();
                if (clicked && !inherited)
                {
                    if (chosen) expressSelectedFolders.Remove(folder); else expressSelectedFolders.Add(folder);
                    chosen = !chosen;
                }
                var draw = ImGui.GetWindowDrawList();
                if (chosen || inherited || hovered) draw.AddRectFilled(start, start + size,
                    ImGui.GetColorU32(Accent with { W = chosen ? .15f : .06f }), 5 * Scale);
                var box = start + new Vector2(6, 7) * Scale;
                var colour = inherited ? Muted : Accent;
                draw.AddRectFilled(box, box + new Vector2(18 * Scale), ImGui.GetColorU32(chosen || inherited ? colour : Ink), 3 * Scale);
                draw.AddRect(box, box + new Vector2(18 * Scale), ImGui.GetColorU32(colour), 3 * Scale, ImDrawFlags.None, Scale);
                if (chosen || inherited) DrawGlyph(FontAwesomeIcon.Check, box + new Vector2(9 * Scale), Ink);
                var indent = Math.Min(4, folder.Count(character => character == '/')) * 10 * Scale;
                DrawGlyph(FontAwesomeIcon.Folder, start + new Vector2(39 * Scale + indent, 16 * Scale), inherited ? Muted : Accent);
                var name = folder[(folder.LastIndexOf('/') + 1)..];
                draw.AddText(start + new Vector2(55 * Scale + indent, (size.Y - ImGui.GetTextLineHeight()) / 2),
                    ImGui.GetColorU32(inherited ? Muted : new Vector4(.91f, .95f, .97f, 1)), FitSingleLine(name, size.X - 65 * Scale - indent));
                if (hovered) ShowTooltip(folder + (inherited ? "\nIncluded by a selected parent folder." : ""));
            }
            finally { ImGui.PopID(); }
        }
    }

    private void DrawExpressStop()
    {
        if (ExpressHeading("Finish Express Convert", () => screen = Screen.ExpressReview)) return;
        if (DrawExpressSaveRecovery()) return;
        if (ExpressBusyCommand) { ExpressBusy(); return; }
        ImGui.TextWrapped("Your confirmed working results are saved. Choose what to do with unconfirmed changes.");
        PadPlan(16);
        if (ExpressFullButton("Finish & keep changes"))
        {
            FinishExpressQueue();
        }
        using (fonts?.Small.Push()) ImGui.TextWrapped("Keep the current conversions. The next Express session starts with a fresh scan.");
        PadPlan(14);
        if (ExpressFullButton("Keep working results only")) ClearExpressQueue();
        using (fonts?.Small.Push()) ImGui.TextWrapped("Revert unconfirmed Express changes and keep the animations you marked working.");
        PadPlan(14);
        if (ExpressFullButton("Continue reviewing")) screen = Screen.ExpressReview;
    }

    private void DrawExpressReview()
    {
        if (ExpressHeading("Express Convert", () =>
        {
            EndTest();
            expressActive = null;
            if (expressPreparation is not null) expressPreparationToken?.Cancel();
            ClearExpressReady();
            if (expressQueue?.Rows.Any(row => row.Item.Result == ExpressResult.Applied) == true)
                screen = Screen.ExpressStop;
            else FinishExpressQueue();
        })) return;
        if (DrawExpressSaveRecovery()) return;
        if (expressQueue is not { } queue) { ImGui.TextWrapped("No queue is loaded."); return; }
        var rows = queue.RowArray;
        var stats = ImGui.GetCursorScreenPos();
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, $"{queue.Statistics.Worked} working · {queue.Statistics.Remaining} remaining");
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorScreenPos(stats + new Vector2(width - 64 * Scale, -4 * Scale));
        ImGui.BeginDisabled(ExpressBusyCommand);
        var finish = DrawReviewButton("Finish", new Vector2(64, 27) * Scale);
        ImGui.EndDisabled();
        if (finish) { EndTest(); expressActive = null; if (expressPreparation is not null) expressPreparationToken?.Cancel(); screen = Screen.ExpressStop; return; }
        ImGui.SetCursorScreenPos(stats + new Vector2(0, 31 * Scale));
        if (!supporterMembership.Latest.Active) DrawWarningBar("Express Convert requires Ko-Fi membership. Your installed changes are kept; use Finish to choose which changes to retain.");
        if (ExpressBusyCommand) ExpressBusy();
        var errors = queue.Statistics.Errors;
        var listHeight = Math.Max(50 * Scale, ImGui.GetContentRegionAvail().Y - 65 * Scale);
        var opened = BeginPageScroll("express-mod-list", listHeight);
        try
        {
            // Deferred feedback can complete outside Draw. The usual click path
            // sets this on the current child before its next layout begins.
            ApplyExpressScrollAnchor();
            if (opened)
            {
                if (queue.Mods.Count == 0) ImGui.TextWrapped("No animations need reviewing in the selected scope.");
                foreach (var mod in queue.Mods.Skip(expressPage * 50).Take(50)) DrawExpressMod(mod, queue.Focus);
            }
        }
        finally { EndPageScroll(); }
        var pages = Math.Max(1, (queue.Mods.Count + 49) / 50);
        expressPage = Math.Clamp(expressPage, 0, pages - 1);
        ImGui.BeginDisabled(expressPage == 0);
        if (DrawReviewButton("<", new Vector2(30, 26) * Scale)) expressPage--;
        ImGui.EndDisabled();
        ImGui.SameLine();
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, $"Page {expressPage + 1} of {pages}");
        ImGui.SameLine();
        ImGui.BeginDisabled(expressPage + 1 >= pages);
        if (DrawReviewButton(">", new Vector2(30, 26) * Scale)) expressPage++;
        ImGui.EndDisabled();
        if (errors > 0)
        {
            using var font = fonts?.Small.Push();
            ImGui.TextColored(Amber, $"{errors} unavailable items — hover a mod’s warning for details");
        }
    }
    private void DrawExpressMod(ExpressMod mod, string? focus)
    {
        var visibleItems=mod.VisibleItems;
        var scale = Scale;
        ImGui.PushID(mod.Mod.Key);
        try
        {
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var focused = visibleItems.Any(item => item.Id == focus);
            if (expressScrollToFocus && focused) expressExpanded.Add(mod.Mod.Key);
            if (expressScrollToFocus && expressScrollToMod && focused && ImGui.GetFrameCount() >= expressScrollAfterFrame)
            {
                // GetCursorPosY already includes the current scroll offset.
                // SetScrollFromPosY would add it again and overshoot the header.
                ImGui.SetScrollY(Math.Max(0, ImGui.GetCursorPosY() - 8 * scale));
                expressScrollToFocus = false;
            }
            var expanded = expressExpanded.Contains(mod.Mod.Key);
            if (ImGui.InvisibleButton("##express-mod-header", new Vector2(width - 113 * scale, 32 * scale)))
            {
                if (expanded) expressExpanded.Remove(mod.Mod.Key); else expressExpanded.Add(mod.Mod.Key);
                expanded = !expanded;
            }
            DrawGlyph(expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, start + new Vector2(9, 16) * scale, Accent);
            using (fonts?.Subtitle.Push()) ImGui.GetWindowDrawList().AddText(start + new Vector2(23, 7) * scale,
                ImGui.GetColorU32(Accent), FitSingleLine(mod.Mod.Name, width - 142 * scale));
            if (ImGui.IsItemHovered()) ShowTooltip(mod.Mod.Name);
            ImGui.SetCursorScreenPos(start + new Vector2(width - 106 * scale, 2 * scale));
            var openPosition = ImGui.GetCursorScreenPos();
            if (DrawReviewButton("##express-open-mod", new Vector2(26 * scale))) Run(() => penumbra.OpenMod(mod.Mod));
            DrawGlyph(FontAwesomeIcon.ExternalLinkAlt, openPosition + new Vector2(13 * scale), Accent);
            if (ImGui.IsItemHovered()) ShowTooltip("Open this mod in Penumbra");
            ImGui.SameLine(0, 4 * scale);
            var unresolved = visibleItems.FirstOrDefault(item => item.Result is ExpressResult.Pending or ExpressResult.Applied);
            ImGui.BeginDisabled(ExpressBusyCommand || unresolved is null);
            var skip = DrawReviewButton("Skip mod", new Vector2(76, 26) * scale);
            ImGui.EndDisabled();
            if (skip && unresolved is not null) SkipExpress(unresolved.Id, wholeMod: true);
            ImGui.SetCursorScreenPos(start + new Vector2(0, 36 * scale));
            DrawSafetyNotice(mod.Review);
            using (fonts?.Small.Push())
            {
                var unavailable = visibleItems.Where(item => item.Result == ExpressResult.Unavailable).ToArray();
                if (mod.Error is not null || unavailable.Length > 0)
                {
                    ImGui.TextColored(Amber, mod.Error is null ? $"{unavailable.Length} animations unavailable" : "This mod could not be scanned");
                    if (ImGui.IsItemHovered()) ShowTooltip(mod.Error ?? string.Join("\n", unavailable.Select(item => item.Error).Distinct()));
                }
                else if(visibleItems.Length==0 && mod.Review.SafetyBlockedCount>0) ImGui.TextColored(Muted,"No animations available");
                else if (visibleItems.All(item => item.Result is ExpressResult.Worked or ExpressResult.Skipped)) ImGui.TextColored(Accent, "Completed");
                else
                {
                    var ready = visibleItems.Count(item => expressReady.ContainsKey(item.Id) || item.Result == ExpressResult.Applied);
                    if (visibleItems.Any(item => item.Id == expressPreparingId))
                    {
                        var status = ImGui.GetCursorScreenPos();
                        DrawExpressSpinner(status + new Vector2(7, 7) * scale);
                        ImGui.SetCursorScreenPos(status + new Vector2(22 * scale, 0));
                        ImGui.TextColored(Amber, $"Preparing… · {ready} ready to test");
                    }
                    else
                    ImGui.TextColored(ready > 0 ? new Vector4(.48f, .87f, .64f, 1) : Muted,
                        $"{visibleItems.Count(item => item.Result == ExpressResult.Worked)} working · {ready} ready to test");
                }
            }
            if (expanded)
                foreach (var item in visibleItems.Where(item => item.Result != ExpressResult.Unavailable)) DrawExpressAnimation(mod, item, item.Id == focus);
            PadPlan(12);
            ImGui.Separator();
            PadPlan(8);
        }
        finally { ImGui.PopID(); }
    }
    private void DrawExpressAnimation(ExpressMod mod, ExpressItem item, bool focused)
    {
        var scale = Scale;
        var row = mod.DisplayRow(item);
        ImGui.PushID(item.Id);
        try
        {
            PadPlan(7);
            var contentTop = ImGui.GetCursorPosY();
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            var active = expressActive == item.Id && activeReviewTest is not null;
            var showEndEmote = active && testing is null && reviewPlaybackNote is not null;
            var endLinkWidth = 0f;
            if (showEndEmote)
                using (fonts?.Small.Push()) endLinkWidth = ImGui.CalcTextSize("End test emote").X + 12 * scale;
            var exhausted = item.Exhausted && row.Animation.Feedback == AnimationFeedback.Failed
                && !AutomaticConversion.CanRetryVerifiedBody(row.Animation);
            var resolved = item.Result is ExpressResult.Worked or ExpressResult.Skipped;
            var height = (resolved ? ExpressCompletedHeight : exhausted ? 119 : active ? 155 : 119) * scale;
            expressRowLayouts[item.Id] = new(contentTop, height);
            if (!ImGui.IsRectVisible(new Vector2(width, height)) && !(expressScrollToFocus && focused))
            {
                ImGui.Dummy(new Vector2(width, height));
                ImGui.SetCursorPosY(contentTop + height);
                return;
            }
            var display = Label(row.Animation);
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(start, start + new Vector2(width, height), focused ? Tint(.12f, .21f, .28f) : Tint(.08f, .13f, .18f), 8 * scale);
            draw.AddRect(start, start + new Vector2(width, height), focused ? ImGui.GetColorU32(Accent) : Tint(.20f, .30f, .39f), 8 * scale);
            if (expressScrollToFocus && focused && ImGui.GetFrameCount() >= expressScrollAfterFrame)
            {
                ImGui.SetScrollY(Math.Max(0, ImGui.GetCursorPosY() - ImGui.GetWindowSize().Y * .2f));
                expressScrollToFocus = false;
            }
            ImGui.SetCursorScreenPos(start + new Vector2(10, 8) * scale);
            using (fonts?.Subtitle.Push()) ImGui.TextUnformatted(FitSingleLine(display.Name, width - (resolved ? 96 : 20) * scale - endLinkWidth));
            if (showEndEmote)
            {
                using var font = fonts?.Small.Push();
                var linkSize = ImGui.CalcTextSize("End test emote");
                var position = start + new Vector2(width - linkSize.X - 10 * scale, 10 * scale);
                ImGui.SetCursorScreenPos(position);
                ImGui.BeginDisabled(ExpressBusyCommand);
                var end = ImGui.InvisibleButton("##end-test-emote", linkSize);
                var hovered = ImGui.IsItemHovered();
                ImGui.EndDisabled();
                draw.AddText(position, ImGui.GetColorU32(hovered ? Accent : Muted), "End test emote");
                if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (end)
                {
                    EndTestFromButton();
                    expressActive = null;
                    ImGui.SetCursorScreenPos(start + new Vector2(0, height));
                    return;
                }
            }
            ImGui.SetCursorScreenPos(start + new Vector2(10, 30) * scale);
            using (fonts?.Small.Push()) ImGui.TextColored(Muted, FitSingleLine(ReviewOptionLabel(row.Option.Label).Name
                + (item.Result == ExpressResult.Skipped ? " · Skipped" : ""), width - (resolved ? 96 : 20) * scale));
            if (ImGui.IsItemHovered()) ShowTooltip(row.Option.Label);
            if (resolved)
            {
                if (item.Result == ExpressResult.Skipped)
                {
                    ImGui.SetCursorScreenPos(start + new Vector2(width - 80 * scale, 12 * scale));
                    ImGui.BeginDisabled(ExpressBusyCommand || PenumbraStatus != Readiness.Ready || !supporterMembership.Latest.Active);
                    try
                    {
                        if (DrawReviewButton("Re-Test", new Vector2(70, 28) * scale)) RecoverExpressAnimation(item.Id, true);
                    }
                    finally { ImGui.EndDisabled(); }
                    ImGui.SetCursorScreenPos(start + new Vector2(0, height));
                    return;
                }
                ImGui.SetCursorScreenPos(start + new Vector2(width - 70 * scale, 9 * scale));
                using (fonts?.Small.Push()) ImGui.TextColored(item.Result == ExpressResult.Worked ? Accent : Muted, item.Result == ExpressResult.Worked ? "Worked" : "Skipped");
                ImGui.SetCursorScreenPos(start + new Vector2(0, height));
                return;
            }
            var ready = expressReady.ContainsKey(item.Id) || item.Result == ExpressResult.Applied;
            ImGui.SetCursorScreenPos(start + new Vector2(10, 51) * scale);
            using (fonts?.Small.Push())
            {
                if (exhausted) ImGui.TextColored(Amber, "No alternatives available for this test");
                else if (active) ImGui.TextColored(Muted, reviewPlaybackNote is null ? "Preparing test…" : reviewManualTest ? "Trigger the emote manually, then review." : "Did it play correctly?");
                else if (expressPreparingId == item.Id)
                {
                    DrawExpressSpinner(ImGui.GetCursorScreenPos() + new Vector2(7, 7) * scale);
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 22 * scale);
                    ImGui.TextColored(Amber, "Preparing…");
                }
                else ImGui.TextColored(ready ? new Vector4(.48f, .87f, .64f, 1) : Muted,
                    ready ? "Ready to test" : "Queued");
            }
            ImGui.SetCursorScreenPos(start + new Vector2(10, 76) * scale);
            var half = (width - 26 * scale) / 2;
            var revert = item.Changes.Any(change => change.Redirects.Count > 0);
            ImGui.BeginDisabled(ExpressBusyCommand || PenumbraStatus != Readiness.Ready || !supporterMembership.Latest.Active);
            if (exhausted)
            {
                DrawRetryResolutionButtons(width - 20 * scale, restart => RecoverExpressAnimation(item.Id, restart));
            }
            else if (active)
            {
                ImGui.BeginDisabled(testing is not null || reviewPlaybackNote is null);
                if (DrawFeedbackButton("Worked", FontAwesomeIcon.Check, new Vector2(half, 32 * scale), true))
                {
                    WorkedExpress(item.Id, new(contentTop, height, contentTop - ImGui.GetScrollY(), ImGui.GetWindowSize().Y, ImGui.GetScrollMaxY()));
                    ApplyExpressScrollAnchor();
                }
                ImGui.SameLine(0, 6 * scale);
                var animation = row.Animation;
                var retry = (!item.Exhausted || AutomaticConversion.CanRetryVerifiedBody(animation)) && (FacialConversion.CanCycle(animation)
                    || animation.ExistingTrial || animation.CandidateIndex + 1 < animation.Candidates.Count
                    || AutomaticConversion.CanRetryBodyRetarget(animation) || AutomaticConversion.CanRetryC0201Predictive(animation)
                    || AutomaticConversion.CanRetryNativeIdleLoop(animation) || AutomaticConversion.CanRetryVerifiedBody(animation));
                // Let the first exhausted request report failure and reveal recovery
                // choices instead of leaving a disabled button on a failed conversion.
                if (DrawReviewButton("Try again", new Vector2(half, 32 * scale))) RetryExpress(item.Id);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip(retry ? "Request an alternative conversion attempt" : "No alternatives available for this test");
                ImGui.EndDisabled();
                ImGui.SetCursorScreenPos(start + new Vector2(10, 116) * scale);
                if (DrawReviewButton(revert ? "Skip & revert" : "Skip", new Vector2(width - 20 * scale, 27 * scale))) SkipExpress(item.Id);
            }
            else
            {
                ImGui.BeginDisabled(!ready && !row.Animation.IsLipSync);
                if (DrawReviewButton("Test", new Vector2(half, 32 * scale))) TestExpressItem(item.Id);
                ImGui.EndDisabled();
                ImGui.SameLine(0, 6 * scale);
                if (DrawReviewButton(revert ? "Skip & revert" : "Skip", new Vector2(half, 32 * scale))) SkipExpress(item.Id);
            }
            ImGui.EndDisabled();
            ImGui.SetCursorScreenPos(start + new Vector2(0, height));
        }
        finally { ImGui.PopID(); }
    }
    private void DrawExpressSpinner(Vector2 center)
    {
        var draw = ImGui.GetWindowDrawList();
        var angle = (float)ImGui.GetTime() * 5;
        var radius = 7 * Scale;
        for (var i = 0; i < 12; i++)
        {
            var a = angle + i * .38f;
            var b = a + .24f;
            draw.AddLine(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius,
                center + new Vector2(MathF.Cos(b), MathF.Sin(b)) * radius, ImGui.GetColorU32(Amber with { W = (i + 1) / 12f }), 2 * Scale);
        }
    }

    private void ApplyExpressScrollAnchor()
    {
        if (expressNextScrollY is not { } target) return;
        ImGui.SetScrollY(target);
        expressNextScrollY = null;
        expressScrollToFocus = false;
    }

    private bool DrawExpressSaveRecovery()
    {
        if (!expressSaveFailed) return false;
        DrawWarningBar("Your current Express results are retained, but saving failed. Retry saving before continuing.");
        ImGui.BeginDisabled(expressCommand is not null);
        try
        {
            if (ExpressFullButton(expressCommand is null ? "Retry saving results" : "Retrying save…"))
                CheckpointExpressQueue(false);
        }
        finally { ImGui.EndDisabled(); }
        return true;
    }
}
