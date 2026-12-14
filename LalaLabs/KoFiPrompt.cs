using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool koFiPromptOpen;
    private bool membershipSettingsRequested;

    private void DrawKoFiPrompt(Vector2 window, Vector2 size, bool focus)
    {
        if (focus) ImGui.SetWindowFocus();
        var scale = Scale;
        var panelWidth = MathF.Min(324 * scale, size.X - 32 * scale);
        var padding = 18 * scale;
        var contentWidth = panelWidth - 2 * padding;
        var active = supporterMembership.Latest.Active;
        var firstDescription = active ? "Your subscription is linked to LalaLabs."
            : "Link your subscription to unlock member features.";
        const string secondDescription = "Become a member or browse available mods.";
        float firstHeight, secondHeight;
        using (fonts?.Body.Push())
        {
            firstHeight = ImGui.CalcTextSize(firstDescription, false, contentWidth).Y;
            secondHeight = ImGui.CalcTextSize(secondDescription, false, contentWidth).Y;
        }
        var firstTextY = 82 * scale;
        var firstButtonY = firstTextY + firstHeight + 13 * scale;
        var dividerY = firstButtonY + 50 * scale;
        var secondHeadingY = dividerY + 17 * scale;
        var secondTextY = secondHeadingY + 26 * scale;
        var secondButtonY = secondTextY + secondHeight + 13 * scale;
        var panelSize = new Vector2(panelWidth, secondButtonY + 52 * scale);
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)
            || !focus && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsMouseHoveringRect(panel, panel + panelSize))
        {
            koFiPromptOpen = false;
            return;
        }
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.078f, .135f, .155f), 10 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.32f, .49f, .60f), 10 * scale);
        Vector2 At(float x, float y) => panel + new Vector2(x, y) * scale;
        DrawGlyph(FontAwesomeIcon.Coffee, At(26, 26), Accent);
        using (fonts?.Action.Push())
        {
            ImGui.SetCursorScreenPos(At(44, 26) - new Vector2(0, ImGui.GetTextLineHeight() / 2));
            ImGui.TextUnformatted("Ko-Fi & Membership");
        }
        var close = panel + new Vector2(panelWidth - 35 * scale, 11 * scale);
        ImGui.SetCursorScreenPos(close);
        var closed = ImGui.InvisibleButton("Close##ko-fi-prompt", new Vector2(24 * scale));
        DrawGlyph(FontAwesomeIcon.Times, close + new Vector2(12 * scale), ImGui.IsItemHovered() ? Accent : Muted);
        draw.AddLine(At(1, 49), panel + new Vector2(panelWidth - 1, 49 * scale), Tint(.25f, .37f, .44f));
        SectionTitle(active ? "Membership active" : "Already a member?", 61 * scale);
        Description(firstDescription, firstTextY);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, firstButtonY));
        var link = Primary(active ? "Manage membership" : "Link my membership", new Vector2(contentWidth, 35 * scale), out _);
        DrawGlyph(FontAwesomeIcon.ArrowRight, panel + new Vector2(panelWidth - padding - 17 * scale, firstButtonY + 17.5f * scale), Ink);
        draw.AddLine(panel + new Vector2(padding, dividerY), panel + new Vector2(panelWidth - padding, dividerY), Tint(.25f, .41f, .46f));
        SectionTitle("Explore our Ko-Fi", secondHeadingY);
        Description(secondDescription, secondTextY);
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, secondButtonY));
        ImGui.PushStyleColor(ImGuiCol.Border, Amber with { W = .8f });
        ImGui.PushStyleColor(ImGuiCol.Text, Amber);
        ImGui.PushStyleColor(ImGuiCol.Button, Amber with { W = .05f });
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Amber with { W = .16f });
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Amber with { W = .24f });
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6 * scale);
        bool visit;
        try
        {
            using var font = fonts?.Action.Push();
            visit = ImGui.Button("Visit Ko-Fi", new Vector2(contentWidth, 35 * scale));
        }
        finally { ImGui.PopStyleVar(2); ImGui.PopStyleColor(5); }
        DrawGlyph(FontAwesomeIcon.Coffee, panel + new Vector2(padding + 17 * scale, secondButtonY + 17.5f * scale), Amber);
        DrawGlyph(FontAwesomeIcon.ExternalLinkAlt, panel + new Vector2(panelWidth - padding - 17 * scale, secondButtonY + 17.5f * scale), Amber);
        if (closed || link || visit) koFiPromptOpen = false;
        if (link)
        {
            helpOpen = botEditorOpen = false;
            settingsOpen = true;
            membershipSettingsRequested = true;
            RefreshBackupInventory();
        }
        if (visit) Run(() => Util.OpenLink("https://ko-fi.com/kodiereimods"));

        void SectionTitle(string title, float y)
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, y));
            using (fonts?.Action.Push()) ImGui.TextUnformatted(title);
        }
        void Description(string text, float y)
        {
            ImGui.SetCursorScreenPos(panel + new Vector2(padding, y));
            using var font = fonts?.Body.Push();
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + contentWidth);
            try { ImGui.TextColored(Muted, text); }
            finally { ImGui.PopTextWrapPos(); }
        }
    }
}
