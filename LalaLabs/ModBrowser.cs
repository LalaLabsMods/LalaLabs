using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private const double BrowserScanMinimumSeconds = 2;
    private const double ReturnScanMinimumSeconds = 1;
    private const double BrowserScanSmileSeconds = .35;
    private const double BrowserRevealSeconds = .22;
    private Vector4 BrowserIcon => ThemeColor(.55f, .73f, .69f);
    private sealed record BrowserList(ModEntry[] Mods, ModEntry[] Recent, ModEntry[] Remaining);
    private sealed record BrowserSnapshot(BrowserList All, BrowserList Emotes, Dictionary<string, SavedModStatus> SavedStatuses,
        string? Root = null, Dictionary<string, SavedModListing>? Listings = null);
    private sealed record BrowserLoad(Task<BrowserSnapshot> Work, string[]? UpdatedKeys);
    private readonly EmoteModIndex emoteModIndex = new();
    private readonly ConcurrentDictionary<string, DateTime> pendingModInstalls = new(StringComparer.OrdinalIgnoreCase);
    private BrowserLoad? browserLoad;
    private long nextInstallRefresh;
    private double browserScanMinimum;
    private double? browserScanShownAt;
    private double? browserScanSmileAt;
    private double? browserListRevealedAt;
    private BrowserSnapshot browser = new(CreateList([]), CreateList([]), new(StringComparer.OrdinalIgnoreCase));
    private BrowserList? searchSource;
    private string previousSearch = "";
    private ModEntry[] searchResults = [];
    private bool emoteModsOnly = true;
    private bool browseConvertedOnly;
    private BrowserSnapshot? convertedSnapshot;
    private BrowserList convertedMods = CreateList([]);
    private bool convertedEmoteFilter;

    private BrowserList ConvertedModList()
    {
        if (!ReferenceEquals(convertedSnapshot, browser) || convertedEmoteFilter != emoteModsOnly)
        {
            var source = emoteModsOnly ? browser.Emotes : browser.All;
            convertedMods = CreateList(source.Mods.Where(mod => browser.SavedStatuses.GetValueOrDefault(mod.Key) == SavedModStatus.Converted).ToArray());
            convertedSnapshot = browser;
            convertedEmoteFilter = emoteModsOnly;
        }
        return convertedMods;
    }

    private void OnModAdded(string key)
    {
        InvalidateQuickMods();
        if (stopping || string.IsNullOrEmpty(key)) return;
        var now = DateTime.UtcNow;
        added[key] = now;
        pendingModInstalls[key] = now;
    }

    private void RefreshNewMods()
    {
        if (!visible || docked || settingsOpen || helpOpen || screen != Screen.Browse || browserLoad is not null
            || pendingModInstalls.IsEmpty || PenumbraStatus != Readiness.Ready) return;
        var now = Stopwatch.GetTimestamp();
        if (now < nextInstallRefresh) return;
        nextInstallRefresh = now + Stopwatch.Frequency;
        try { StartBrowserLoad(forceRecheck: true, minimumScanSeconds: 0, inPlace: true); }
        catch (Exception ex) { log.Debug(ex, "LalaLabs could not check newly installed mods"); }
    }

    private void StartBrowserLoad(bool forceRecheck, double minimumScanSeconds, bool inPlace = false)
    {
        if (!inPlace) dockOperationComplete = false;
        if (browserLoad is not null) return;
        var pending = pendingModInstalls.ToArray();
        var root = penumbra.Directory();
        var installed = penumbra.Mods();
        var receivedKeys = installed.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expiry = DateTime.UtcNow.AddSeconds(-5);
        HashSet<string>? updatedKeys = inPlace && string.Equals(root, browser.Root, StringComparison.OrdinalIgnoreCase)
            ? pending.Where(entry => receivedKeys.Contains(entry.Key)).Select(entry => entry.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        // Keep recent events briefly if the new entry has yet to reach Penumbra's mod list.
        foreach (var entry in pending)
            if (receivedKeys.Contains(entry.Key) || entry.Value < expiry) pendingModInstalls.TryRemove(entry);
        if (updatedKeys is { Count: 0 }) return;
        var modsToScan = installed.Where(entry => updatedKeys is null || updatedKeys.Contains(entry.Key)).ToArray();
        var token = lifetime.Token;
        if (updatedKeys is null)
        {
            browserScanMinimum = minimumScanSeconds;
            browserScanShownAt = browserScanSmileAt = browserListRevealedAt = null;
        }
        var work = backgroundWork.Start(() => Task.Run(() =>
        {
            var all = new List<ModEntry>();
            foreach (var (key, name) in modsToScan)
            {
                token.ThrowIfCancellationRequested();
                if (key != Path.GetFileName(key)) continue;
                var path = Path.Combine(root, key);
                if (!File.Exists(Path.Combine(path, "meta.json"))) continue;
                var addedUtc = added.TryGetValue(key, out var when) ? when : Directory.GetCreationTimeUtc(path);
                all.Add(new ModEntry(name, path, key, addedUtc));
            }

            var sorted = all.OrderBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var emotes = new List<ModEntry>();
            var statuses = new Dictionary<string, SavedModStatus>(StringComparer.OrdinalIgnoreCase);
            var listings = new Dictionary<string, SavedModListing>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in sorted)
            {
                token.ThrowIfCancellationRequested();
                if (emoteModIndex.ContainsEmote(mod.Directory, forceRecheck, token)) emotes.Add(mod);
                try
                {
                    if (backups.Listing(mod, token, force: forceRecheck) is { } listing)
                    {
                        statuses[mod.Key] = listing.Status;
                        listings[mod.Key] = listing;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                    or InvalidOperationException or ArgumentException)
                { log.Debug(ex,"A saved mod review could not be listed; continuing with the other mods"); }
            }
            return new BrowserSnapshot(CreateList(sorted), CreateList(emotes.ToArray()), statuses, root, listings);
        }, token));
        browserLoad = new(work, updatedKeys?.ToArray());
    }

    private static BrowserList CreateList(ModEntry[] mods)
    {
        var recent = mods.OrderByDescending(mod => mod.AddedUtc).Take(2).ToArray();
        return new(mods, recent, mods.Except(recent).ToArray());
    }

    private void FinishBrowserLoad()
    {
        var showingBrowser = visible && !docked && !settingsOpen && !helpOpen && screen == Screen.Browse;
        if (!showingBrowser) browserScanShownAt = browserScanSmileAt = browserListRevealedAt = null;
        if (browserLoad is not { Work.IsCompleted: true } load) return;
        var showAnimation = showingBrowser && load.UpdatedKeys is null;
        var now = ImGui.GetTime();
        if (showAnimation && load.Work.IsCompletedSuccessfully)
        {
            if (browserScanShownAt is not { } shownAt) return;
            browserScanSmileAt ??= Math.Max(now, shownAt + browserScanMinimum - BrowserScanSmileSeconds);
            if (now < browserScanSmileAt.Value + BrowserScanSmileSeconds) return;
        }

        browserLoad = null;
        try
        {
            var result = load.Work.GetAwaiter().GetResult();
            if (load.UpdatedKeys is { } updatedKeys)
                MergeNewMods(result, updatedKeys, showingBrowser);
            else
            {
                browser = result;
                browserListRevealedAt = showAnimation ? now : null;
                if (screen == Screen.Browse) MarkDockOperationComplete();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (load.UpdatedKeys is not null) log.Debug(ex, "LalaLabs could not scan newly installed mods");
            else if (screen == Screen.Browse) Fail(ex);
            else LogOperationFailure(ex, "LalaLabs could not refresh the mod list");
        }
    }

    private void MergeNewMods(BrowserSnapshot result, string[] updatedKeys, bool showingBrowser)
    {
        if (!string.Equals(browser.Root, result.Root, StringComparison.OrdinalIgnoreCase)) return;
        var keys = updatedKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        BrowserList Merge(BrowserList current, BrowserList incoming) => CreateList(current.Mods
            .Where(mod => !keys.Contains(mod.Key)).Concat(incoming.Mods)
            .OrderBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        foreach (var key in keys) browser.SavedStatuses.Remove(key);
        foreach (var (key, status) in result.SavedStatuses) browser.SavedStatuses[key] = status;
        var listings = browser.Listings ?? new(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys) listings.Remove(key);
        foreach (var pair in result.Listings ?? []) listings[pair.Key] = pair.Value;
        browser = new(Merge(browser.All, result.All), Merge(browser.Emotes, result.Emotes), browser.SavedStatuses, result.Root, listings);

        if (!showingBrowser) return;
        var eligible = emoteModsOnly ? result.Emotes.Mods : result.All.Mods;
        var hiddenCount = result.All.Mods.Length - eligible.Count(MatchesModSearch);
        if (hiddenCount > 0)
            Notify(hiddenCount == 1 ? "A new mod is hidden by your search or filters."
                : "Some new mods are hidden by your search or filters.");
    }

    private bool MatchesModSearch(ModEntry mod) => mod.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || mod.Key.Contains(search, StringComparison.OrdinalIgnoreCase);

    private void DrawBrowse()
    {
        var scale = Scale;
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 16 * scale);
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var backSize = new Vector2(22, 26) * scale;
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##back-home", backSize); }
        finally { ImGui.PopStyleColor(); }
        var backHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.ChevronLeft, start + backSize / 2, backHovered || ImGui.IsItemFocused() ? Accent : BrowserIcon);
        if (back)
        {
            screen = Screen.Welcome;
            notice = "";
            notification = null;
            return;
        }
        if (backHovered) ShowTooltip("Back to home");

        using (fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(start + new Vector2(27 * scale, (backSize.Y - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted("Choose a mod");
        }
        var headingEnd = ImGui.GetCursorScreenPos();

        var filterChanged = DrawEmoteFilter(start, width);
        ImGui.SetCursorScreenPos(start + new Vector2(width - 26 * scale, 0));
        ImGui.BeginDisabled(browserLoad is not null || PenumbraStatus != Readiness.Ready);
        bool refresh;
        try { refresh = ImGui.InvisibleButton("Refresh mods##refresh", new Vector2(26 * scale)); }
        finally { ImGui.EndDisabled(); }
        var refreshHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.Sync, start + new Vector2(width - 13 * scale, 13 * scale), refreshHovered ? Accent : BrowserIcon);
        if (refreshHovered) ShowTooltip("Refresh Penumbra mods");
        if (refresh) Run(() => Browse(forceRecheck: true));
        ImGui.SetCursorScreenPos(new Vector2(start.X, headingEnd.Y + 9 * scale));

        var resetScroll = focusSearch || filterChanged;
        if (DrawModSearch()) resetScroll = true;
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 9 * scale);
        if (DrawModToolbar()) resetScroll = true;

        var list = BeginPageScroll("mod-list", multiSelectMods ? Math.Max(40 * scale, ImGui.GetContentRegionAvail().Y - 70 * scale) : 0);
        var reveal = browserListRevealedAt is { } revealedAt
            ? (float)Math.Clamp((ImGui.GetTime() - revealedAt) / BrowserRevealSeconds, 0, 1) : 1;
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * reveal);
        try
        {
            if (!list) return;
            if (resetScroll) ImGui.SetScrollY(0);
            if (browserLoad is { UpdatedKeys: null })
            {
                ImGui.SetScrollY(0);
                DrawBrowserScanner();
                return;
            }
            var source = browseConvertedOnly ? ConvertedModList() : emoteModsOnly ? browser.Emotes : browser.All;
            var (mods, recentMods, remaining) = source;
            if (mods.Length == 0)
            {
                var message = browseConvertedOnly ? "No converted mods found" : emoteModsOnly && browser.All.Mods.Length > 0 ? "No emote mods found" : "No Penumbra mods found";
                ImGui.TextColored(Muted, message);
                return;
            }
            if (search.Length > 0)
            {
                if (!ReferenceEquals(searchSource, source) || previousSearch != search)
                {
                    searchResults = mods.Where(MatchesModSearch).ToArray();
                    searchSource = source;
                    previousSearch = search;
                }
                if (searchResults.Length == 0) ImGui.TextColored(Muted, "No matching mods");
                else
                {
                    DrawModRows(searchResults);
                }
                return;
            }

            if (browseConvertedOnly)
            {
                DrawModRows(mods);
                return;
            }

            for (var index = 0; index < recentMods.Length; index++)
                if (DrawModRow(recentMods[index], featured: index == 0)) return;

            if (mods.Length <= recentMods.Length) return;
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 14 * scale);
            BrowseSection("All mods");
            DrawModRows(remaining);
        }
        finally
        {
            ImGui.PopStyleVar();
            EndPageScroll();
            DrawMultiSelectActions();
        }
    }

    private void DrawBrowserScanner()
    {
        var now = ImGui.GetTime();
        browserScanShownAt ??= now;
        var smiling = browserScanSmileAt is { } smileAt && now >= smileAt;
        const float mascotSize = .82f;
        var scale = Scale;
        var room = ImGui.GetContentRegionAvail();
        ImGui.Dummy(new Vector2(0, MathF.Max(10 * scale, (room.Y - 164 * scale) * .42f)));
        var origin = ImGui.GetCursorScreenPos() + new Vector2(ImGui.GetContentRegionAvail().X / 2, 0);
        DrawMascot(smiling ? MascotExpression.FolderScanned : MascotExpression.ScanningFolder, mascotSize);

        var artScale = scale * mascotSize;
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * artScale;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(At(22, 103), At(43, 113), Tint(.25f, .49f, .44f), 3 * artScale);
        draw.AddRectFilled(At(21, 108), At(69, 132), Tint(.22f, .40f, .36f), 4 * artScale);
        draw.AddRectFilled(At(21, 113), At(69, 132), Tint(.14f, .31f, .28f), 4 * artScale);
        draw.AddRect(At(21, 113), At(69, 132), Tint(.39f, .65f, .58f), 4 * artScale);
        if (smiling)
        {
            draw.AddLine(At(40, 122), At(44, 126), ImGui.GetColorU32(Accent), 2 * artScale);
            draw.AddLine(At(44, 126), At(51, 119), ImGui.GetColorU32(Accent), 2 * artScale);
        }
        else
        {
            var phase = (float)((now - browserScanShownAt.Value) % 1.4 / 1.4);
            var scanX = 25 + 40 * (.5f - .5f * MathF.Cos(phase * MathF.Tau));
            draw.AddRectFilled(At(scanX - 4, 115), At(scanX + 4, 130), Tint(.52f, .94f, .80f, .12f), 3 * artScale);
            draw.AddLine(At(scanX, 116), At(scanX, 129), Tint(.58f, .97f, .84f, .8f), 1.25f * artScale);
        }
        Center("Checking Penumbra mods…", Muted);
    }

    private void DrawModRows(ModEntry[] mods)
    {
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(mods.Length);
            while (clipper.Step())
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    if (DrawModRow(mods[i])) return;
        }
        finally { clipper.Destroy(); }
    }

    private bool DrawEmoteFilter(Vector2 start, float width)
    {
        const string label = "Emote mods only";
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var padding = new Vector2(3, 2) * scale;
        var height = ImGui.GetTextLineHeight() + padding.Y * 2;
        var checkboxWidth = ImGui.CalcTextSize(label).X + height + ImGui.GetStyle().ItemInnerSpacing.X;
        ImGui.SetCursorScreenPos(start + new Vector2(width - 34 * scale - checkboxWidth, (26 * scale - height) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, padding);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent);
        try { return ImGui.Checkbox(label, ref emoteModsOnly); }
        finally
        {
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }
    }

    private bool DrawModSearch()
    {
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var height = 42 * scale;
        if (focusSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusSearch = false;
        }

        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(38 * scale, MathF.Max(0, (height - ImGui.GetFontSize()) / 2)));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ThemeColor(.078f, .137f, .157f));
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, BrowserIcon);
        ImGui.PushStyleColor(ImGuiCol.Border, ThemeColor(.22f, .34f, .37f));
        bool changed;
        try
        {
            ImGui.SetNextItemWidth(-1);
            changed = ImGui.InputTextWithHint("##search", "Search your Penumbra mods", ref search, 512);
        }
        finally
        {
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar(3);
        }
        DrawGlyph(FontAwesomeIcon.Search, start + new Vector2(19 * scale, height / 2), BrowserIcon);
        return changed;
    }

    private void BrowseSection(string label, FontAwesomeIcon? icon = null)
    {
        using var font = fonts?.Small.Push();
        if (icon is { } glyph)
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 4 * Scale);
            var start = ImGui.GetCursorScreenPos();
            var textCenter = ImGui.GetTextLineHeight() / 2 - Scale;
            DrawGlyph(glyph, start + new Vector2(8 * Scale, textCenter), BrowserIcon);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 23 * Scale);
        }
        ImGui.TextColored(ThemeColor(.68f, .79f, .80f), label);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 1 * Scale);
    }

    private bool DrawModRow(ModEntry mod, bool featured = false)
    {
        var scale = Scale;
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, (browseConvertedOnly ? 57 : 42) * scale);
        var max = min + size;
        var canRestore = !multiSelectMods && browser.Listings?.GetValueOrDefault(mod.Key)?.BackupAvailable == true;
        ImGui.PushID(mod.Key);
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Vector4.Zero);
        bool clicked;
        ImGui.BeginDisabled(PenumbraStatus != Readiness.Ready);
        try { clicked = ImGui.Selectable("##mod", false, ImGuiSelectableFlags.None,
            canRestore ? size - new Vector2(68 * scale, 0) : size); }
        finally
        {
            ImGui.EndDisabled();
            ImGui.PopStyleColor(3);
            ImGui.PopID();
        }

        if (ImGui.IsRectVisible(min, max))
        {
            var draw = ImGui.GetWindowDrawList();
            var focused = ImGui.IsItemFocused() || ImGui.IsItemHovered();
            if (featured || focused)
            {
                draw.AddRectFilled(min, max, focused ? Tint(.13f, .28f, .25f) : Tint(.10f, .22f, .20f), 8 * scale);
                draw.AddRect(min, max, focused ? Tint(.33f, .61f, .52f) : Tint(.24f, .45f, .39f), 8 * scale);
            }

            var middle = min.Y + size.Y / 2;
            SavedModStatus? status = browser.SavedStatuses.TryGetValue(mod.Key, out var saved) ? saved : null;
            DrawGlyph(status.HasValue ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.Folder,
                new Vector2(min.X + 18 * scale, middle), BrowserIcon);
            if (multiSelectMods)
            {
                var center = new Vector2(max.X - 17 * scale, middle);
                var half = new Vector2(8 * scale);
                draw.AddRect(center - half, center + half, ImGui.GetColorU32(Accent), 3 * scale);
                if (selectedMods.ContainsKey(mod.Key)) DrawGlyph(FontAwesomeIcon.Check, center, Accent);
            }
            else DrawGlyph(FontAwesomeIcon.ChevronRight, new Vector2(max.X - 17 * scale, middle), BrowserIcon);
            var label = browseConvertedOnly ? mod.Name : status switch
            {
                SavedModStatus.Converted => $"{mod.Name}  ·  Converted",
                SavedModStatus.ExistingSupport => $"{mod.Name}  ·  Existing support",
                _ => mod.Name,
            };
            var display = FitSingleLine(label, size.X - (canRestore ? 108 : 74) * scale);
            var origin = SnapToPixel(new Vector2(min.X + 38 * scale, browseConvertedOnly ? min.Y + 7 * scale : middle - ImGui.GetFontSize() / 2));
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin, ImGui.GetColorU32(ImGuiCol.Text), display);
            if (display != label && ImGui.IsItemHovered()) ShowTooltip(label);
            if (browseConvertedOnly && browser.Listings?.GetValueOrDefault(mod.Key) is { } listing)
            {
                using var font = fonts?.Small.Push();
                var backup = listing.Changed ? "Mod files changed" : listing.BackupAvailable ? "Backup available" : "Backup cleared";
                draw.AddText(min + new Vector2(38, 31) * scale, ImGui.GetColorU32(listing.Changed ? Amber : Muted), backup);
                if (ImGui.IsItemHovered()) ShowTooltip(mod.Name + "\n" + (listing.Changed
                    ? "Mod files changed. Restoring will check for conflicts before changing any files."
                    : listing.BackupAvailable ? "Open this mod to review it, or use the restore button to restore its backup."
                    : "The original backup was cleared. This mod can be reviewed, but its original files cannot be restored."));
            }
        }

        if (canRestore)
        {
            var next = ImGui.GetCursorScreenPos();
            ImGui.PushID(mod.Key);
            ImGui.BeginDisabled(PenumbraStatus != Readiness.Ready || browserLoad is not null);
            try
            {
                // Separate hit areas: restore never also opens/scans the mod.
                ImGui.SetCursorScreenPos(new Vector2(max.X - 32 * scale, min.Y));
                clicked |= ImGui.InvisibleButton("##open-mod", new Vector2(32 * scale, size.Y));
                var start = new Vector2(max.X - 64 * scale, min.Y + (size.Y - 26 * scale) / 2);
                ImGui.SetCursorScreenPos(start);
                var restore = DrawReviewButton("##restore-mod", new Vector2(26 * scale));
                DrawGlyph(FontAwesomeIcon.UndoAlt, start + new Vector2(13 * scale), BrowserIcon);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ShowTooltip("Restore original mod");
                if (restore)
                {
                    Run(()=>OpenBackupManager(mod));
                }
            }
            finally { ImGui.EndDisabled(); ImGui.PopID(); ImGui.SetCursorScreenPos(next); }
        }

        if (clicked && multiSelectMods)
        {
            if (!selectedMods.Remove(mod.Key)) selectedMods[mod.Key] = mod;
        }
        else if (clicked) Run(() => Choose(mod));
        return clicked && !multiSelectMods;
    }

    private static string FitSingleLine(string label, float width)
    {
        if (ImGui.CalcTextSize(label).X <= width) return label;
        var budget = width - ImGui.CalcTextSize("…").X;
        if (budget <= 0) return "";
        var offsets = StringInfo.ParseCombiningCharacters(label);
        var lo = 0;
        var hi = offsets.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(label[..offsets[mid]]).X <= budget) lo = mid;
            else hi = mid - 1;
        }
        return label[..offsets[lo]] + "…";
    }
}
