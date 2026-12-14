using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawQuickPlaybackOptions(Vector2 window,Vector2 size,QuickEntryEditor editor)
    {
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)){editor.PlaybackOptionsOpen=false;return;}
        var scale=Scale;var entry=editor.Entry;
        var dimensions=new Vector2(Math.Min(340*scale,size.X-28*scale),Math.Min(350*scale,size.Y-82*scale));
        var panel=SnapToPixel(window+(size-dimensions)/2);var width=dimensions.X-28*scale;
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window,window+size,Tint(.02f,.04f,.06f,.7f),14*scale);
        draw.AddRectFilled(panel,panel+dimensions,Tint(.065f,.115f,.15f),9*scale);
        draw.AddRect(panel,panel+dimensions,Tint(.3f,.47f,.57f),9*scale);
        ImGui.SetCursorScreenPos(panel+new Vector2(10,8)*scale);
        if(QuickToolbarIcon("playback-back",FontAwesomeIcon.ChevronLeft,new(24*scale),"Back to Quick Emote"))
        {editor.PlaybackOptionsOpen=false;return;}
        ImGui.SetCursorScreenPos(panel+new Vector2(40,13)*scale);
        using(fonts?.Action.Push())ImGui.TextUnformatted("Playback options");
        ImGui.SetCursorScreenPos(panel+new Vector2(dimensions.X-34*scale,8*scale));
        if(QuickToolbarIcon("playback-close",FontAwesomeIcon.Times,new(24*scale),"Back to Quick Emote"))
        {editor.PlaybackOptionsOpen=false;return;}
        ImGui.SetCursorScreenPos(panel+new Vector2(14,44)*scale);
        var shown=ImGui.BeginChild("quick-entry-playback-options",new Vector2(width,dimensions.Y-97*scale),false,ImGuiWindowFlags.NoBackground);
        try
        {
            if(shown)
            {
                using(fonts?.Subtitle.Push())ImGui.TextWrapped(entry.Name);
                using(fonts?.Small.Push())ImGui.TextColored(Muted,"Applied only while this emote plays.");
                PadPlan(8);
                var anywhere=entry.SitDozeAnywhere;
                if(QuickCheckbox("Allow sitting / dozing anywhere",ref anywhere))entry.SitDozeAnywhere=anywhere;
                if(editor.PendingOptionsLoad||editor.Loading is not null){PadPlan(8);using(fonts?.Small.Push())ImGui.TextWrapped(editor.PendingOptionsLoad?"Playback options will load when Penumbra is ready.":"Loading saved options…");}
                if(editor.Error is {} error&&error!="Check the Penumbra status before continuing.")
                {PadPlan(8);using(fonts?.Small.Push())ImGui.TextWrapped(error);}
                if(editor.Error is not null&&editor.Loading is null)
                {
                    if(DrawReviewButton("Retry loading options",new Vector2(width,26*scale)))
                    {editor.Cancellation?.Dispose();editor.Cancellation=null;editor.Error=null;editor.PendingOptionsLoad=true;}
                }
                foreach(var group in editor.Groups)
                {
                    // Keep the required animation and its prerequisites protected.
                    if(group.Values.All(v=>v.Locked is not null))continue;
                    PadPlan(10);using(fonts?.Subtitle.Push())ImGui.TextWrapped(group.Name);ImGui.PushID(group.Name);
                    try
                    {
                        foreach(var value in group.Values)
                        {
                            var selected=value.Selected;ImGui.BeginDisabled(value.Locked is not null);
                            var changed=group.Multi?QuickCheckbox(value.Name,ref selected):ImGui.RadioButton(value.Name,selected);
                            var hover=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
                            if(hover&&value.Locked is {} locked)DrawQuickTooltip(value.Name,locked);
                            if(changed)
                            {
                                var prior=JsonSerializer.Serialize(entry.Settings);
                                try
                                {
                                    if(!group.Multi||!entry.Settings.TryGetValue(group.Name,out _))entry.Settings[group.Name]=new(StringComparer.Ordinal);
                                    entry.Settings[group.Name][value.Name]=group.Multi?selected:true;
                                    RefreshQuickEditor(editor);editor.Error=null;
                                }
                                catch(Exception ex){entry.Settings=JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,bool>>>(prior)!;editor.Error=ex.Message;}
                            }
                        }
                    }
                    finally{ImGui.PopID();}
                }
            }
        }
        finally{ImGui.EndChild();}
        ImGui.SetCursorScreenPos(panel+new Vector2(14*scale,dimensions.Y-41*scale));
        if(Primary("Done##quick-playback-options",new Vector2(width,29*scale),out _))editor.PlaybackOptionsOpen=false;
        QuickOverlayDrag(window,size);
    }
}
