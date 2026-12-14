using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool reviewFiltersOpen;
    private int ReviewFilterCount => ReviewFilters.ExclusionCount(reviewStatusFilters.Count, ReviewFilters.AllStatuses.Length)
        + ReviewFilters.ExclusionCount(reviewTypeFilters.Count, ReviewFilters.AllTypes.Length) + reviewEmoteFilters.Count;

    private static string ReviewEmoteFilterName(ReviewEmoteKey emote) => emote.Name.StartsWith("Lip sync · ", StringComparison.Ordinal)
        ? emote.Name[11..] : emote.Name;

    private static string ReviewEmoteFilterKey(ReviewEmoteKey emote) => emote.Id is { } id ? $"emote:{id}"
        : $"{ReviewEmoteFilterName(emote)}|{emote.Command}";

    private void ClearReviewFilters()
    {
        reviewStatusFilters.Clear(); reviewTypeFilters.Clear(); reviewEmoteFilters.Clear();
        reviewStatusFilters.UnionWith(ReviewFilters.AllStatuses);
        reviewTypeFilters.UnionWith(ReviewFilters.AllTypes);
        reviewEmoteSearch = "";
        reviewFilterRevision++;
    }

    private void DrawReviewFilterPopup(Vector2 window, Vector2 size, bool focus)
    {
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { reviewFiltersOpen = false; return; }
        var summary = renderingSummary;
        var scale = Scale;
        var panelSize = new Vector2(MathF.Min(354 * scale, size.X - 24 * scale), MathF.Min(540 * scale, size.Y - 40 * scale));
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var padding = 15 * scale;
        var width = panelSize.X - padding * 2;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Filter animations");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 44 * scale));
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, "Uncheck to hide; an empty section shows all.");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 69 * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, PageScrollbarWidth);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, ThemeColor(.12f, .20f, .26f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ThemeColor(.18f, .30f, .37f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ThemeColor(.22f, .36f, .43f));
        ImGui.PushStyleColor(ImGuiCol.Border, ThemeColor(.38f, .55f, .64f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, BrowserIcon);
        var body = ImGui.BeginChild("review-filter-body", new Vector2(width, panelSize.Y - 126 * scale));
        try
        {
            if (!body) return;
            void Choices<T>(string id, (T Value, string Label)[] choices, HashSet<T> selected) where T : struct, Enum
            {
                if (!ImGui.BeginTable(id, 2)) return;
                try
                {
                    foreach (var (value, label) in choices)
                    {
                        ImGui.TableNextColumn();
                        var enabled = selected.Contains(value);
                        if (!ImGui.Checkbox(label, ref enabled)) continue;
                        if (enabled) selected.Add(value); else selected.Remove(value);
                        reviewFilterRevision++;
                    }
                }
                finally { ImGui.EndTable(); }
            }
            using (fonts?.Action.Push()) ImGui.TextUnformatted("Test status");
            Choices("review-statuses", new[] { (ReviewStatusFilter.Working, "Working"), (ReviewStatusFilter.Failed, "Failed"),
                (ReviewStatusFilter.Untested, "Untested"), (ReviewStatusFilter.Skipped, "Skipped") }, reviewStatusFilters);
            PadPlan(8); ImGui.Separator(); PadPlan(8);
            using (fonts?.Action.Push()) ImGui.TextUnformatted("Animation type");
            Choices("review-types", new[] { (ReviewTypeFilter.Emotes, "Emotes"), (ReviewTypeFilter.IdlesPoses, "Idles / Poses"),
                (ReviewTypeFilter.WalkRun, "Walk / Run"), (ReviewTypeFilter.Expressions, "Expressions"),
                (ReviewTypeFilter.LipSyncs, "Lip Syncs") }, reviewTypeFilters);
            PadPlan(8); ImGui.Separator(); PadPlan(8);
            using (fonts?.Action.Push()) ImGui.TextUnformatted("Affected emote");
            ImGui.SetNextItemWidth(-1);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 7) * scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6 * scale);
            try { ImGui.InputTextWithHint("##emote-filter-search", "Search this mod’s emotes", ref reviewEmoteSearch, 256); }
            finally { ImGui.PopStyleVar(2); }
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, PageScrollbarWidth);
            var opened = ImGui.BeginChild("review-emote-choices", new Vector2(0, MathF.Max(64 * scale, ImGui.GetContentRegionAvail().Y)));
            try
            {
                if (!opened || summary is null) return;
                var matches = 0;
                foreach (var emote in summary.Groups.Select(g => g.Emote).DistinctBy(ReviewEmoteFilterKey)
                    .OrderBy(ReviewEmoteFilterName, StringComparer.OrdinalIgnoreCase))
                {
                    var label = ReviewEmoteFilterName(emote);
                    if (!label.Contains(reviewEmoteSearch.Trim(), StringComparison.OrdinalIgnoreCase)
                        && !emote.Command.Contains(reviewEmoteSearch.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    matches++;
                    var key = ReviewEmoteFilterKey(emote);
                    var enabled = reviewEmoteFilters.Contains(key);
                    ImGui.PushID(key);
                    try
                    {
                        if (ImGui.Checkbox(FitSingleLine(label, ImGui.GetContentRegionAvail().X - 27 * Scale) + "##choice", ref enabled))
                        {
                            if (enabled) reviewEmoteFilters.Add(key); else reviewEmoteFilters.Remove(key);
                            reviewFilterRevision++;
                        }
                        if (ImGui.IsItemHovered()) ShowTooltip(label);
                    }
                    finally { ImGui.PopID(); }
                }
                if (matches == 0) ImGui.TextColored(Muted, "No matching emotes.");
            }
            finally { ImGui.EndChild(); ImGui.PopStyleVar(); }
        }
        finally { ImGui.EndChild(); ImGui.PopStyleColor(6); ImGui.PopStyleVar(3); }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, panelSize.Y - 49 * scale));
        var clearWidth = (width - 8 * scale) * .46f;
        if (DrawReviewButton("Clear filters", new Vector2(clearWidth, 34 * scale)))
        {
            ClearReviewFilters(); reviewSearch = "";
        }
        ImGui.SameLine(0, 8 * scale);
        if (Primary("Done", new Vector2(width - clearWidth - 8 * scale, 34 * scale), out _)) reviewFiltersOpen = false;
    }
}
