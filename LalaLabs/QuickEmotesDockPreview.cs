using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool quickDockPreview;
    private DockPlacement quickPreviewPlacement=new(DockEdge.Right,.5f);

    private bool CanShowQuickDockPreview=>!stopping&&visible&&!docked&&quickEmotes.Enabled
        &&screen is (Screen.QuickEmotes or Screen.QuickEmoteSettings)&&!settingsOpen&&!helpOpen&&!changelogOpen&&!botEditorOpen&&stage is null;

    private void StopQuickDockPreview()
    {
        if(!quickDockPreview)return;
        quickDockPreview=false;dockPress=null;dockDragging=false;
    }
    private void RefreshQuickDockPreview()
    {
        if(quickDockPreview&&!CanShowQuickDockPreview)StopQuickDockPreview();
    }
    private void ToggleQuickDockPreview()
    {
        if(quickDockPreview){StopQuickDockPreview();return;}
        if(!CanShowQuickDockPreview)return;
        EnsureDockLayoutLoaded();
        quickPreviewPlacement=dockPlacement;
        dockPress=null;dockDragging=false;quickDockPreview=true;
    }
    private void DrawQuickDockPreview()
    {
        RefreshQuickDockPreview();
        if(quickDockPreview)DrawDock(preview:true);
    }
    private void DrawQuickDockPreviewButton(Vector2 card,float width,Vector2? position=null)
    {
        var scale=Scale;var size=new Vector2(106,22)*scale;
        var at=SnapToPixel(position??card+new Vector2(width-size.X-10*scale,5*scale));
        ImGui.SetCursorScreenPos(at);
        var clicked=ImGui.InvisibleButton("##quick-live-preview",size);
        var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(at,at+size,ImGui.GetColorU32(Accent with{W=quickDockPreview?.18f:hovered?.1f:.035f}),5*scale);
        draw.AddRect(at,at+size,ImGui.GetColorU32(Accent with{W=quickDockPreview?.8f:.45f}),5*scale);
        DrawGlyph(quickDockPreview?FontAwesomeIcon.EyeSlash:FontAwesomeIcon.Eye,at+new Vector2(14*scale,size.Y/2),Accent);
        using(fonts?.Small.Push())
        {
            var label=quickDockPreview?"End preview":"Preview";var text=ImGui.CalcTextSize(label);
            draw.AddText(SnapToPixel(at+new Vector2(28*scale,(size.Y-text.Y)/2)),ImGui.GetColorU32(quickDockPreview?QuickHeading:Accent),label);
        }
        if(hovered)ShowTooltip(quickEmotes.Enabled?"Preview the mini bot and quick bar. Layout changes appear live.":"Enable Quick Emotes to preview the bar.");
        if(clicked)ToggleQuickDockPreview();
    }
}
