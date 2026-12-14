using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    // Stack-only scope covers the page and its overlays. Neither the palette nor
    // the ImGui style stack survives this frame, an exception, or closing the window.
    private readonly struct InterfaceStyleScope : IDisposable
    {
        internal InterfaceStyleScope(Plugin plugin)
        {
            var accent = plugin.Accent;
            var border = Vector4.Lerp(new Vector4(.045f, .085f, .135f, 1), accent, .35f);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.045f, .085f, .135f, 1));
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, new Vector4(.06f, .115f, .18f, 1));
            ImGui.PushStyleColor(ImGuiCol.Border, border);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(.065f, .13f, .21f, 1));
            ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(.09f, .19f, .28f, 1));
            ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(.11f, .24f, .34f, 1));
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.075f, .14f, .21f, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(.11f, .22f, .32f, 1));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.13f, .27f, .39f, 1));
            ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(.11f, .23f, .33f, 1));
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(.14f, .29f, .41f, 1));
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(.17f, .34f, .46f, 1));
            ImGui.PushStyleColor(ImGuiCol.CheckMark, accent);
            ImGui.PushStyleColor(ImGuiCol.Separator, border);
            ImGui.PushStyleColor(ImGuiCol.SeparatorHovered, accent);
            ImGui.PushStyleColor(ImGuiCol.SeparatorActive, accent);
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(.93f, .97f, 1, 1));
            ImGui.PushStyleColor(ImGuiCol.TextDisabled, new Vector4(.48f, .59f, .67f, 1));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(.26f, .39f, .51f, 1));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(.37f, .54f, .68f, 1));
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, accent);
            ImGui.PushStyleColor(ImGuiCol.PlotHistogram, accent);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8 * Scale);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 9 * Scale);
        }
        public void Dispose()
        {
            ImGui.PopStyleVar(3);
            ImGui.PopStyleColor(24);
        }
    }

    private Vector4 InterfaceSurface(float r, float g, float b, float alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        var level = Math.Clamp((Math.Max(r, Math.Max(g, b)) - .10f) / .60f, 0, 1);
        var colour = Vector4.Lerp(new Vector4(.035f, .075f, .12f, alpha), new Vector4(.26f, .42f, .57f, alpha), level);
        var tint = new Vector4(Accent.X * .22f, Accent.Y * .22f, Accent.Z * .22f, alpha);
        return Vector4.Lerp(colour, tint, .08f);
    }

    private bool Primary(string label, Vector2 size, out float labelWidth, bool semibold = false)
    {
        using var font = (semibold ? fonts?.Header : fonts?.Action)?.Push();
        var hiddenId = label.IndexOf("##", StringComparison.Ordinal);
        var visibleLabel = hiddenId >= 0 ? label[..hiddenId] : label;
        var labelSize = ImGui.CalcTextSize(visibleLabel);
        labelWidth = labelSize.X;
        ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Lerp(Accent, Vector4.One, .15f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Lerp(Accent, Ink, .16f));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Lerp(Accent, Vector4.One, .45f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 9 * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new Vector2(.5f));
        try
        {
            // Keep the native button's ID, input and layout, but draw its label at
            // a whole-pixel origin like our icons and other custom text.
            bool clicked;
            ImGui.PushStyleColor(ImGuiCol.Text, Vector4.Zero);
            try { clicked = ImGui.Button(label, size); }
            finally { ImGui.PopStyleColor(); }
            var a = ImGui.GetItemRectMin(); var b = ImGui.GetItemRectMax();
            var draw = ImGui.GetWindowDrawList();
            if (visibleLabel.Length > 0)
            {
                var origin = SnapToPixel(a + Vector2.Max(Vector2.Zero, (b - a - labelSize) / 2));
                draw.PushClipRect(a, b, true);
                try { draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin, ImGui.GetColorU32(Ink), visibleLabel); }
                finally { draw.PopClipRect(); }
            }
            if (b.X - a.X > 22 * Scale && b.Y - a.Y > 8 * Scale)
                draw.AddLine(a + new Vector2(10, 2) * Scale,
                    new Vector2(b.X - 10 * Scale, a.Y + 2 * Scale), ImGui.GetColorU32(new Vector4(1, 1, 1, .24f)));
            return clicked;
        }
        finally { ImGui.PopStyleVar(3); ImGui.PopStyleColor(5); }
    }

    private bool DrawReviewButton(string label, Vector2 size, bool selected = false)
    {
        ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Lerp(new Vector4(.10f, .20f, .30f, 1), Accent, selected ? .75f : .48f));
        ImGui.PushStyleColor(ImGuiCol.Button, selected
            ? Vector4.Lerp(new Vector4(.065f, .13f, .21f, 1), Accent, .16f) : new Vector4(.065f, .13f, .21f, 1));
        ImGui.PushStyleColor(ImGuiCol.Text, Accent);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 7 * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
        try { return ImGui.Button(label, size); }
        finally { ImGui.PopStyleVar(2); ImGui.PopStyleColor(3); }
    }
}
