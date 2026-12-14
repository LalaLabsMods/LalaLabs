using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly DetachedWindowCorners detachedCorners=new();

    private unsafe void UpdateDetachedCorners(float scale)
    {
        var viewport=ImGui.GetWindowViewport();
        var position=ImGui.GetWindowPos();var size=ImGui.GetWindowSize();
        // The game HWND and any viewport larger than our own window are shared
        // surfaces. Never clip those, even if LalaLabs is drawn inside them.
        if(viewport.IsNull || viewport.ID==ImGui.GetMainViewport().ID
            || (viewport.Flags&ImGuiViewportFlags.OwnedByApp)!=0
            || (viewport.Flags&ImGuiViewportFlags.IsPlatformWindow)==0
            || (viewport.Flags&ImGuiViewportFlags.NoDecoration)==0
            || Vector2.DistanceSquared(viewport.Pos,position)>1
            || Vector2.DistanceSquared(viewport.Size,size)>1)
        {detachedCorners.Clear();return;}
        detachedCorners.Update((nint)viewport.PlatformHandleRaw,(int)MathF.Round(size.X),(int)MathF.Round(size.Y),(int)MathF.Round(14*scale));
    }
}
