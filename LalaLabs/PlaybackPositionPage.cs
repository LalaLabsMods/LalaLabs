using System.Numerics;
using Dalamud.Bindings.ImGui;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawPlaybackPosition(Vector2 row, float width)
    {
        var view = playback.PositionView;
        if (!view.Visible || width <= 0) return;
        var scale = Scale;
        var left = SnapToPixel(row + new Vector2(0, -6 * scale));
        var right = left + new Vector2(width, 0);
        var draw = ImGui.GetWindowDrawList();
        draw.AddLine(left, right, ImGui.GetColorU32(ThemeColor(.26f, .36f, .46f)), 2 * scale);
        var now = Playback.PositionClock;
        if (view.Position(now) is { } fraction)
        {
            var marker = left + new Vector2(width * (float)fraction, 0);
            draw.AddLine(left, marker, ImGui.GetColorU32(Accent), 2 * scale);
            draw.AddCircleFilled(marker, 2 * scale, ImGui.GetColorU32(Accent));
        }
        // The hit area occupies the existing gap only; feedback row height and
        // controls remain unchanged. No drag/speed/pause behavior is introduced.
        if (!PromptOpen && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(left - new Vector2(0, 4 * scale), right + new Vector2(0, 4 * scale)))
        {
            var reason = playback.SeekUnavailableReason;
            ShowTooltip(view.Tooltip(now) + "\n" + (reason ?? "Click to jump the body animation and continue playing.\nMusic, facial animations and effects may go out of sync. Re-test to restart normally."));
            if (reason is null)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    var seekFraction = Math.Clamp((ImGui.GetMousePos().X - left.X) / width, 0, 1);
                    _ = backgroundWork.Start(async () =>
                    {
                        try { await playback.SeekPosition(seekFraction); }
                        catch (OperationCanceledException) { }
                        catch (UserNoticeException ex)
                        { await framework.RunOnTick(() => { if (!stopping) Notify(ex.Message); }, cancellationToken: lifetime.Token); }
                    });
                }
            }
        }
    }
}
