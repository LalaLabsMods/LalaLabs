using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly string windowSizePath;
    private WindowSizeSettings savedWindowSize = new();
    private WindowSizeSettings observedWindowSize = new();
    private bool initialWindowSizeApplied;
    private double windowSizeChangedAt;
    private Task? windowSizeWrite;

    private void LoadWindowSize()
    {
        try { savedWindowSize = WindowSizeSettings.Load(windowSizePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { log.Warning(ex, "LalaLabs could not read the saved window size"); }
        observedWindowSize = savedWindowSize;
    }

    private void TrackWindowSize(float scale)
    {
        if (screen == Screen.Introduction) return;
        if (windowSizeWrite is { IsCompleted: true } completed)
        {
            windowSizeWrite = null;
            try { completed.GetAwaiter().GetResult(); }
            catch (Exception ex) { log.Warning(ex, "LalaLabs could not save the window size"); }
        }
        var size = ImGui.GetWindowSize() / scale;
        var current = WindowSizeSettings.Clamp(MathF.Round(size.X), MathF.Round(size.Y));
        if (current != observedWindowSize)
        {
            observedWindowSize = current;
            windowSizeChangedAt = ImGui.GetTime();
        }
        if (current == savedWindowSize || windowSizeWrite is not null || ImGui.IsMouseDown(ImGuiMouseButton.Left)
            || ImGui.GetTime() - windowSizeChangedAt < .4) return;
        savedWindowSize = current;
        windowSizeWrite = backgroundWork.Start(() => Task.Run(() => current.Save(windowSizePath)));
    }
}
