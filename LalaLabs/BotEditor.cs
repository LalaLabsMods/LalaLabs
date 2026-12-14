using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly string botAppearancePath;
    private BotAppearance botAppearance = new();
    private BotAppearance botDraft = new();
    private bool botEditorOpen;
    private bool? botEquipmentPicker;
    private enum BotColourPart { Hat, Accessory, Screen, Head, Body }
    private BotColourPart? botColourPicker;
    private Task? botAppearanceWrite;
    private BotAppearance? savingBotAppearance;

    private void LoadBotAppearance()
    {
        try { botAppearance = BotAppearance.Load(botAppearancePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { log.Warning(ex, "LalaLabs could not read bot equipment"); }
    }

    private void OpenBotEditor()
    {
        if (!supporterMembership.Latest.Active) return;
        botDraft = botAppearance;
        botEditorOpen = true;
        botEquipmentPicker = null;
        botColourPicker = null;
        ResetWelcomeIdle();
    }

    private void DrawBotEditor(float contentWidth)
    {
        var scale = Scale;
        PadPlan(16);
        var start = ImGui.GetCursorScreenPos();
        var backSize = new Vector2(22, 26) * scale;
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##back-bot-editor", backSize); }
        finally { ImGui.PopStyleColor(); }
        var backHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.ChevronLeft, start + backSize / 2,
            backHovered || ImGui.IsItemFocused() ? Accent : BrowserIcon);
        if (backHovered) ShowTooltip("Back to home");
        if (back) { botEditorOpen = false; return; }
        using (fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(start + new Vector2(27 * scale, (backSize.Y - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted("Bot editor");
        }
        ImGui.SetCursorScreenPos(start + new Vector2(0, 42 * scale));
        var width = contentWidth;
        var previewTop = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(previewTop, previewTop + new Vector2(width, 175 * scale), Tint(.065f, .115f, .135f), 12 * scale);
        draw.AddRect(previewTop, previewTop + new Vector2(width, 175 * scale), Tint(.22f, .34f, .37f), 12 * scale);
        DrawMascotArt(MascotExpression.Customisation, previewTop + new Vector2(width / 2, 15 * scale), scale, false, false,
            appearance: botDraft);
        DrawBotCasingSwatches(previewTop, width);
        ImGui.SetCursorScreenPos(previewTop);
        ImGui.Dummy(new Vector2(width, 184 * scale));
        using (fonts?.Small.Push())
        {
            const string hint = "Choose a slot to equip your bot";
            ImGui.SetCursorScreenPos(new Vector2(previewTop.X + (width - ImGui.CalcTextSize(hint).X) / 2, ImGui.GetCursorScreenPos().Y));
            ImGui.TextColored(Muted, hint);
        }
        PadPlan(10);
        var slotsTop = ImGui.GetCursorScreenPos();
        var slotSize = new Vector2((width - 10 * scale) / 2, 116 * scale);
        for (var index = 0; index < 2; index++)
        {
            var hats = index == 0;
            var position = slotsTop + new Vector2(index * (slotSize.X + 10 * scale), 0);
            var swatchSize = new Vector2(20 * scale);
            var swatch = position + new Vector2(slotSize.X - 27 * scale, 7 * scale);
            // The slot owns the active click. IsWindowHovered can be false during that
            // click, so use the swatch bounds to route a confirmed slot activation.
            var swatchHovered = ImGui.IsMouseHoveringRect(swatch, swatch + swatchSize);
            var equipped = hats ? botDraft.Hat != BotHat.None : botDraft.Accessory != BotAccessory.None;
            ImGui.SetCursorScreenPos(position);
            if (DrawReviewButton(hats ? "##bot-hat-slot" : "##bot-accessory-slot", slotSize))
            {
                if (swatchHovered) { if (equipped) botColourPicker = hats ? BotColourPart.Hat : BotColourPart.Accessory; }
                else botEquipmentPicker = hats;
            }
            var slotHovered = ImGui.IsItemHovered();
            if (slotHovered) ShowTooltip(swatchHovered ? equipped ? "Change equipment colour" : "Equip an item to change its colour"
                : hats ? "Choose a hat or antenna topper" : "Choose an accessory");
            var chosen = hats ? botDraft with { Accessory = BotAccessory.None } : botDraft with { Hat = BotHat.None };
            var slotLayout = chosen.CompactLayout(new Vector2(slotSize.X - 12 * scale, 62 * scale), scale);
            DrawMascotArt(MascotExpression.Customisation, position + new Vector2(slotSize.X / 2,
                39 * scale - slotLayout.CenterY * slotLayout.Scale), slotLayout.Scale, false, false, true, chosen);
            using (fonts?.Action.Push())
            {
                var title = hats ? "Hat and Toppers" : "Accessories";
                var size = ImGui.CalcTextSize(title);
                draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), position + new Vector2((slotSize.X - size.X) / 2, 76 * scale), ImGui.GetColorU32(Accent), title);
            }
            using (fonts?.Small.Push())
            {
                var label = hats ? BotAppearance.HatNames[(int)botDraft.Hat] : BotAppearance.AccessoryNames[(int)botDraft.Accessory];
                label = FitSingleLine(label, slotSize.X - 10 * scale);
                draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), position + new Vector2((slotSize.X - ImGui.CalcTextSize(label).X) / 2, 96 * scale), ImGui.GetColorU32(Muted), label);
            }
            var colour = BotEquipmentPalette.Choices[BotEquipmentPalette.Valid(hats ? botDraft.HatColour : botDraft.AccessoryColour)].Colour;
            if (!equipped) colour.W = .22f;
            draw.AddRectFilled(swatch, swatch + swatchSize, ImGui.GetColorU32(colour), 5 * scale);
            draw.AddRect(swatch, swatch + swatchSize, ImGui.GetColorU32(equipped && swatchHovered ? Accent : Muted with { W = equipped ? .75f : .25f }), 5 * scale);
        }
        ImGui.SetCursorScreenPos(slotsTop + new Vector2(0, slotSize.Y + 14 * scale));
        var hideSideFins = botDraft.HideSideFins;
        if (ImGui.Checkbox("Hide side fins", ref hideSideFins))
            botDraft = botDraft with { HideSideFins = hideSideFins };
        PadPlan(8);
        var busy = botAppearanceWrite is { IsCompleted: false };
        ImGui.BeginDisabled(busy || !supporterMembership.Latest.Active);
        try
        {
            if (Primary("Save appearance", new Vector2(width, 36 * scale), out _))
            {
                var chosen = botDraft;
                savingBotAppearance = chosen;
                botAppearanceWrite = backgroundWork.Start(() => Task.Run(() => chosen.Save(botAppearancePath)));
            }
        }
        finally { ImGui.EndDisabled(); }
        if (DrawCenteredLink("Reset to original", FontAwesomeIcon.UndoAlt, width)) botDraft = new();
    }

    private void FinishBotAppearanceWrite()
    {
        // All mascot renders use the default appearance while membership is inactive.
        // Also dismiss any preview so expiry or releasing the link cannot leave gear visible.
        if (!supporterMembership.Latest.Active)
        {
            botEditorOpen = false;
            botEquipmentPicker = null;
            botColourPicker = null;
            botDraft = new();
        }
        if (botAppearanceWrite is { IsCompleted: true } completed)
        {
            botAppearanceWrite = null;
            try
            {
                completed.GetAwaiter().GetResult();
                botAppearance = savingBotAppearance ?? botAppearance;
                Notify("Bot appearance saved.", FontAwesomeIcon.CheckCircle);
            }
            catch (Exception ex) { log.Warning(ex, "LalaLabs could not save bot equipment"); Notify("Could not save bot appearance.", FontAwesomeIcon.ExclamationTriangle); }
            savingBotAppearance = null;
        }
    }

    private void DrawBotEquipmentPicker(Vector2 window, Vector2 size, bool focus)
    {
        if (botEquipmentPicker is not { } hats) return;
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { botEquipmentPicker = null; return; }
        var scale = Scale;
        var panelSize = new Vector2(Math.Min(354 * scale, size.X - 24 * scale), Math.Min(470 * scale, size.Y - 76 * scale));
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var padding = 12 * scale;
        var width = panelSize.X - padding * 2;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 12 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.25f, .41f, .40f), 12 * scale);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding));
        using (fonts?.Heading.Push()) ImGui.TextUnformatted(hats ? "Hat and Toppers" : "Accessories");
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, 47 * scale));
        var opened = ImGui.BeginChild("bot-equipment-grid", new Vector2(width, panelSize.Y - 103 * scale), false);
        string? hoveredName = null;
        try
        {
            if (opened)
            {
                var origin = ImGui.GetCursorScreenPos();
                var gap = 6 * scale;
                var cellSize = new Vector2((ImGui.GetContentRegionAvail().X - 3 * gap) / 4, 83 * scale);
                var names = hats ? BotAppearance.HatNames : BotAppearance.AccessoryNames;
                for (var index = 0; index < BotAppearance.GridSlots; index++)
                {
                    var position = origin + new Vector2(index % 4 * (cellSize.X + gap), index / 4 * (cellSize.Y + gap));
                    ImGui.SetCursorScreenPos(position);
                    ImGui.PushID(index);
                    var placeholder = index >= names.Length;
                    var selected = !placeholder && index == (hats ? (int)botDraft.Hat : (int)botDraft.Accessory);
                    var clicked = ImGui.InvisibleButton("equipment", cellSize);
                    var hovered = ImGui.IsItemHovered();
                    draw = ImGui.GetWindowDrawList();
                    draw.AddRectFilled(position, position + cellSize, selected || hovered && !placeholder ? Tint(.15f, .28f, .28f) : Tint(.09f, .17f, .19f), 7 * scale);
                    draw.AddRect(position, position + cellSize, selected ? ImGui.GetColorU32(Accent) : Tint(.22f, .35f, .36f), 7 * scale);
                    if (placeholder)
                        DrawGlyph(FontAwesomeIcon.Plus, position + new Vector2(cellSize.X / 2, 32 * scale), Muted with { W = .35f });
                    else
                    {
                        var preview = hats ? botDraft with { Hat = (BotHat)index, Accessory = BotAccessory.None }
                            : botDraft with { Accessory = (BotAccessory)index, Hat = BotHat.None };
                        var layout = preview.CompactLayout(new Vector2(cellSize.X - 6 * scale, 53 * scale), scale);
                        DrawMascotArt(MascotExpression.Customisation, position + new Vector2(cellSize.X / 2,
                            34 * scale - layout.CenterY * layout.Scale), layout.Scale, false, false, true, preview);
                        if (selected) DrawGlyph(FontAwesomeIcon.Check, position + new Vector2(cellSize.X - 8 * scale, 9 * scale), Accent);
                        if (clicked) { botDraft = hats ? botDraft with { Hat = (BotHat)index } : botDraft with { Accessory = (BotAccessory)index }; botEquipmentPicker = null; }
                    }
                    using (fonts?.Small.Push())
                    {
                        var label = placeholder ? "Soon" : names[index];
                        var fitted = FitSingleLine(label, cellSize.X - 6 * scale);
                        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), position + new Vector2((cellSize.X - ImGui.CalcTextSize(fitted).X) / 2, 65 * scale),
                            ImGui.GetColorU32(placeholder ? Muted with { W = .45f } : Muted), fitted);
                        if (hovered) hoveredName = placeholder ? "More equipment coming soon" : label;
                    }
                    ImGui.PopID();
                }
                var rows = (BotAppearance.GridSlots + 3) / 4;
                ImGui.SetCursorScreenPos(origin + new Vector2(0, rows * (cellSize.Y + gap)));
                ImGui.Dummy(Vector2.One);
            }
        }
        finally { ImGui.EndChild(); }
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, panelSize.Y - 43 * scale));
        if (DrawReviewButton("Close", new Vector2(width, 30 * scale))) botEquipmentPicker = null;
        if (hoveredName is not null)
        {
            var cursor = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(window + Vector2.One);
            // A later sibling child renders above the equipment grid's own draw list.
            var tooltip = ImGui.BeginChild("bot-equipment-tooltip-layer", size - new Vector2(2), false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try { if (tooltip) DrawWindowTooltip(hoveredName, window, size); }
            finally
            {
                ImGui.EndChild();
                ImGui.SetCursorScreenPos(cursor);
            }
        }
    }
}
