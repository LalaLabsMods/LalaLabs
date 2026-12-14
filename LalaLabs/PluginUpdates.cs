using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly PluginUpdateMonitor pluginUpdates;

    private void DrawPluginUpdateButton(Vector2 position, Vector2 size, bool compact = false)
    {
        if (pluginUpdates.AvailableVersion is not { } version) return;
        ImGui.SetCursorScreenPos(position);
        var clicked = ImGui.InvisibleButton("##lalalabs-update", size);
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var colour = new Vector4(.4f, 1, .67f, 1);
        var center = position + size / 2;
        var pulse = .75f + .25f * MathF.Sin((float)ImGui.GetTime() * 2);
        draw.AddRectFilled(position, position + size, ImGui.GetColorU32(colour with { W = hovered ? .20f : .08f }), 6 * Scale);
        draw.AddCircleFilled(center, Math.Min(size.X, size.Y) * .48f,
            ImGui.GetColorU32(colour with { W = .07f * pulse }), 24);
        DrawGlyph(FontAwesomeIcon.ArrowCircleUp, center, colour);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var text = $"LalaLabs {version} is available.\nOpen Dalamud to update.";
            if (compact)
            {
                // The dock has no full-window tooltip overlay.
                ImGui.PushStyleColor(ImGuiCol.PopupBg, ThemeColor(.10f, .17f, .19f));
                try
                {
                    ImGui.BeginTooltip();
                    try { ImGui.TextUnformatted(text); }
                    finally { ImGui.EndTooltip(); }
                }
                finally { ImGui.PopStyleColor(); }
            }
            else ShowTooltip(text);
        }
        if (clicked) pi.OpenPluginInstallerTo(searchText: "LalaLabs");
    }
}
