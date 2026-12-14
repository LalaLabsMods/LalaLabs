using System.Numerics;

namespace LalaLabs;

// Logical pixels within the page, excluding the application's header and footer.
internal sealed record IntroductionLayout(float Width, float Height, float ButtonTop, float HeadingTop, float SubtitleTop,
    float FeaturesTop, float RowHeight, float DotsTop, float HeroTop, float HeroHeight)
{
    internal static IntroductionLayout Fit(float width, float height)
    {
        // Like the homepage, centre a compact composition in taller windows.
        var contentHeight = Math.Min(height, 450);
        var offset = (height - contentHeight) / 2;
        var buttonTop = offset + contentHeight - 50;
        var dotsTop = buttonTop - 24;
        var featuresTop = dotsTop - 94;
        var subtitleTop = featuresTop - 23;
        var headingTop = subtitleTop - 48;
        var heroTop = offset + 4;
        return new(width, height, buttonTop, headingTop, subtitleTop, featuresTop, 42, dotsTop,
            heroTop, Math.Max(1, headingTop - heroTop - 8));
    }
    internal Vector2 FeaturePosition(int index) => new(0, FeaturesTop + index * (RowHeight + 4));
    internal float GenderCardsTop => FeaturesTop + 18;
    internal float GenderCardsHeight => ButtonTop - 26 - GenderCardsTop;
    internal float ChoiceNoteTop => ButtonTop - 18;
}
