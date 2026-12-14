using LalaTrainer.Core;

namespace LalaLabs;

internal static class AnimationSeekPolicy
{
    internal static string? Reason(ModSession session, AnimationCase[] animations)
    {
        // This is a body-position tool, not a synchronized performance player.
        // Optional music/faces/effects elsewhere in a mod are not a reason to
        // refuse a verified body control. The UI explains the synchronization limit.
        return animations.Any(a => a.TargetKeys.Any(k => k.Replace('\\', '/').Contains("/animation/a", StringComparison.OrdinalIgnoreCase)))
            ? null : "Seeking requires a connected body animation. Test the dance directly.";
    }
}
