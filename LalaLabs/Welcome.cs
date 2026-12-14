using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Utility;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static float Scale => ImGuiHelpers.GlobalScale;
    private bool chromeDragging;
    private (Vector2 Pointer, Vector2 Window)? chromeDragStart;
    private float headerHomeHover;

    private void ApplyChromeDrag()
    {
        if (chromeDragStart is not { } start) return;
        var held = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        if ((PromptOpen && boneFilterPicker is null && tailMovementEdit is null && !backupFolderPickerOpen && backupManager is null && !createModPicker && studioPicker is null && quickEntryEditor is null && quickCategoryAction is null) || !ImGui.IsMousePosValid() || !held && !ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            chromeDragStart = null;
            chromeDragging = false;
            return;
        }
        chromeDragging |= ImGui.IsMouseDragging(ImGuiMouseButton.Left);
        // Move before Begin builds the window's work/clip rectangles. Moving
        // inside DrawChrome mixes old header coordinates with new page coordinates.
        // Anchor to the initial pointer offset to avoid accumulating rounding drift.
        if (chromeDragging)
            ImGui.SetNextWindowPos(SnapToPixel(start.Window + ImGui.GetMousePos() - start.Pointer), ImGuiCond.Always);
        if (!held) chromeDragStart = null;
    }

    private void DrawChrome()
    {
        var scale = Scale;
        var position = ImGui.GetWindowPos();
        var width = ImGui.GetWindowSize().X;
        var draw = ImGui.GetWindowDrawList();
        var height = 55 * scale;
        var showUpdate = screen != Screen.Introduction && pluginUpdates.AvailableVersion is not null;
        const float changelogHeaderSpace = 33;
        var edge = Tint(.19f, .25f, .28f);
        Vector2 At(float x, float y) => position + new Vector2(x, y) * scale;
        draw.PushClipRect(position, position + ImGui.GetWindowSize(), false);
        draw.AddRectFilled(position + Vector2.One, position + new Vector2(width - 1, height),
            Tint(.075f, .122f, .145f), 14 * scale, ImDrawFlags.RoundCornersTop);
        draw.AddLine(position + new Vector2(1, height), position + new Vector2(width - 1, height), edge);
        float brandRight;
        using (fonts?.Header.Push())
        {
            const string brand = "LalaLabs";
            var origin = At(57, 27.5f) - new Vector2(0, ImGui.CalcTextSize(brand).Y / 2);
            brandRight = origin.X + ImGui.CalcTextSize(brand).X + 6 * scale;
            draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(origin), Tint(.94f, .99f, .98f), brand);
        }

        ImGui.SetCursorScreenPos(position + new Vector2(2, 2));
        var headerClicked = ImGui.InvisibleButton("##move", new Vector2(width - ((showUpdate ? 180 : 147) + changelogHeaderSpace) * scale, height - 3));
        if (ImGui.IsItemActivated())
        {
            chromeDragging = false;
            chromeDragStart = (ImGui.GetMousePos(), position);
        }
        var headerActive = ImGui.IsItemActive();
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            chromeDragging = true;
        var homeHovered = ImGui.IsItemHovered() && ImGui.IsMouseHoveringRect(At(19, 13), new Vector2(brandRight, At(0, 42).Y));
        var manualLipNavigation = screen == Screen.ManualLip && manualLipEdit is not null && stage is null;
        var interactionNavigation=false;
        var canGoHome = screen != Screen.Introduction && (!LivePoseBusy || manualLipNavigation || interactionNavigation) && stage is null
            && (testing is null || manualLipNavigation || interactionNavigation) && settingsWrite is null && expressCommand is null && !PromptOpen;
        var homeInteractive = homeHovered && canGoHome && !chromeDragging;
        headerHomeHover += ((homeInteractive ? 1f : 0f) - headerHomeHover)
            * (1 - MathF.Exp(-16 * ImGui.GetIO().DeltaTime));
        draw.AddRectFilled(At(19, 13), At(48, 42), Tint(.125f, .224f, .212f), 8 * scale);
        if (headerHomeHover > .001f)
            draw.AddRectFilled(At(19, 13), At(48, 42),
                ImGui.GetColorU32(Accent with { W = .18f * headerHomeHover }), 8 * scale);
        draw.AddRect(At(19, 13), At(48, 42),
            ImGui.GetColorU32(Vector4.Lerp(ThemeColor(.22f, .38f, .35f), Accent, headerHomeHover * .8f)), 8 * scale);
        DrawGlyph(FontAwesomeIcon.Flask, At(33.5f, 27.5f),
            Vector4.Lerp(Accent, Vector4.One, headerHomeHover * .55f));
        if (homeInteractive) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (headerClicked && homeHovered && canGoHome && !chromeDragging)
        {
            if (manualLipNavigation) Run(() => RequestManualLipLeave(home: true));
            else
            {
            changelogOpen = false;
            if(expressQueue is not null)
            {
                screen=Screen.ExpressStop;
                return;
            }
            // Interaction cleanup waits for any in-flight preparation before
            // releasing its preview; its reset owns EndTest in that case.
            if(!interactionNavigation)EndTest();
            ClearModBatch();
            settingsOpen = false;
            helpOpen = false;
            changelogOpen = false;
            botEditorOpen = false;
            screen = Screen.Welcome;
            notice = "";
            notification = null;
            }
        }
        // Keep the drag flag through release handling so releasing over the
        // brand cannot navigate home, then allow normal mascot gaze again.
        if (!headerActive && !((boneFilterPicker is not null || tailMovementEdit is not null || backupFolderPickerOpen || backupManager is not null || createModPicker || studioPicker is not null || quickEntryEditor is not null || quickCategoryAction is not null) && chromeDragStart is not null))
        {
            chromeDragStart = null;
            chromeDragging = false;
        }
        var settings = position + new Vector2(width - 108 * scale, 11 * scale);
        ImGui.BeginDisabled(LivePoseBusy || stage is not null || testing is not null || activeReviewTest is not null || settingsWrite is not null || expressCommand is not null);
        try
        {
            if (screen != Screen.Introduction)
            {
                var help = position + new Vector2(width - 141 * scale, 11 * scale);
                var changes = position + new Vector2(width - 174 * scale,11*scale);
                if(DrawChromeButton("What’s new##changelog",FontAwesomeIcon.Newspaper,changes,changelogOpen)) ToggleChangelog();
                if(ImGui.IsItemHovered()) ShowTooltip(HasUnreadChangelog?"What’s new — unread updates":"What’s new");
                if(HasUnreadChangelog)draw.AddCircleFilled(changes+new Vector2(21,10)*scale,3*scale,ImGui.GetColorU32(Amber));
                if (DrawChromeButton("Help##help", FontAwesomeIcon.QuestionCircle, help, helpOpen)) { helpOpen = !helpOpen;changelogOpen=false; }
                if (ImGui.IsItemHovered()) ShowTooltip("Help");
                if (DrawChromeButton("Settings##settings", FontAwesomeIcon.Cog, settings, settingsOpen)) ToggleSettings();
                if (ImGui.IsItemHovered()) ShowTooltip("Settings");
            }
        }
        finally { ImGui.EndDisabled(); }
        if (showUpdate) DrawPluginUpdateButton(position + new Vector2(width - (174 + changelogHeaderSpace) * scale, 11 * scale), new Vector2(30, 32) * scale);
        var minimise = position + new Vector2(width - 75 * scale, 11 * scale);
        if (DrawChromeButton("Minimise LalaLabs##minimise", FontAwesomeIcon.Minus, minimise)) MinimiseToDock();
        if (ImGui.IsItemHovered()) ShowTooltip("Minimise to edge");
        var close = position + new Vector2(width - 42 * scale, 11 * scale);
        if (DrawChromeButton("Close LalaLabs##close", FontAwesomeIcon.Times, close)) visible = false;
        draw.PopClipRect();
        ImGui.SetCursorPos(new Vector2(18 * scale, height));
    }

    private bool DrawChromeButton(string label, FontAwesomeIcon icon, Vector2 position, bool selected = false)
    {
        var scale = Scale;
        var size = new Vector2(30, 32) * scale;
        ImGui.SetCursorScreenPos(position);
        var clicked = ImGui.InvisibleButton(label, size);
        var hovered = selected || ImGui.IsItemHovered() || ImGui.IsItemFocused();
        if (hovered)
            ImGui.GetWindowDrawList().AddRectFilled(position, position + size, Tint(.13f, .22f, .24f), 7 * scale);
        DrawGlyph(icon, position + size / 2, hovered ? Accent : Muted);
        return clicked;
    }

    private static Vector2 SnapToPixel(Vector2 position) => new(MathF.Round(position.X), MathF.Round(position.Y));

    private void DrawGlyph(FontAwesomeIcon icon, Vector2 center, Vector4 color)
    {
        using var face = (fonts?.Icon is { Available: true } local ? local : pi.UiBuilder.IconFontHandle).Push();
        var glyph = icon.ToIconString();
        var origin = SnapToPixel(center - ImGui.CalcTextSize(glyph) / 2);
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin, ImGui.GetColorU32(color), glyph);
    }

    private void DrawFooterRule(float height)
    {
        var position = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var top = position.Y + size.Y - height;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(position, position + size, false);
        draw.AddLine(new Vector2(position.X + 1, top), new Vector2(position.X + size.X - 1, top),
            Tint(.165f, .23f, .25f));
        draw.PopClipRect();
        ImGui.SetCursorPosY(size.Y - height + 11 * Scale);
    }

    private void DrawKoFiButton(float centerY)
    {
        const string label = "Ko-Fi";
        var scale = Scale;
        var size = new Vector2(63, 23) * scale;
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X;
        var position = SnapToPixel(new Vector2(right - size.X - 14 * scale, centerY - size.Y / 2));
        ImGui.SetCursorScreenPos(position);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleColor(ImGuiCol.Border, Amber with { W = .55f });
        ImGui.PushStyleColor(ImGuiCol.Button, Amber with { W = .12f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Amber with { W = .22f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Amber with { W = .30f });
        bool clicked;
        try { clicked = ImGui.Button("##ko-fi", size); }
        finally
        {
            ImGui.PopStyleColor(4);
            ImGui.PopStyleVar(2);
        }

        var hovered = ImGui.IsItemHovered();
        var center = position.Y + size.Y / 2;
        DrawGlyph(FontAwesomeIcon.Coffee, new Vector2(position.X + 15 * scale, center), Amber);
        var text = SnapToPixel(new Vector2(position.X + 28 * scale, center - ImGui.GetTextLineHeight() / 2));
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), text,
            ImGui.GetColorU32(Amber), label);
        if (hovered) ShowTooltip("Ko-Fi & Membership");
        if (clicked) koFiPromptOpen = true;
    }

    private void DrawPenumbraStatus(float centerY, float copyrightLeft)
    {
        var scale = Scale;
        var status = GetPenumbraStatus(out var reason);
        var failed = status is Readiness.Unavailable or Readiness.FolderInaccessible or Readiness.VersionFailed;
        var (label, tooltip, color) = status switch
        {
            Readiness.Ready => ("Penumbra ready", "✓ Penumbra detected\n✓ Mods folder accessible\n✓ Version Check passed", Accent),
            Readiness.Unavailable => ("Penumbra unavailable", "Penumbra unavailable\nEnable Penumbra in Dalamud and wait for it to load.", Amber),
            Readiness.FolderInaccessible => ("Mods folder blocked", "✓ Penumbra detected\nMods folder inaccessible\nCheck the mods folder in Penumbra settings.", Amber),
            Readiness.VersionFailed => ("Version Check failed", "✓ Penumbra detected\nVersion Check failed\n" + reason, Amber),
            _ => ("Checking Penumbra…", "Checking Penumbra and its mods folder.", Muted),
        };
        var left = ImGui.GetWindowPos().X + 16 * scale;
        var textStart = left + 12 * scale;
        var height = ImGui.GetTextLineHeight();
        var text = FitSingleLine(label, copyrightLeft - textStart - (failed ? 24 : 8) * scale);
        var draw = ImGui.GetWindowDrawList();
        draw.AddCircleFilled(SnapToPixel(new Vector2(left + 3 * scale, centerY)), 2.7f * scale, ImGui.GetColorU32(color));
        var origin = SnapToPixel(new Vector2(textStart, centerY - height / 2));
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin, ImGui.GetColorU32(color), text);
        var textEnd = textStart + ImGui.CalcTextSize(text).X + 3 * scale;
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new Vector2(left, origin.Y - 3 * scale),
                new Vector2(textEnd, origin.Y + height + 3 * scale)))
            ShowTooltip(tooltip);
        if (!failed) return;

        var cursor = ImGui.GetCursorScreenPos();
        var iconSize = new Vector2(16 * scale);
        var button = new Vector2(textEnd + 2 * scale, centerY - iconSize.Y / 2);
        ImGui.SetCursorScreenPos(button);
        try
        {
            if (ImGui.InvisibleButton("Recheck Penumbra##footer-refresh", iconSize)) RefreshPenumbraStatus();
            var hovered = ImGui.IsItemHovered();
            DrawGlyph(FontAwesomeIcon.Sync, button + iconSize / 2, hovered ? Accent : Muted);
            if (hovered) ShowTooltip("Recheck Penumbra, the mods folder and compatibility policy.");
        }
        finally { ImGui.SetCursorScreenPos(cursor); }
    }

    private void DrawUsersOnline(float top)
    {
        if (communityConversions.Latest is not { Online: { } online } community) return;
        using var font = fonts?.Small.Push();
        var label = $"{online:N0} users online";
        var textSize = ImGui.CalcTextSize(label);
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - 12 * Scale;
        ImGui.SetCursorPosY(top);
        ImGui.SetCursorScreenPos(new Vector2(right - textSize.X - 14 * Scale, ImGui.GetCursorScreenPos().Y));
        var position = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##users-online", new Vector2(textSize.X + 14 * Scale, 28 * Scale));
        var draw = ImGui.GetWindowDrawList();
        draw.AddCircleFilled(position + new Vector2(3 * Scale, 14 * Scale), 3 * Scale,
            ImGui.GetColorU32(new Vector4(.42f, .83f, .60f, 1)));
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(),
            SnapToPixel(position + new Vector2(14 * Scale, 14 * Scale - textSize.Y / 2)), ImGui.GetColorU32(Muted), label);
        if (ImGui.IsItemHovered())
        {
            var minutes = Math.Max(0, (long)(DateTimeOffset.UtcNow - community.UpdatedUtc).TotalMinutes);
            ShowTooltip($"Last updated: {minutes:N0} mins ago");
        }
    }

    private void DrawWelcomeConversionCount(Vector2 center, int total)
    {
        if (total == 0) return;
        var count = total.ToString("N0", CultureInfo.CurrentCulture);
        var caption = total == 1 ? "mod converted" : "mods converted";
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var iconWidth = 14 * scale;
        var countSize = ImGui.CalcTextSize(count);
        var captionSize = ImGui.CalcTextSize(caption);
        var width = iconWidth + countSize.X + captionSize.X + 11 * scale;
        var left = center.X - width / 2;
        var countStart = new Vector2(left + iconWidth + 7 * scale, center.Y - countSize.Y / 2);
        var draw = ImGui.GetWindowDrawList();
        DrawGlyph(FontAwesomeIcon.CheckCircle, new Vector2(left + iconWidth / 2, center.Y), Accent);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(countStart), ImGui.GetColorU32(Accent), count);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(countStart + new Vector2(countSize.X + 4 * scale, 0)),
            ImGui.GetColorU32(Muted), caption);
        var cursor = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(left - 4 * scale, center.Y - 8 * scale));
        ImGui.BeginDisabled(PenumbraStatus != Readiness.Ready);
        var clicked = ImGui.InvisibleButton("##view-converted-mods", new Vector2(width + 8 * scale, 16 * scale));
        var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(cursor);
        if (hovered) ShowTooltip("View your converted mods");
        if (clicked) Run(BrowseConverted);
    }

    private void DrawCommunityConversionCount(Vector2 center, CommunityConversions.Snapshot community)
    {
        using var font = fonts?.Small.Push();
        var scale = Scale;
        var label = $"{community.Total.ToString("N0", CultureInfo.CurrentCulture)} mods converted by the community";
        var textSize = ImGui.CalcTextSize(label);
        var left = center.X - (textSize.X + 20 * scale) / 2;
        var origin = SnapToPixel(new Vector2(left, center.Y - textSize.Y / 2));
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin, ImGui.GetColorU32(Muted), label);
        var icon = new Vector2(left + textSize.X + 13 * scale, center.Y);
        var padding = new Vector2(8 * scale);
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(icon - padding, icon + padding);
        DrawGlyph(FontAwesomeIcon.InfoCircle, icon, hovered ? Accent : Muted);
        if (!hovered) return;
        var minutes = Math.Max(0, (long)(DateTimeOffset.UtcNow - community.UpdatedUtc).TotalMinutes);
        ShowTooltip(minutes == 1 ? "Last updated 1 minute ago" : $"Last updated {minutes:N0} minutes ago");
    }
}
