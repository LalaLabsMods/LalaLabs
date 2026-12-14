using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record BatchMod(ModEntry Mod, Review Review, Conversion? Conversion = null);

// Keep each mod's session and local option/animation IDs independent throughout a batch.
internal sealed class ModReviewBatch
{
    private readonly Dictionary<TestOption, BatchMod> owners = new(ReferenceEqualityComparer.Instance);
    internal List<BatchMod> Items { get; }
    internal ModReviewBatch(IEnumerable<BatchMod> items)
    {
        Items = items.ToList();
        foreach (var item in Items)
            foreach (var option in item.Review.Session.Options) owners.Add(option, item);
    }
    internal BatchMod? Owner(TestOption option) => owners.GetValueOrDefault(option);
    internal bool Update(ModEntry mod, Review review)
    {
        var index = Items.FindIndex(item => string.Equals(item.Mod.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || ReferenceEquals(Items[index].Review, review)) return false;
        if (!string.Equals(review.Session.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The updated review belongs to a different mod folder.");
        foreach (var option in Items[index].Review.Session.Options) owners.Remove(option);
        Items[index] = Items[index] with { Review = review, Conversion = null };
        foreach (var option in review.Session.Options) owners.Add(option, Items[index]);
        return true;
    }
    internal void Remove(ModEntry mod)
    {
        var item = Items.FirstOrDefault(item => string.Equals(item.Mod.Directory, mod.Directory, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        foreach (var option in item.Review.Session.Options) owners.Remove(option);
        Items.Remove(item);
    }
}
