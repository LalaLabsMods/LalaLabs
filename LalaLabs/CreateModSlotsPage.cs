using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void UpdateCreateModName()
    {
        if(createModNameEdited&&!string.IsNullOrWhiteSpace(createModName))return;
        var sources=createModSlots.Select(s=>s.Selection).OfType<VanillaModSource>().ToArray();
        createModName=sources.Length switch{0=>"",1=>"My "+sources[0].Name,_=>"My animations"};
    }

    private void OpenCreateModSlot(int slot)
    {
        if(createModCatalogue is not null||createModSources.Length==0)return;
        createModPickerSlot=slot;createModCopyPicker=null;
        createModPicker=true;createModSearch="";createModResetScroll=true;
    }

    private void DrawCreateModSlot(int index,float width,string? label)
    {
        var scale=Scale;var slot=createModSlots[index];var at=ImGui.GetCursorScreenPos();
        var size=new Vector2(width,64*scale);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(at,at+size,Tint(.075f,.135f,.18f),8*scale);
        draw.AddRect(at,at+size,Tint(.25f,.40f,.50f),8*scale);
        ImGui.PushID(index);
        try
        {
            var iconAt=at+new Vector2(8,11)*scale;var iconSize=new Vector2(42*scale);
            if(slot.Source is not {} source)
            {
                ImGui.SetCursorScreenPos(at);
                if(ImGui.InvisibleButton("##add-animation",size))OpenCreateModSlot(index);
                if(ImGui.IsItemHovered())ShowTooltip("Choose an emote or expression for this slot");
                draw.AddRectFilled(iconAt,iconAt+iconSize,Tint(.10f,.20f,.27f),7*scale);
                draw.AddRect(iconAt,iconAt+iconSize,ImGui.GetColorU32(Accent with{W=.55f}),7*scale);
                DrawGlyph(FontAwesomeIcon.Plus,iconAt+iconSize/2,Accent);
                using(fonts?.Action.Push())draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),
                    SnapToPixel(at+new Vector2(61,24)*scale),ImGui.GetColorU32(Muted),"Add an animation");
            }
            else
            {
                ImGui.SetCursorScreenPos(iconAt);
                var choose=ImGui.InvisibleButton("##animation-icon",iconSize);
                var hovered=ImGui.IsItemHovered();
                ImGui.SetCursorScreenPos(iconAt);DrawIcon(new(source.Name,source.Icon,null,source.Command),42*scale);
                ImGui.SetCursorScreenPos(at+new Vector2(60,6)*scale);
                choose|=ImGui.InvisibleButton("##animation-name",new Vector2(Math.Max(1,width-96*scale),22*scale));
                hovered|=ImGui.IsItemHovered();
                using(fonts?.Action.Push())draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),
                    SnapToPixel(at+new Vector2(60,8)*scale),ImGui.GetColorU32(Vector4.One),FitSingleLine(label??source.Name,width-96*scale));
                if(hovered)ShowTooltip($"{label}\n{source.Command}\nClick to replace this animation");
                if(choose)OpenCreateModSlot(index);
                var remove=at+new Vector2(width-28*scale,5*scale);
                ImGui.SetCursorScreenPos(remove);
                if(DrawReviewButton("##remove-animation",new Vector2(22*scale)))
                {createModSlots[index]=new();UpdateCreateModName();}
                if(ImGui.IsItemHovered())ShowTooltip("Remove this animation");
                DrawGlyph(FontAwesomeIcon.Times,remove+new Vector2(11*scale),Muted);
                ImGui.SetCursorScreenPos(at+new Vector2(60,33)*scale);
                if(source.Expression)
                {
                    using(fonts?.Small.Push())ImGui.TextColored(Muted,"Lalafell expression");
                }
                else
                {
                    var button=new Vector2(width-70*scale,24*scale);var position=ImGui.GetCursorScreenPos();
                    using(fonts?.Small.Push())
                    {
                        var text=FitSingleLine(slot.CopyLabel,button.X-36*scale);
                        if(DrawReviewButton(text+"##copy-settings",button))createModCopyPicker=index;
                    }
                    if(ImGui.IsItemHovered())ShowTooltip(slot.CopyLabel+"\nChoose the source race, gender and pose for this animation");
                    DrawGlyph(FontAwesomeIcon.ChevronDown,position+new Vector2(button.X-11*scale,button.Y/2),Muted);
                }
            }
        }
        finally{ImGui.PopID();}
        ImGui.SetCursorScreenPos(at+new Vector2(0,size.Y+7*scale));
    }

    private void DrawCreateModCopyPicker(Vector2 window,Vector2 size)
    {
        if(createModCopyPicker is not {} index||createModSlots[index].Source is not {Expression:false} source)
        {createModCopyPicker=null;return;}
        var slot=createModSlots[index];var scale=Scale;var hasPose=source.Poses.Length>0;
        var dimensions=new Vector2(Math.Min(322*scale,size.X-28*scale),Math.Min((hasPose?370:310)*scale,size.Y-76*scale));
        var p=SnapToPixel(window+(size-dimensions)/2);var width=dimensions.X-28*scale;
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.02f,.04f,.06f,.72f),14*scale);
        draw.AddRectFilled(p,p+dimensions,Tint(.065f,.115f,.15f),10*scale);
        draw.AddRect(p,p+dimensions,Tint(.3f,.47f,.57f),10*scale);
        ImGui.SetCursorScreenPos(p+new Vector2(14,14)*scale);
        using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Copy animation from");
        ImGui.SetCursorScreenPos(p+new Vector2(dimensions.X-35*scale,8*scale));
        if(DrawReviewButton("##close-copy-picker",new Vector2(25*scale))||ImGui.IsKeyPressed(ImGuiKey.Escape,false))
        {createModCopyPicker=null;return;}
        DrawGlyph(FontAwesomeIcon.Times,p+new Vector2(dimensions.X-22.5f*scale,20.5f*scale),Muted);
        ImGui.SetCursorScreenPos(p+new Vector2(14,45)*scale);
        using(fonts?.Small.Push())ImGui.TextColored(Muted,FitSingleLine(source.Name,width));
        ImGui.SetCursorScreenPos(p+new Vector2(14,71)*scale);
        // A positioned item does not change ImGui's next-line origin. Own a
        // bounded content window so every label, combo and wrapped paragraph
        // returns to the popup's inset, rather than the full-screen overlay edge.
        var opened=ImGui.BeginChild("copy-animation-fields",new Vector2(width,dimensions.Y-126*scale),false,
            ImGuiWindowFlags.NoBackground);
        try
        {
            if(opened)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(9,6)*scale);
                try
                {
                    ImGui.TextUnformatted("Race");ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    if(ImGui.BeginCombo("##slot-copy-race",VanillaModCreation.CopyRaces[slot.Race].Name))
                    {
                        try{for(var i=0;i<VanillaModCreation.CopyRaces.Length;i++)
                            if(ImGui.Selectable(VanillaModCreation.CopyRaces[i].Name,slot.Race==i)){slot.Race=i;slot.Gender=0;}}
                        finally{ImGui.EndCombo();}
                    }
                    PadPlan(9);ImGui.TextUnformatted("Gender");ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    var genders=slot.Genders;
                    if(ImGui.BeginCombo("##slot-copy-gender",genders[slot.Gender]))
                    {
                        try{for(var i=0;i<genders.Length;i++)if(ImGui.Selectable(genders[i],slot.Gender==i))slot.Gender=i;}
                        finally{ImGui.EndCombo();}
                    }
                    if(hasPose)
                    {
                        PadPlan(9);ImGui.TextUnformatted("Pose");ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        if(ImGui.BeginCombo("##slot-copy-pose",source.Poses[slot.Pose].Name))
                        {
                            try{for(var i=0;i<source.Poses.Length;i++)if(ImGui.Selectable(source.Poses[i].Name,slot.Pose==i))
                                {slot.Pose=i;UpdateCreateModName();}}
                            finally{ImGui.EndCombo();}
                        }
                    }
                }
                finally{ImGui.PopStyleVar();}
                PadPlan(10);
                using(fonts?.Small.Push())
                {
                    ImGui.PushStyleColor(ImGuiCol.Text,Muted);
                    try{ImGui.TextWrapped(slot.Race!=0
                        ?"Facial expressions aren’t copied from other races. Add a Lalafell expression afterwards using Animation tools."
                        :"These copy settings apply only to this animation.");}
                    finally{ImGui.PopStyleColor();}
                }
            }
        }
        finally{ImGui.EndChild();}
        ImGui.SetCursorScreenPos(p+new Vector2(14*scale,dimensions.Y-43*scale));
        if(Primary("Done",new Vector2(width,30*scale),out _))createModCopyPicker=null;
    }
}
