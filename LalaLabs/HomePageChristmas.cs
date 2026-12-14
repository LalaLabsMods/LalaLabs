using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool drawingChristmasHome;

    // The regular DrawHome and DrawMascotPlatform remain the off-season renderers.
    // PageRendering selects this seasonal wrapper only while the Christmas switch is on.
    private void DrawChristmasHome()
    {
        drawingChristmasHome = true;
        try
        {
            ChristmasHomepageArt.DrawBackdrop(ImGui.GetWindowPos(), ImGui.GetWindowSize(), Scale, ImGui.GetTime());
            DrawHome();
        }
        finally { drawingChristmasHome = false; }
    }
}
