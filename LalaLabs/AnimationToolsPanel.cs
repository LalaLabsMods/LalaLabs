using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private enum AnimationToolAction { None,Expression,Bones,BonePreset,LivePose,Tail,AttachVfx,CreateLip,QuickEmote,ResetFilters,AdjustAudio,Duplicate,Toggle,Restart,Revert }
    private AnimationToolAction DrawAnimationToolsPanel(AnimationMenu menu,Vector2 window,Vector2 size,bool focus,
        bool lipSync,bool hasFilters,bool disabled,bool canRevert,string? bonesReason,string? livePoseReason,
        bool canLivePose,bool livePoseLocked,string? scope,string? duplicateReason)
    {
        var scale=Scale;var hasPresets=!lipSync&&playbackSettings.BoneFilterPresets.Count>0;var rows=lipSync?1:4;
        var softWhite=new Vector4(.93f,.96f,.98f,1);
        var toolText=new Vector4(.85f,.90f,.93f,1);
        var toolbarIcon=new Vector4(.76f,.83f,.87f,1);
        var desired=menu.ShowPresets?Math.Min(380,110+playbackSettings.BoneFilterPresets.Count*50):110+rows*46+(rows-1)*8+(hasPresets?44:0)+14;
        var dimensions=new Vector2(Math.Min(326*scale,size.X-32*scale),Math.Min(desired*scale,size.Y-108*scale));
        var panel=SnapToPixel(window+new Vector2((size.X-dimensions.X)/2,58*scale+Math.Max(0,(size.Y-108*scale-dimensions.Y)/2)));
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false))
        {
            if(menu.ShowRevert){menu.ShowRevert=false;return AnimationToolAction.None;}
            if(menu.ShowPresets){menu.ShowPresets=false;menu.ResetScroll=true;return AnimationToolAction.None;}
            animationMenu=null;return AnimationToolAction.None;
        }
        if(!focus&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!ImGui.IsMouseHoveringRect(panel,panel+dimensions))
        {
            if(menu.ShowPresets){menu.ShowPresets=false;menu.ResetScroll=true;}
            else animationMenu=null;
            return AnimationToolAction.None;
        }
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.025f,.05f,.06f,.65f),14*scale);
        draw.AddRectFilled(panel,panel+dimensions,Tint(.078f,.135f,.155f),9*scale);
        draw.AddRect(panel,panel+dimensions,Tint(.30f,.48f,.50f),9*scale);
        var action=AnimationToolAction.None;string? tooltip=null;var liveTooltip=false;var createLipTooltip=false;
        ImGui.SetCursorScreenPos(SnapToPixel(panel+new Vector2(menu.ShowPresets?40:14,12)*scale));
        using(fonts?.Action.Push())ImGui.TextColored(softWhite,menu.ShowPresets?"Bone Filter Presets":"Animation tools");
        if(menu.ShowPresets)
        {
            var back=panel+new Vector2(12,10)*scale;ImGui.SetCursorScreenPos(back);
            if(ImGui.InvisibleButton("##tools-presets-back",new Vector2(23*scale))){menu.ShowPresets=false;return AnimationToolAction.None;}
            DrawGlyph(FontAwesomeIcon.ArrowLeft,back+new Vector2(11*scale),Accent);
        }
        var close=panel+new Vector2(dimensions.X-34*scale,7*scale);ImGui.SetCursorScreenPos(close);
        var closing=ImGui.InvisibleButton("##close-animation-tools",new Vector2(26*scale));
        DrawGlyph(FontAwesomeIcon.Times,close+new Vector2(13*scale),ImGui.IsItemHovered()?softWhite:Muted);
        if(closing)
        {
            if(menu.ShowPresets){menu.ShowPresets=false;menu.ResetScroll=true;}
            else animationMenu=null;
            return AnimationToolAction.None;
        }
        ImGui.SetCursorScreenPos(SnapToPixel(panel+new Vector2(14,38)*scale));
        using(fonts?.Small.Push())
        {
            var subtitle=$"{menu.Emote.Name} · {ReviewOptionLabel(menu.Test.Option.Label).Name}";
            ImGui.TextColored(Muted,FitSingleLine(subtitle,dimensions.X-28*scale));if(ImGui.IsItemHovered())tooltip=subtitle;
        }
        var inner=dimensions.X-28*scale;
        if(menu.ShowPresets)
        {
            ImGui.SetCursorScreenPos(panel+new Vector2(14,65)*scale);ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
            var opened=ImGui.BeginChild("animation-tools-presets",new Vector2(inner,Math.Max(24*scale,dimensions.Y-105*scale)),false,ImGuiWindowFlags.NoBackground);
            try
            {
                if(opened)
                {
                    if(menu.ResetScroll){ImGui.SetScrollY(0);menu.ResetScroll=false;}
                    foreach(var preset in playbackSettings.BoneFilterPresets)
                    {
                        var at=SnapToPixel(ImGui.GetCursorScreenPos());var width=ImGui.GetContentRegionAvail().X;
                        var clicked=ImGui.InvisibleButton("##quick-preset-"+preset.Id,new Vector2(width,50*scale));var hovered=ImGui.IsItemHovered();var rowDraw=ImGui.GetWindowDrawList();
                        if(hovered)rowDraw.AddRectFilled(at,at+new Vector2(width,49*scale),ImGui.GetColorU32(Accent with{W=.12f}),5*scale);
                        DrawGlyph(FontAwesomeIcon.Bookmark,at+new Vector2(13,23)*scale,Accent);
                        using(fonts?.Body.Push())rowDraw.AddText(SnapToPixel(at+new Vector2(30,7)*scale),ImGui.GetColorU32(softWhite),FitSingleLine(preset.Name,width-50*scale));
                        var behaviour=preset.Mode==LalaTrainer.Core.BoneFilterMode.HoldNeutral?"Hold neutral pose":"Remove animation";
                        using(fonts?.Small.Push())rowDraw.AddText(SnapToPixel(at+new Vector2(30,26)*scale),ImGui.GetColorU32(Muted),$"{behaviour} · {preset.Bones.Count} bones");
                        if(hovered)tooltip=preset.Name+"\nReplaces the current bone filter selection. Unavailable bones are skipped.";
                        if(clicked){menu.ChosenPreset=new(){Name=preset.Name,Mode=preset.Mode,Bones=[..preset.Bones]};action=AnimationToolAction.BonePreset;}
                    }
                }
            }
            finally{ImGui.EndChild();ImGui.PopStyleVar();}
            ImGui.SetCursorScreenPos(panel+new Vector2(14*scale,dimensions.Y-30*scale));using(fonts?.Small.Push())ImGui.TextColored(Muted,"Choose a preset to apply it.");
        }
        else
        {
            Quick(FontAwesomeIcon.Copy,0,duplicateReason is null&&!reloadPending&&testing is null,duplicateReason??"Duplicate animation",()=>action=AnimationToolAction.Duplicate);
            Quick(disabled?FontAwesomeIcon.UndoAlt:FontAwesomeIcon.Ban,1,menu.LalafellToggleAvailable,
                (disabled?"Restore for Lalafell":"Disable for Lalafell")+(menu.LalafellToggleAvailable?"":"\nThe original backups or a valid Lalafell animation are unavailable."),()=>action=AnimationToolAction.Toggle,disabled);
            var revertClicked=Quick(FontAwesomeIcon.RedoAlt,2,canRevert||hasFilters,disabled?"Restore for Lalafell before reverting this animation.":"Revert this animation…",()=>{},menu.ShowRevert,true);
            if(revertClicked)menu.ShowRevert=!menu.ShowRevert;
            draw.AddLine(panel+new Vector2(14,99)*scale,panel+new Vector2(dimensions.X-14*scale,99*scale),ImGui.GetColorU32(Accent with{W=.3f}));
            var tileHeight=Math.Min(46*scale,(dimensions.Y-124*scale-(hasPresets?44*scale:0)-(rows-1)*8*scale)/rows);
            var width=(inner-8*scale)/2;var top=panel+new Vector2(14,110)*scale;
            ImGui.BeginDisabled(menu.ShowRevert);
            Tile("Expression",FontAwesomeIcon.Smile,AnimationToolAction.Expression,0,0,menu.ExpressionAvailable,"Add or replace the attached expression"+(menu.ExpressionAvailable?"":"\n\n"+menu.ExpressionHint));
            var sound=menu.Audio is {IsCompletedSuccessfully:true} checkedAudio?checkedAudio.Result:null;
            var audioHint=sound?.Reason??(menu.Audio is {IsFaulted:true}?"Audio compatibility could not be checked. Reopen this menu to try again.":sound is null?"Checking attached sound…":"Adjust or mute this animation's audio.");
            if(lipSync)Tile("Adjust Audio",FontAwesomeIcon.VolumeUp,AnimationToolAction.AdjustAudio,1,0,canRevert&&menu.Test.CanTest&&sound is {Sounds:>0},audioHint);
            else
            {
                Tile("Bone Filters",FontAwesomeIcon.Bone,AnimationToolAction.Bones,1,0,menu.BonesAvailable&&bonesReason is null,
                    "Remove movement or hold selected bones in a neutral pose."+(bonesReason is null?scope is null?"":"\n\n"+scope:"\n\n"+bonesReason));
                Tile("LivePose",FontAwesomeIcon.Edit,AnimationToolAction.LivePose,0,1,canLivePose,null,livePoseLocked);
                var tailReason=TailMovementUnavailable(menu.Test);
                Tile("Tail Movement",FontAwesomeIcon.WaveSquare,AnimationToolAction.Tail,1,1,tailReason is null&&testing is null&&!reloadPending,tailReason??"Add a tail sway or wag. Other movements are kept.");
                Tile("Adjust Audio",FontAwesomeIcon.VolumeUp,AnimationToolAction.AdjustAudio,0,2,canRevert&&menu.Test.CanTest&&sound is {Sounds:>0},audioHint);
                var vfxReason=VfxLibraryUnavailable(menu.Test);
                Tile("Attach VFX",FontAwesomeIcon.Magic,AnimationToolAction.AttachVfx,1,2,vfxReason is null&&testing is null&&!reloadPending,vfxReason??"Choose an included or imported effect.");
                var createLipReason=ManualLipUnavailable(menu.Test,menu.Emote);var locked=!supporterMembership.Latest.Active;
                Tile("Create Lip Sync",FontAwesomeIcon.Microphone,AnimationToolAction.CreateLip,0,3,!locked&&createLipReason is null&&testing is null&&!reloadPending,createLipReason,locked);
                var quickReason=QuickEmoteUnavailable(menu.Test,menu.Emote);
                Tile("Quick Emotes",FontAwesomeIcon.ThLarge,AnimationToolAction.QuickEmote,1,3,quickReason is null,quickReason??"Add this animation and its playback options to your quick bar.");
            }
            if(hasPresets)
            {
                var at=top+new Vector2(0,rows*tileHeight+(rows-1)*8*scale+12*scale);
                DrawGlyph(FontAwesomeIcon.Bookmark,at+new Vector2(9,14)*scale,Muted);
                using(fonts?.Body.Push())draw.AddText(SnapToPixel(at+new Vector2(25,6)*scale),ImGui.GetColorU32(Muted),"Preset");
                var field=at+new Vector2(77*scale,0);var fieldSize=new Vector2(inner-77*scale,28*scale);
                var presetEnabled=menu.BonesAvailable&&bonesReason is null;
                ImGui.SetCursorScreenPos(field);ImGui.BeginDisabled(!presetEnabled);
                var click=ImGui.InvisibleButton("##tools-preset",fieldSize);var hover=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
                draw.AddRectFilled(field,field+fieldSize,Tint(.075f,.13f,.17f),6*scale);
                draw.AddRect(field,field+fieldSize,ImGui.GetColorU32(Accent with{W=presetEnabled&&hover&&!menu.ShowRevert?.5f:.25f}),6*scale);
                var presetColour=!presetEnabled?Muted with{W=.45f}:hover&&!menu.ShowRevert?softWhite:Muted;
                using(fonts?.Body.Push())draw.AddText(SnapToPixel(field+new Vector2(9,6)*scale),ImGui.GetColorU32(presetColour),FitSingleLine("Bone Filter Presets",fieldSize.X-32*scale));
                DrawGlyph(FontAwesomeIcon.ChevronDown,field+new Vector2(fieldSize.X-13*scale,14*scale),presetColour);
                if(hover&&!menu.ShowRevert)tooltip=bonesReason??"Apply a saved bone selection and action. Replaces the current bone filters.";
                if(click){menu.ShowPresets=true;menu.ResetScroll=true;}
            }
            ImGui.EndDisabled();
            if(menu.ShowRevert)
            {
                var popupSize=new Vector2(Math.Min(205*scale,inner),(hasFilters?106:76)*scale);
                var popup=panel+new Vector2(Math.Min(90*scale,dimensions.X-14*scale-popupSize.X),94*scale);
                draw.AddRectFilled(popup,popup+popupSize,Tint(.08f,.145f,.19f),7*scale);draw.AddRect(popup,popup+popupSize,Tint(.35f,.53f,.61f),7*scale);
                Choice("Revert & Re-Test",FontAwesomeIcon.RedoAlt,0,AnimationToolAction.Restart,canRevert,"Restore this animation and prepare its first test again.");
                Choice("Revert and skip",FontAwesomeIcon.UndoAlt,1,AnimationToolAction.Revert,canRevert,"Restore this animation and skip testing it.");
                if(hasFilters)Choice("Reset bone filters",FontAwesomeIcon.Bone,2,AnimationToolAction.ResetFilters,menu.BonesAvailable,"Remove this animation's bone filters.");
                if(!revertClicked&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!ImGui.IsMouseHoveringRect(popup,popup+popupSize))menu.ShowRevert=false;
                void Choice(string label,FontAwesomeIcon icon,int index,AnimationToolAction id,bool enabled,string hint)
                {
                    var at=popup+new Vector2(7,7+index*30)*scale;ImGui.SetCursorScreenPos(at);ImGui.BeginDisabled(!enabled);
                    var clicked=ImGui.InvisibleButton("##tools-revert-"+id,new Vector2(popupSize.X-14*scale,29*scale));var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
                    var colour=enabled?softWhite:Muted with{W=.45f};if(hovered&&enabled)draw.AddRectFilled(at,at+new Vector2(popupSize.X-14*scale,29*scale),ImGui.GetColorU32(Accent with{W=.12f}),4*scale);
                    DrawGlyph(icon,at+new Vector2(13,14)*scale,enabled?Accent:colour);using(fonts?.Body.Push())draw.AddText(SnapToPixel(at+new Vector2(30,7)*scale),ImGui.GetColorU32(colour),label);
                    if(hovered){tooltip=hint;liveTooltip=createLipTooltip=false;}if(clicked){menu.ShowRevert=false;action=id;}
                }
            }
            void Tile(string label,FontAwesomeIcon icon,AnimationToolAction id,int column,int row,bool enabled,string? hint,bool locked=false,bool full=false)
            {
                var at=SnapToPixel(top+new Vector2(column*(width+8*scale),row*(tileHeight+8*scale)));var box=new Vector2(full?inner:width,tileHeight);
                ImGui.SetCursorScreenPos(at);ImGui.BeginDisabled(!enabled);var clicked=ImGui.InvisibleButton("##animation-tool-"+id,box);
                var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)&&!menu.ShowRevert;ImGui.EndDisabled();var colour=enabled?toolText:Muted with{W=.45f};
                draw.AddRectFilled(at,at+box,hovered&&enabled?Tint(.15f,.26f,.31f):enabled?Tint(.10f,.17f,.21f):Tint(.075f,.13f,.165f),7*scale);
                draw.AddRect(at,at+box,ImGui.GetColorU32(Accent with{W=hovered&&enabled?.95f:enabled?.26f:.15f}),7*scale);
                DrawGlyph(icon,at+new Vector2(18*scale,box.Y/2),enabled?(hovered?softWhite:Accent):colour);
                using(fonts?.Subtitle.Push())draw.AddText(SnapToPixel(at+new Vector2(35*scale,(box.Y-ImGui.GetTextLineHeight())/2)),ImGui.GetColorU32(colour),FitSingleLine(label,box.X-(locked?51:43)*scale));
                if(locked)DrawGlyph(FontAwesomeIcon.Lock,at+new Vector2(box.X-13*scale,box.Y/2),Amber);
                if(hovered){tooltip=hint;liveTooltip=id==AnimationToolAction.LivePose;createLipTooltip=id==AnimationToolAction.CreateLip;}if(clicked)action=id;
            }
        }
        // A later sibling places tooltips above the preset scrolling child too.
        if(liveTooltip||createLipTooltip||tooltip is not null)
        {
            var cursor=ImGui.GetCursorScreenPos();ImGui.SetCursorScreenPos(window+Vector2.One);
            var visible=ImGui.BeginChild("animation-tools-tooltip",size-new Vector2(2),false,ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
            try
            {
                if(visible)
                {
                    if(liveTooltip)DrawLivePoseMenuTooltip(window,size,livePoseReason,scope);
                    else if(createLipTooltip)DrawExperimentalFeatureMenuTooltip(window,size,"Tap or hold to mark vocals, then generate mouth movements.",ManualLipUnavailable(menu.Test,menu.Emote),membershipWhenUnavailable:true);
                    else DrawWindowTooltip(tooltip!,window,size);
                }
            }
            finally{ImGui.EndChild();ImGui.SetCursorScreenPos(cursor);}
        }
        if(ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!menu.ShowRevert&&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)
            &&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive())
        {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
        return action;
        bool Quick(FontAwesomeIcon icon,int index,bool enabled,string hint,Action click,bool active=false,bool dropdown=false)
        {
            var at=panel+new Vector2(14+index*43,59)*scale;var box=new Vector2((dropdown?42:35)*scale,32*scale);
            ImGui.SetCursorScreenPos(at);ImGui.BeginDisabled(!enabled);var clicked=ImGui.InvisibleButton("##tools-quick-"+index,box);var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
            draw.AddRectFilled(at,at+box,active||hovered&&enabled?Tint(.13f,.23f,.28f):Tint(.07f,.12f,.16f),6*scale);
            draw.AddRect(at,at+box,ImGui.GetColorU32(Accent with{W=enabled?(active||hovered?.65f:.28f):.15f}),6*scale);
            var iconColour=enabled?(hovered?softWhite:toolbarIcon):Muted with{W=.4f};
            DrawGlyph(icon,at+new Vector2((dropdown?15:17.5f)*scale,16*scale),iconColour);
            if(dropdown)DrawGlyph(FontAwesomeIcon.ChevronDown,at+new Vector2(32,16)*scale,iconColour);
            if(hovered){tooltip=hint;liveTooltip=createLipTooltip=false;}if(clicked)click();return clicked;
        }
    }
}
