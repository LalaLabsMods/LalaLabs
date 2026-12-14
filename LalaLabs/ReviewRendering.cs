using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private ReviewSummary? renderingSummary;
    private readonly Dictionary<Review, ReviewRelations> reviewRelations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ReviewEmoteKey, float> reviewCardHeights = [];
    private readonly Dictionary<ReviewTest, float> reviewRowHeights = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ReviewEmoteKey, (bool Vfx, bool Nofflebones, bool Ivcs)> reviewCardFacts = [];
    private (ReviewEmoteKey Emote, ReviewTest[] Tests)[]? renderingGroups;
    private (ReviewEmoteKey Emote, ReviewTest[] Tests)[] actionableReviewGroups = [];
    private (ReviewEmoteKey Emote, ReviewTest Test)[] unavailableReviewTests = [];
    private EmoteDisplay[] reviewUnlockEmotes = [];
    private double reviewUnlockCheckedAt = double.NegativeInfinity;
    private bool reviewHasLockedEmotes;
    private (float Width, float Scale, float FontSize, int Revision, ReviewTest? Active, string? Note) reviewLayout;
    private int reviewLayoutRevision;

    private ReviewRelations Relations(Review current)
    {
        if (!reviewRelations.TryGetValue(current, out var relations)) reviewRelations[current] = relations = new(current);
        return relations;
    }

    private void PrepareReviewSnapshot(ReviewSummary? summary)
    {
        if (ReferenceEquals(renderingSummary, summary)) return;
        ClearReviewRendering();
        renderingSummary = summary;
        reviewUnlockEmotes = summary?.Groups.Where(group => group.Emote.Id is not null
                && group.Tests.Any(test => test.CanTest || test.IsTested))
            .Select(group => Label(group.Tests[0].Animations[0])).DistinctBy(emote => emote.Emote?.RowId).ToArray() ?? [];
    }

    private bool ReviewHasLockedEmotes()
    {
        var now = ImGui.GetTime();
        if (now - reviewUnlockCheckedAt >= 1)
        {
            reviewUnlockCheckedAt = now;
            reviewHasLockedEmotes = reviewUnlockEmotes.Any(emote => !playback.IsUnlocked(emote));
        }
        return reviewHasLockedEmotes;
    }

    private void PrepareReviewLayout((ReviewEmoteKey Emote, ReviewTest[] Tests)[] groups)
    {
        var sourceChanged = !ReferenceEquals(renderingGroups, groups);
        if (sourceChanged)
        {
            renderingGroups = groups;
            unavailableReviewTests = groups.SelectMany(group => group.Tests.Where(test => test.AutomaticallyUnavailable)
                .Select(test => (group.Emote, test))).ToArray();
            actionableReviewGroups = groups.Select(group => (group.Emote,
                Tests: group.Tests.Where(test => !test.AutomaticallyUnavailable).ToArray())).Where(group => group.Tests.Length > 0).ToArray();
            reviewCardFacts.Clear();
            foreach (var (emote, tests) in actionableReviewGroups)
            {
                var animations = tests.SelectMany(test => test.Animations);
                var trials = animations.SelectMany(animation => animation.PapTrials ?? []);
                reviewCardFacts[emote] = (animations.Any(animation => animation.VfxDetected),
                    trials.Any(trial => trial.Inspection == AutomaticConversion.NofflebonesInspection),
                    trials.Any(trial => trial.Method is "YasStrip" or "YasStripAndSort"));
            }
        }
        var layout = (ImGui.GetContentRegionAvail().X, Scale, ImGui.GetFontSize(), reviewLayoutRevision, activeReviewTest, reviewPlaybackNote);
        if (sourceChanged || layout != reviewLayout)
        {
            reviewLayout = layout;
            reviewCardHeights.Clear();
            reviewRowHeights.Clear();
        }
    }

    private static bool SkipMeasuredReviewItem<TKey>(Dictionary<TKey, float> heights, TKey key) where TKey : notnull
    {
        if (!heights.TryGetValue(key, out var height)) return false;
        var draw = ImGui.GetWindowDrawList();
        var y = ImGui.GetCursorScreenPos().Y;
        var overscan = 64 * Scale;
        if (y + height >= draw.GetClipRectMin().Y - overscan && y <= draw.GetClipRectMax().Y + overscan) return false;
        // The stored distance already includes ItemSpacing. Dummy adds its own.
        ImGui.Dummy(new Vector2(0, Math.Max(0, height - ImGui.GetStyle().ItemSpacing.Y)));
        return true;
    }

    private void ClearReviewRendering()
    {
        renderingSummary = null;
        renderingGroups = null;
        actionableReviewGroups = [];
        unavailableReviewTests = [];
        reviewUnlockEmotes = [];
        reviewUnlockCheckedAt = double.NegativeInfinity;
        reviewLayout = default;
        filteredReviewSource = null;
        filteredReviewGroups = [];
        reviewRelations.Clear();
        reviewCardHeights.Clear();
        reviewRowHeights.Clear();
        reviewCardFacts.Clear();
        disableAvailability.Clear();
    }
}
