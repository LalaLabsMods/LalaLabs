using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawBotColourPicker(Vector2 window, Vector2 size, bool focus)
    {
        if (botColourPicker is not { } part) return;
        var casing = part is BotColourPart.Head or BotColourPart.Body;
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { botColourPicker = null; return; }
        var scale = Scale;
        var panelSize = new Vector2(Math.Min(286 * scale, size.X - 24 * scale), (casing ? 350 : 308) * scale);
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var padding = 15 * scale;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted(part switch
        {
            BotColourPart.Screen => "Screen colour", BotColourPart.Head => "Head colour", BotColourPart.Body => "Body colour", _ => "Equipment colour",
        });
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 43 * scale));
        using (fonts?.Small.Push()) ImGui.TextColored(Muted, part switch
        {
            BotColourPart.Hat => "Hat and Toppers", BotColourPart.Accessory => "Accessories",
            BotColourPart.Screen => "Eyes, expressions and screen animations",
            _ => "Preserves metallic highlights and shading",
        });
        var gap = 9 * scale;
        var cell = (panelSize.X - 2 * padding - 3 * gap) / 4;
        var top = panel + new Vector2(padding, 70 * scale);
        string? tooltip = null;
        for (var index = 0; index < BotEquipmentPalette.Choices.Length; index++)
        {
            var (name, colour) = BotEquipmentPalette.Choices[index];
            var position = top + new Vector2(index % 4 * (cell + gap), index / 4 * (cell + gap));
            var selected = index == BotPartColour(botDraft, part);
            ImGui.SetCursorScreenPos(position);
            if (ImGui.InvisibleButton($"##equipment-colour-{index}", new Vector2(cell)))
            {
                botDraft = part switch
                {
                    BotColourPart.Hat => botDraft with { HatColour = index },
                    BotColourPart.Accessory => botDraft with { AccessoryColour = index },
                    BotColourPart.Screen => botDraft with { ScreenColour = index },
                    _ => botDraft.WithCasingColour(part == BotColourPart.Head, index),
                };
                botColourPicker = null;
            }
            var hovered = ImGui.IsItemHovered();
            draw.AddRectFilled(position, position + new Vector2(cell), ImGui.GetColorU32(colour), 7 * scale);
            draw.AddRect(position - Vector2.One * scale, position + new Vector2(cell) + Vector2.One * scale,
                ImGui.GetColorU32(selected || hovered ? Accent : Muted with { W = .3f }), 8 * scale,
                ImDrawFlags.None, (selected ? 2 : 1) * scale);
            if (index == 0) DrawGlyph(FontAwesomeIcon.UndoAlt, position + new Vector2(cell / 2), Ink);
            if (selected) DrawGlyph(FontAwesomeIcon.Check, position + new Vector2(cell - 9 * scale, 10 * scale), Ink);
            if (hovered) tooltip = index == 0 ? "Reset to original colours" : name;
        }
        if (casing)
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, 268 * scale));
            var match = botDraft.MatchHeadAndBody;
            if (ImGui.Checkbox("Match head and body", ref match))
            {
                var colour = BotPartColour(botDraft, part);
                botDraft = botDraft with { MatchHeadAndBody = match };
                if (match) botDraft = botDraft.WithCasingColour(part == BotColourPart.Head, colour);
            }
            if (ImGui.IsItemHovered()) tooltip = "Uses the same base colour for both parts, keeping their different shading.";
        }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, panelSize.Y - 44 * scale));
        if (DrawReviewButton("Close", new Vector2(panelSize.X - 2 * padding, 30 * scale))) botColourPicker = null;
        if (tooltip is not null) DrawWindowTooltip(tooltip, window, size);
    }

    private static int BotPartColour(BotAppearance appearance, BotColourPart part) => part switch
    {
        BotColourPart.Hat => appearance.HatColour, BotColourPart.Accessory => appearance.AccessoryColour,
        BotColourPart.Screen => appearance.ScreenColour, BotColourPart.Head => appearance.HeadColour, _ => appearance.BodyColour,
    };

    private void DrawBotCasingSwatches(Vector2 preview, float width)
    {
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        for (var index = 0; index < 3; index++)
        {
            var part = (BotColourPart)((int)BotColourPart.Screen + index);
            var position = preview + new Vector2(width - 29 * scale, (10 + index * 27) * scale);
            var swatchSize = new Vector2(20 * scale);
            ImGui.SetCursorScreenPos(position);
            if (ImGui.InvisibleButton($"##bot-part-colour-{part}", swatchSize)) botColourPicker = part;
            var hovered = ImGui.IsItemHovered();
            var choice = BotEquipmentPalette.Valid(BotPartColour(botDraft, part));
            var colour = choice == 0 && part == BotColourPart.Screen ? Accent : BotEquipmentPalette.Choices[choice].Colour;
            draw.AddRectFilled(position, position + swatchSize, ImGui.GetColorU32(colour), 5 * scale);
            draw.AddRect(position, position + swatchSize, ImGui.GetColorU32(hovered ? Accent : Muted with { W = .75f }), 5 * scale);
            if (hovered) ShowTooltip(part switch
            {
                BotColourPart.Screen => "Screen colour · Eyes, expressions and screen animations",
                BotColourPart.Head => "Head colour · Frame and side fins", _ => "Body colour · Body casing",
            });
        }
    }
}
