using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool multiSelectMods;
    private readonly Dictionary<string, ModEntry> selectedMods = new(StringComparer.OrdinalIgnoreCase);
    private ModReviewBatch? modBatch;
    private readonly List<(string Mod, string Error)> batchErrors = [];
    private ReviewSummary? batchSummary;
    private bool showBatchRestores;
    private string? batchProgress;
    private int batchPmpModCount = 1;

    private void ClearModBatch()
    {
        if(modBatch is not null)foreach(var item in modBatch.Items)item.Conversion?.Writer.Dispose();
        multiSelectMods = false;
        selectedMods.Clear();
        modBatch = null;
        batchPmpModCount = 1;
        batchSummary = null;
        batchErrors.Clear();
        batchProgress = null;
        showBatchRestores = false;
    }

    private bool DrawModToolbar()
    {
        if (multiSelectMods && !supporterMembership.Latest.Active)
        {
            multiSelectMods = false;
            selectedMods.Clear();
        }
        var scale = Scale;
        var row = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var changed = false;
        var tabWidth = (width - 80 * scale) / 2;
        var labels = new[] { "All Mods", $"Converted ({ConvertedModList().Mods.Length})" };
        using (fonts?.Small.Push())
        {
            for (var index = 0; index < labels.Length; index++)
            {
                var start = row + new Vector2(index * tabWidth, 0);
                ImGui.SetCursorScreenPos(start);
                if (ImGui.InvisibleButton(labels[index] + "##mod-tab", new Vector2(tabWidth, 32 * scale)) && browseConvertedOnly != (index == 1))
                {
                    browseConvertedOnly = index == 1;
                    multiSelectMods = false;
                    selectedMods.Clear();
                    changed = true;
                }
                var active = browseConvertedOnly == (index == 1);
                var label = FitSingleLine(labels[index], tabWidth - 12 * scale);
                var textSize = ImGui.CalcTextSize(label);
                var draw = ImGui.GetWindowDrawList();
                draw.AddText(start + new Vector2((tabWidth - textSize.X) / 2, (28 * scale - textSize.Y) / 2),
                    ImGui.GetColorU32(active || ImGui.IsItemHovered() ? Accent : Muted), label);
                if (active) draw.AddRectFilled(start + new Vector2(7, 30) * scale,
                    start + new Vector2(tabWidth - 7 * scale, 33 * scale), ImGui.GetColorU32(Accent), 2 * scale);
            }
        }
        var locked = !supporterMembership.Latest.Active;
        if (DrawModActionIcon("##express-convert", FontAwesomeIcon.Bolt, row + new Vector2(width - 70 * scale, 0), locked,
            false, "Express Convert\n" + (locked ? "Express Convert requires Ko-Fi membership" : "A faster method of converting all your mods or\nmods in a specific penumbra folder"), multiFeatures: false)) Run(OpenExpress);
        if (DrawModActionIcon("##multi-convert", FontAwesomeIcon.Clone, row + new Vector2(width - 32 * scale, 0), locked,
            multiSelectMods, "Multi Convert\n" + (locked ? "Bulk processing requires Ko-Fi membership" : "Select multiple mods\nfor conversion"), multiFeatures: true))
        {
            multiSelectMods = !multiSelectMods;
            selectedMods.Clear();
        }
        ImGui.SetCursorScreenPos(row + new Vector2(0, 40 * scale));
        if (!browseConvertedOnly && browserLoad is not { UpdatedKeys: null })
            BrowseSection(search.Length > 0 ? "Search results" : "Recently added", search.Length > 0 ? null : FontAwesomeIcon.Clock);
        return changed;
    }

    private bool DrawModActionIcon(string id, FontAwesomeIcon icon, Vector2 start, bool locked, bool selected, string tooltip, bool multiFeatures)
    {
        var size = new Vector2(32 * Scale);
        ImGui.SetCursorScreenPos(start);
        ImGui.BeginDisabled(locked || browserLoad is not null);
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(Amber with { W = locked ? .035f : selected ? .24f : hovered ? .20f : .10f }), 7 * Scale);
        draw.AddRect(start, start + size, ImGui.GetColorU32(Amber with { W = locked ? .20f : selected ? .9f : .55f }), 7 * Scale);
        DrawGlyph(icon, start + size / 2, locked ? Muted with { W = .30f } : Amber);
        if (locked) DrawGlyph(FontAwesomeIcon.Lock, start + new Vector2(25, 7) * Scale, Amber);
        if (hovered)
        {
            ShowTooltip(tooltip);
            conversionTooltipMulti = multiFeatures;
        }
        return clicked;
    }

    private void DrawMultiSelectActions()
    {
        if (!multiSelectMods || screen != Screen.Browse) return;
        PadPlan(5);
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, $"{selectedMods.Count} mods selected");
        var width = ImGui.GetContentRegionAvail().X;
        var cancelWidth = 72 * Scale;
        var cancel = DrawReviewButton("Cancel", new Vector2(cancelWidth, 34 * Scale));
        ImGui.SameLine(0, 8 * Scale);
        ImGui.BeginDisabled(selectedMods.Count == 0 || browserLoad is not null || PenumbraStatus != Readiness.Ready || !supporterMembership.Latest.Active);
        bool proceed;
        try { proceed = Primary("Continue", new Vector2(width - cancelWidth - 8 * Scale, 34 * Scale), out _); }
        finally { ImGui.EndDisabled(); }
        if (cancel) { multiSelectMods = false; selectedMods.Clear(); }
        else if (proceed) Run(StartModBatch);
    }

    private void StartModBatch()
    {
        if (!supporterMembership.Latest.Active) return;
        var mods = selectedMods.Values.OrderBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (mods.Length == 0) return;
        if (mods.Length == 1) { ClearModBatch(); Choose(mods[0]); return; }
        batchPmpModCount = mods.Length;
        EndTest();
        modBatch = new([]);
        batchErrors.Clear();
        batchSummary = null;
        selected = null;
        review = null;
        plan = null;
        reloadPending = restorePending = false;
        notice = "";
        notification = null;
        screen = Screen.Analyse;
        var token = OperationToken;
        StartStage("Analysing selected mods…", .25f, RunDisk(() =>
        {
            var items = new List<BatchMod>();
            var errors = new List<(string Mod, string Error)>();
            foreach (var (mod, index) in mods.Select((mod, index) => (mod, index)))
            {
                token.ThrowIfCancellationRequested();
                Volatile.Write(ref batchProgress, $"Analysing mod {index + 1} of {mods.Length}: {mod.Name}");
                try
                {
                    if (!supporterMembership.Latest.Active) throw new UserNoticeException("Bulk processing requires Ko-Fi membership");
                    RequirePenumbraReady(mod);
                    if (mod.IsMissing()) throw new ModInstallMissingException();
                    if ((File.GetAttributes(mod.Directory) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Choose a mod stored directly in the Penumbra folder.");
                    if (backups.HasSavedInstall(mod))
                    {
                        var saved = InspectSavedInstallWithReload(mod, token);
                        if (saved.State is SavedInstallState.Changed or SavedInstallState.RestorePending)
                            throw new IOException("Open this mod individually to rescan its changed files or finish restoring it.");
                        if (saved.State is SavedInstallState.Original or SavedInstallState.New or SavedInstallState.ManagedRestored)
                        {
                            if (saved.State is SavedInstallState.Original or SavedInstallState.ManagedRestored)
                            {
                                conversionHistory.Load(token);
                                backups.DetachInstall(mod, saved.State, token);
                            }
                        }
                        else
                        {
                            var existing = saved.Review ?? throw new IOException("Restore this mod individually before converting it again.");
                            backups.EnsurePmp(mod, token, batchPmpModCount);
                            UpgradeReviewGender(mod, existing);
                            existing=RecheckSavedPreparation(mod,existing,token,batchPmpModCount);
                            if (existing.ExpressPartial)
                            {
                                var remaining = Conversion.PlanExpressRemainder(existing, token, RetargetPredictivePap, facialConversion.ForPreparation(OperationToken));
                                items.Add(new(mod, remaining.Review, remaining));
                                continue;
                            }
                            items.Add(new(mod, existing));
                            continue;
                        }
                    }
                    var scanned = Conversion.Scan(mod, token, playbackSettings.LalafellConversion,playbackSettings.EnableSafetyList);
                    var conversion = Conversion.Overview(scanned, token);
                    items.Add(new(mod, conversion.Review, conversion));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { errors.Add((mod.Name, ex.Message)); log.Warning(ex, "LalaLabs could not analyse batch mod {Mod}", mod.Name); }
            }
            return (items, errors);
        }, writes: true), result =>
        {
            batchProgress = null;
            modBatch = new(result.items);
            batchErrors.AddRange(result.errors);
            selected = modBatch.Items.FirstOrDefault()?.Mod;
            review = modBatch.Items.FirstOrDefault()?.Review;
            screen = Screen.Plan;
        }, Screen.Browse);
    }

    private void DrawBatchPlan()
    {
        var items = modBatch!.Items;
        var room = Math.Max(80 * Scale, ImGui.GetContentRegionAvail().Y - 82 * Scale);
        var opened = BeginPageScroll("batch-plan", room);
        try
        {
            if (opened)
            {
                PadPlan(7);
                DrawMascot(MascotExpression.ReadyToTest, .67f);
                Heading("Editing multiple mods");
                Center($"{items.Count} mods · {items.Sum(item => item.Review.Rows.Count())} animations", Muted);
                PadPlan(12);
                var summaries = items.Select(item => SummarizePlan(item.Review)).ToArray();
                DrawPlanBreakdown(summaries.Sum(s => s.Existing), summaries.Sum(s => s.Ready - s.Existing), summaries.SelectMany(s => s.Blocked).ToArray());
                PadPlan(10);
                DrawWarningBar("VFX Editing is not available when converting multiple mods");
                PadPlan(10);
                foreach (var item in items)
                {
                    ImGui.TextWrapped(item.Mod.Name);
                    DrawSafetyNotice(item.Review);
                    using var font = fonts?.Small.Push();
                    ImGui.TextColored(Muted, $"{AnimationCount(item.Review.Rows.Count())}{(item.Conversion is null ? " · Already prepared" : "")}");
                    PadPlan(6);
                }
                DrawBatchErrors();
            }
        }
        finally { EndPageScroll(); }
        ImGui.BeginDisabled(items.Count == 0 || PenumbraStatus != Readiness.Ready || !supporterMembership.Latest.Active);
        bool convert;
        try { convert = DrawPlanPrimary("Convert & review"); }
        finally { ImGui.EndDisabled(); }
        if (convert) Run(ConvertModBatch);
        else if (DrawCenteredLink("Back to mods", FontAwesomeIcon.ChevronLeft)) Run(ReturnToMods);
    }

    private void ConvertModBatch()
    {
        if (!supporterMembership.Latest.Active) return;
        var items = modBatch!.Items.ToArray();
        var token = OperationToken;
        screen = Screen.Convert;
        StartStage("Converting selected mods…", .5f, RunDisk(() =>
        {
            var finished = new List<BatchMod>();
            var errors = new List<(string Mod, string Error)>();
            for (var index = 0; index < items.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[index];
                Volatile.Write(ref batchProgress, $"Converting mod {index + 1} of {items.Length}: {item.Mod.Name}");
                try
                {
                    if (!supporterMembership.Latest.Active) throw new UserNoticeException("Bulk processing requires Ko-Fi membership");
                    RequirePenumbraReady(item.Mod);
                    if (item.Mod.IsMissing()) throw new ModInstallMissingException();
                    var completedReview = item.Review;
                    if (item.Conversion is { } pending)
                    {
                        var conversion = pending.PrepareForReview(token, RetargetPredictivePap,
                            facialConversion.ForPreparation(token), ReportScanProgress);
                        using var preparedWriter=conversion.Writer;
                        completedReview = conversion.Review;
                        ConversionAdjustments.Reapply(conversion, token, ReapplyEffectiveBoneFilters);
                        backups.Prepare(item.Mod, conversion, token, batchPmpModCount);
                        var changed = conversion.Writer.Write(() => RequirePenumbraReady(item.Mod));
                        backups.SaveReview(item.Mod, conversion.Review);
                        if (changed)
                        {
                            try { conversionHistory.Record(item.Mod); }
                            catch (Exception ex) { log.Warning(ex, "LalaLabs could not save the batch conversion count"); }
                        }
                    }
                    ReloadOnFramework(item.Mod).GetAwaiter().GetResult();
                    finished.Add(item with { Review = completedReview, Conversion = null });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { errors.Add((item.Mod.Name, ex.Message)); log.Warning(ex, "LalaLabs could not convert batch mod {Mod}", item.Mod.Name); }
            }
            return (finished, errors);
        }, writes: true), result =>
        {
            batchProgress = null;
            modBatch = new(result.finished);
            batchErrors.AddRange(result.errors);
            batchSummary = null;
            reviewSummary = null;
            selected = modBatch.Items.FirstOrDefault()?.Mod;
            review = modBatch.Items.FirstOrDefault()?.Review;
            plan = null;
            reloadPending = restorePending = false;
            openReviewDetails.Clear();
            reviewSearch = "";
            screen = Screen.Review;
        }, Screen.Plan);
    }

    private void DrawBatchErrors()
    {
        if (batchErrors.Count > 0)
        {
            DrawWarningBar($"{batchErrors.Count} {(batchErrors.Count == 1 ? "mod needs" : "mods need")} attention. Other mods can still be reviewed.");
            PadPlan(6);
        }
        foreach (var (mod, error) in batchErrors)
        {
            using var font = fonts?.Small.Push();
            ImGui.TextWrapped($"{mod}: {error}");
        }
    }

    private bool HandleBatchRestoreFailure()
    {
        if (modBatch is null || !restorePending || selected is not { } mod) return false;
        batchErrors.Add((mod.Name, "Restore did not finish. Open this mod individually to finish restoring its backup."));
        modBatch.Remove(mod);
        batchSummary = reviewSummary = null;
        selected = modBatch.Items.FirstOrDefault()?.Mod;
        review = modBatch.Items.FirstOrDefault()?.Review;
        reloadPending = restorePending = false;
        screen = Screen.Review;
        return true;
    }

    private void SyncModBatch()
    {
        if (modBatch is null) return;
        if (selected is { } mod && review is { } current && modBatch.Update(mod, current)) batchSummary = null;
        if (reviewSummary is null) batchSummary = null;
    }

    private void ActivateBatchOption(TestOption option)
    {
        if (modBatch?.Owner(option) is not { } owner) return;
        SyncModBatch();
        selected = owner.Mod;
        review = owner.Review;
        restorePending = reloadPending = false;
    }

    private ReviewSummary SummarizeBatch()
    {
        SyncModBatch();
        if (batchSummary is not null) return batchSummary;
        var summaries = modBatch!.Items.Select(item => SummarizeReview(item.Review)).ToArray();
        var groups = summaries.SelectMany(summary => summary.Groups).GroupBy(group => group.Emote)
            .Select(group => (group.Key, group.SelectMany(entry => entry.Tests).ToArray())).ToArray();
        return batchSummary = new(review ?? new Review(), groups, summaries.Sum(s => s.Tested), summaries.Sum(s => s.Testable),
            summaries.Sum(s => s.NeedsPlayback), summaries.Any(s => s.Failed));
    }

    private void DrawBatchRestores()
    {
        if (DrawCenteredLink(showBatchRestores ? "Hide restore options" : "Restore a mod", FontAwesomeIcon.UndoAlt)) showBatchRestores = !showBatchRestores;
        if (!showBatchRestores) return;
        foreach (var item in modBatch!.Items.ToArray())
        {
            ImGui.PushID(item.Mod.Directory);
            try
            {
                using (fonts?.Small.Push()) ImGui.TextWrapped(item.Mod.Name);
                ImGui.BeginDisabled(testing is not null || PenumbraStatus != Readiness.Ready || !backups.HasBackup(item.Mod));
                try
                {
                    if (DrawReviewButton("Restore available LalaLabs changes", new Vector2(-1, 28 * Scale)))
                    {
                        SyncModBatch();
                        selected = item.Mod;
                        review = item.Review;
                        restorePromptOpen = true;
                    }
                }
                finally { ImGui.EndDisabled(); }
            }
            finally { ImGui.PopID(); }
            PadPlan(5);
        }
    }
}
