namespace LalaLabs;

// Logical content coordinates. The whole page owns scrolling; the bone list and
// actions grow with their content rather than forming separate fixed regions.
internal sealed record LivePoseLayout(float CardTop, float CardHeight, float RulesTop, float PanelTop,
    float PanelHeight, float ActionsTop, float Height)
{
    internal static LivePoseLayout Fit(float height, int step, bool message)
        => Fit(height, step, message ? 22 : 0);

    internal static LivePoseLayout Fit(float height, int step, float messageHeight, int bones = 0)
    {
        var cardHeight = step == 0 ? 106 : 58;
        const float cardTop = 108;
        var rulesTop = cardTop + cardHeight + 8;
        var panelTop = rulesTop + 26 + Math.Max(0, messageHeight);
        var actionsHeight = step == 2 ? 106 : step == 1 ? 88 : 76;
        var panelHeight = bones == 0 ? 100 : 33 + Math.Max(0, bones) * 30;
        var actionsTop = panelTop + panelHeight + 12;
        return new(cardTop, cardHeight, rulesTop, panelTop, panelHeight, actionsTop, Math.Max(height, actionsTop + actionsHeight + 6));
    }
}
