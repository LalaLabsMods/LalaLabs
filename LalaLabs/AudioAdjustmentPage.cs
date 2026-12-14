using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed class AudioAdjustmentEdit(Review current,ReviewTest test,AudioAdjustmentConversion.Selection selection)
    {
        internal readonly Review Original=current;
        internal readonly ReviewTest Test=test;
        internal readonly AudioAdjustmentConversion.Selection Selection=selection;
        internal int Channel=selection.Settings.Channel,Volume=Math.Clamp(selection.Settings.Volume,0,100);
        internal bool Proximity=selection.Settings.Proximity;
        internal readonly bool OriginalMuted=test.PlaybackAnimations.Any(a=>a.MutedAudio is {Count:>0});
        internal bool Muted=test.PlaybackAnimations.Any(a=>a.MutedAudio is {Count:>0});
        internal float Range=Math.Clamp(selection.Settings.Range,1,100);
        internal AudioSettings Settings=>new(Channel,Volume,Proximity,Range);
        internal bool Changed=>Muted!=OriginalMuted||Settings!=Selection.Settings with{Volume=Math.Clamp(Selection.Settings.Volume,0,100),Range=Math.Clamp(Selection.Settings.Range,1,100)};
    }
    private AudioAdjustmentEdit? audioAdjustmentEdit;
    private void OpenAudioAdjustment(ReviewTest test)
    {
        ActivateBatchOption(test.Option);RequirePenumbraReady();var current=review!;
        StartStage("Checking attached audio…",.15f,RunDisk(()=>AudioAdjustmentConversion.Inspect(current,test,manualLipGame,OperationToken)),selection=>
        {
            if(selection.Sounds==0)throw new UserNoticeException(selection.Reason??"This animation has no directly attached sound file.");
            if(ReferenceEquals(current,review))audioAdjustmentEdit=new(current,test,selection);
        },Screen.Review);
    }
    private void ApplyAudioAdjustment()
    {
        if(audioAdjustmentEdit is not {} edit||!ReferenceEquals(edit.Original,review)||!edit.Changed)return;
        RequirePenumbraReady();EndTest();
        if(edit.Selection.Reason is not null)
        {audioAdjustmentEdit=null;ChangeAnimationAudio(edit.Test,restore:!edit.Muted);return;}
        var settings=edit.Settings;
        var linked=LinkedFollowUp(edit.Test,(applied,peer,primary)=>AudioAdjustmentConversion.Change(applied,peer,settings,manualLipGame,OperationToken,edit.Muted));
        audioAdjustmentEdit=null;screen=Screen.Convert;
        StartStage("Adjusting animation audio…",.2f,RunDisk(()=>AudioAdjustmentConversion.Change(edit.Original,edit.Test,settings,manualLipGame,OperationToken,edit.Muted)),
            result=>Apply(result,retry:true,reapplyAdjustments:false,afterApply:linked??(_=>Notify("Audio adjustments saved. Test the animation to hear the changes."))),Screen.Review);
    }
    private void DrawAudioAdjustment(Vector2 window,Vector2 size)
    {
        if(audioAdjustmentEdit is not {} edit||stage is not null)return;
        if(!ReferenceEquals(edit.Original,review)){audioAdjustmentEdit=null;return;}
        var scale=Scale;string? tooltip=null;
        var dimensions=new Vector2(Math.Min(298*scale,size.X-32*scale),Math.Min(378*scale,size.Y-100*scale));
        var origin=SnapToPixel(window+(size-dimensions)/2);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.01f,.02f,.035f,.48f),14*scale);
        draw.AddRectFilled(origin,origin+dimensions,Tint(.06f,.115f,.18f),9*scale);
        draw.AddRect(origin,origin+dimensions,Tint(.30f,.48f,.56f),9*scale);
        ImGui.SetCursorScreenPos(origin+new Vector2(14,12)*scale);
        using(fonts?.Header.Push())ImGui.TextUnformatted("Adjust Audio");
        var close=origin+new Vector2(dimensions.X-33*scale,7*scale);ImGui.SetCursorScreenPos(close);
        if(ImGui.InvisibleButton("##close-audio-adjustment",new Vector2(26*scale))){audioAdjustmentEdit=null;return;}
        DrawGlyph(FontAwesomeIcon.Times,close+new Vector2(13*scale),Muted);
        ImGui.SetCursorScreenPos(origin+new Vector2(14,39)*scale);
        using(fonts?.Small.Push())ImGui.TextColored(Muted,FitSingleLine(ReviewOptionLabel(edit.Test.Option.Label).Name,dimensions.X-28*scale));
        draw.AddLine(origin+new Vector2(14,61)*scale,origin+new Vector2(dimensions.X-14*scale,61*scale),Tint(.25f,.40f,.43f));
        ImGui.SetCursorScreenPos(origin+new Vector2(14,70)*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(6,6)*scale);
        var opened=ImGui.BeginChild("audio-adjustment-controls",new Vector2(dimensions.X-28*scale,dimensions.Y-125*scale),false,ImGuiWindowFlags.NoBackground);
        try
        {
            if(opened)
            {
                using var font=fonts?.Body.Push();
                ImGui.Checkbox("Mute audio",ref edit.Muted);
                if(ImGui.IsItemHovered())tooltip="Mute this animation's attached sound. Turn this off to restore it; your audio settings are kept.";
                ImGui.BeginDisabled(edit.Muted||edit.Selection.Reason is not null);
                ImGui.TextUnformatted("Sound channel");ImGui.SetNextItemWidth(-1);
                string Name(int channel)=>channel switch{1=>"Background Music",2=>"Sound Effects",3=>"Voice",4=>"System Sounds",5=>"Ambient Sounds",_=>"Original channel"};
                if(ImGui.BeginCombo("##audio-channel",Name(edit.Channel)))
                {
                    foreach(var channel in new[]{1,2,3,4,5})if(ImGui.Selectable(Name(channel),edit.Channel==channel))edit.Channel=channel;
                    ImGui.EndCombo();
                }
                if(ImGui.IsItemHovered())tooltip="Choose which game volume setting controls this sound. Game background music may still play alongside it.";
                ImGui.TextUnformatted("Volume");ImGui.SameLine();ImGui.TextColored(Accent,edit.Volume+"%");ImGui.SetNextItemWidth(-1);
                ImGui.SliderInt("##audio-volume",ref edit.Volume,0,100,"%d%%");
                PadPlan(4);
                ImGui.BeginDisabled(!edit.Selection.Spatial);
                ImGui.Checkbox("Fade with distance",ref edit.Proximity);
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))tooltip=edit.Selection.Spatial
                    ?"On: sound fades farther from the character. Off: distance does not reduce its volume."
                    :"Distance controls are unavailable for this sound format.";
                ImGui.BeginDisabled(!edit.Proximity);
                ImGui.TextUnformatted("Audible range");ImGui.SetNextItemWidth(-1);
                ImGui.SliderFloat("##audio-range",ref edit.Range,1,100,"%.0f");
                ImGui.EndDisabled();ImGui.EndDisabled();
                ImGui.EndDisabled();
                using(fonts?.Small.Push())
                {
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+ImGui.GetContentRegionAvail().X);
                    ImGui.TextColored(Muted,edit.Selection.Reason is not null?"Only muting is available for this sound format.":edit.Selection.Sounds>1?"Applies to all attached sounds in this animation. Other animations keep their audio settings.":"Other animations keep their audio settings.");
                    ImGui.PopTextWrapPos();
                }
            }
        }
        finally{ImGui.EndChild();ImGui.PopStyleVar(2);}
        var buttons=origin+new Vector2(14*scale,dimensions.Y-42*scale);var width=dimensions.X-28*scale;
        ImGui.SetCursorScreenPos(buttons);
        if(DrawReviewButton("Cancel##audio-adjust-cancel",new Vector2(width*.35f,30*scale))){audioAdjustmentEdit=null;return;}
        ImGui.SetCursorScreenPos(buttons+new Vector2(width*.35f+8*scale,0));
        ImGui.BeginDisabled(!edit.Changed);
        if(Primary("Apply changes##audio-adjust-apply",new Vector2(width*.65f-8*scale,30*scale),out _))Run(ApplyAudioAdjustment);
        ImGui.EndDisabled();
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false))audioAdjustmentEdit=null;
        if(ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
            &&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive())
        {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
        if(tooltip is not null)
        {
            ImGui.SetCursorScreenPos(window+Vector2.One);
            var shown=ImGui.BeginChild("audio-adjustment-tooltip",size-new Vector2(2),false,ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
            try{if(shown)DrawWindowTooltip(tooltip,window,size);}finally{ImGui.EndChild();}
        }
    }
}
