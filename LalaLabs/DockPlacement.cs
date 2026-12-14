using System.Numerics;

namespace LalaLabs;

internal enum DockEdge { Right, Left, Top, Bottom }

internal sealed record DockPlacement(DockEdge Edge, float Offset)
{
    public Vector2 Size(float scale, Vector2 viewportSize,bool showBot=true,bool quickEmotes=false) => Vector2.Min(viewportSize,
        (showBot ? Edge is DockEdge.Left or DockEdge.Right ? new Vector2(110, 76) : new Vector2(90, 98)
            : Edge is DockEdge.Left or DockEdge.Right ? new Vector2(60,quickEmotes?76:38) : new Vector2(quickEmotes?76:38,60)) * scale);

    public Vector2 Position(Vector2 viewport, Vector2 viewportSize, float scale,bool showBot=true,bool quickEmotes=false)
    {
        var travel = viewportSize - Size(scale, viewportSize,showBot,quickEmotes);
        var offset = Math.Clamp(Offset, 0, 1);
        return viewport + (Edge switch
        {
            DockEdge.Left => new Vector2(0, travel.Y * offset),
            DockEdge.Top => new Vector2(travel.X * offset, 0),
            DockEdge.Bottom => new Vector2(travel.X * offset, travel.Y),
            _ => new Vector2(travel.X, travel.Y * offset),
        });
    }

    public static DockPlacement AtPointer(Vector2 mouse, Vector2 viewport, Vector2 viewportSize, float scale,bool showBot=true,bool quickEmotes=false)
    {
        var point = Vector2.Clamp(mouse - viewport, Vector2.Zero, viewportSize);
        var right = viewportSize.X - point.X;
        var bottom = viewportSize.Y - point.Y;
        var edge = point.X <= right ? DockEdge.Left : DockEdge.Right;
        var verticalDistance = MathF.Min(point.X, right);
        if (MathF.Min(point.Y, bottom) < verticalDistance)
            edge = point.Y <= bottom ? DockEdge.Top : DockEdge.Bottom;

        var placement = new DockPlacement(edge, .5f);
        var size = placement.Size(scale, viewportSize,showBot,quickEmotes);
        var horizontal = edge is DockEdge.Top or DockEdge.Bottom;
        var travel = horizontal ? viewportSize.X - size.X : viewportSize.Y - size.Y;
        var position = horizontal ? point.X - size.X / 2 : point.Y - size.Y / 2;
        return travel > 0 ? placement with { Offset = Math.Clamp(position / travel, 0, 1) } : placement;
    }
}
