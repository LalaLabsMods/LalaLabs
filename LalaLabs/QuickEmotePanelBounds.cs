using System.Numerics;

namespace LalaLabs;

internal readonly record struct QuickEmotePanelBounds(Vector2 Min,Vector2 Max)
{
    internal Vector2 Size=>Vector2.Max(Vector2.Zero,Max-Min);
    internal static QuickEmotePanelBounds Beside(Vector2 work,Vector2 size,Vector2 dock,Vector2 dockSize,DockEdge edge,float gap)
    {
        var min=work;var max=work+size;
        switch(edge)
        {
            case DockEdge.Left:min.X=Math.Clamp(dock.X+dockSize.X+gap,min.X,max.X);break;
            case DockEdge.Right:max.X=Math.Clamp(dock.X-gap,min.X,max.X);break;
            case DockEdge.Top:min.Y=Math.Clamp(dock.Y+dockSize.Y+gap,min.Y,max.Y);break;
            case DockEdge.Bottom:max.Y=Math.Clamp(dock.Y-gap,min.Y,max.Y);break;
        }
        return new(min,max);
    }
    internal Vector2 Anchor(Vector2 preferred,float maxWidth,float maxHeight)=>new(
        Math.Clamp(preferred.X,Min.X+Math.Min(maxWidth,Size.X),Max.X),
        Math.Clamp(preferred.Y,Min.Y,Math.Max(Min.Y,Max.Y-maxHeight)));
}
