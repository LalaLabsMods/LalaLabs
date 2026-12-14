using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly Dictionary<string, bool> pageScrollOverflow = new();
    private readonly Stack<string> pageScrollStack = new();
    // ImGui insets the thumb within this track; 14 gives a roughly 10px thumb.
    private static float PageScrollbarWidth => 14 * Scale;

    // Pages with a fixed action area let their inner list own scrolling. Give
    // that list room to draw in the gutter without narrowing its content.
    private bool BeginPageFrame(string id, float height)
    {
        var extra = 12 * Scale;
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() - extra);
        // Window padding also shrinks ImGui's inner clipping rectangle. Keep it
        // zero here and set the content extent separately, so the gutter remains
        // available to the nested list's scrollbar as well as its hit target.
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.SetNextWindowContentSize(new Vector2(width + 5 * Scale, 0));
        var opened = ImGui.BeginChild(id, new Vector2(width + 2 * extra, height), false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.Indent(19 * Scale);
        return opened;
    }

    private static void EndPageFrame()
    {
        ImGui.Unindent(19 * Scale);
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    private bool BeginPageScroll(string id, float height, bool fullPage = false,
        ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        var padding = 1 * Scale;
        var width = ImGui.GetContentRegionAvail().X;
        // Both layouts put content at a 25px page margin and the scrollbar's
        // outer edge 10px from the window edge. Avoid large window padding:
        // it clips a nested scrollbar even when the child itself fits.
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (fullPage ? 6 * Scale : -padding));
        var visible = pageScrollOverflow.GetValueOrDefault(id);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padding, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, PageScrollbarWidth);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 7 * Scale);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, ThemeColor(.23f, .36f, .35f, visible ? 1 : 0));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, ThemeColor(.34f, .55f, .49f, visible ? 1 : 0));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, ThemeColor(.39f, .66f, .58f, visible ? 1 : 0));
        pageScrollStack.Push(id);
        var opened = ImGui.BeginChild(id, new Vector2(fullPage ? width + 2 * Scale : width + PageScrollbarWidth + padding * 2, height),
            false, (flags & ~ImGuiWindowFlags.NoScrollbar) | ImGuiWindowFlags.AlwaysUseWindowPadding
                | ImGuiWindowFlags.AlwaysVerticalScrollbar);
        // Scrollbars are drawn by BeginChild. Do not pass a hidden thumb on to
        // smaller nested lists when this page itself does not need scrolling.
        ImGui.PopStyleColor(4);
        return opened;
    }

    private void EndPageScroll()
    {
        pageScrollOverflow[pageScrollStack.Pop()] = ImGui.GetScrollMaxY() > 0;
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
    }
}
