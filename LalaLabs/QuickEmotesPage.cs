using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private string? quickDragEntry;
    private bool quickDragActive;
    private string? quickCategoryAction;
    private string quickCategoryName="",quickCategoryDestination="";
    private int quickRevision;
    private int quickEntriesRevision=-1;
    private string? quickEntriesCategory;
    private QuickEmoteEntry[] quickCategoryEntries=[];
    private QuickEntryEditor? quickEntryEditor;
    private sealed class QuickEntryEditor(QuickEmoteEntry entry,bool adding)
    {
        internal readonly QuickEmoteEntry Entry=entry;
        internal readonly bool Adding=adding;
        internal Task<QuickResolved>? Loading;
        internal QuickResolved? Resolved;
        internal ModOptionConditions? Conditions;
        internal Dictionary<string,IReadOnlyList<string>> Baseline=[];
        internal IReadOnlyDictionary<string,(string[] Options,int Kind)> Available=new Dictionary<string,(string[],int)>();
        internal ModOptionConditions.ExtraGroup[] Groups=[];
        internal string? Error;
        internal bool PlaybackOptionsOpen;
        internal bool PendingOptionsLoad;
        internal CancellationTokenSource? Cancellation;
        internal string ReplaceId="";
        internal AnimationMenu? ReturnMenu;
    }
    private QuickEmoteEntry[] QuickEntries()
    {
        var category=quickEmotes.Current.Id;
        if(quickEntriesRevision!=quickRevision||quickEntriesCategory!=category)
        {quickCategoryEntries=quickEmotes.Entries.Where(e=>e.Category==category).ToArray();quickEntriesCategory=category;quickEntriesRevision=quickRevision;}
        return quickCategoryEntries;
    }
    private void EditQuickLibrary(){quickRevision++;QuickChanged();}
    private void OpenQuickEmotes()
    {
        if(stage is not null)return;
        if(testing is not null||expressQueue is not null||modBatch is not null||screen is Screen.Plan or Screen.Rescan
            ||livePoseEdit is not null||manualLipEdit is not null||studioPreview||vfxLibrary is not null||tailMovementEdit is not null
            ||PromptOpen&&quickEntryEditor is null&&quickCategoryAction is null)
        {Notify("Finish the current animation edit or conversion before opening Quick Emotes settings.");return;}
        if(activeReviewTest is not null)EndTest();
        settingsOpen=helpOpen=changelogOpen=botEditorOpen=false;
        screen=Screen.QuickEmotes;quickBarOpen=false;notice="";notification=null;
    }
    private bool QuickIcon(string id,FontAwesomeIcon icon,Vector2 size,string hint,bool enabled=true)
    {
        var at=ImGui.GetCursorScreenPos();ImGui.BeginDisabled(!enabled);
        var clicked=DrawReviewButton("##quick-"+id,size);var hover=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
        DrawGlyph(icon,at+size/2,enabled?Accent:Muted with{W=.4f});
        if(hover){if(docked||PromptOpen)ImGui.SetTooltip(hint);else ShowTooltip(hint);}return clicked;
    }
    private string QuickCategoryLabel(string id)
    {
        var index=quickEmotes.Categories.FindIndex(c=>c.Id==id);
        return index<0?"Choose category":$"{index+1} · {quickEmotes.Categories[index].Name}";
    }
    private void QuickCategoryCombo(string id,float width)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(8,6)*Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,6*Scale);
        ImGui.SetNextItemWidth(width);
        if(ImGui.BeginCombo("##quick-category-"+id,QuickCategoryLabel(quickEmotes.Current.Id)))
        {
            foreach(var category in quickEmotes.Categories)
                if(ImGui.Selectable(QuickCategoryLabel(category.Id)+"##"+category.Id,category.Id==quickEmotes.SelectedCategory))
                {quickEmotes.SelectedCategory=category.Id;EditQuickLibrary();}
            ImGui.EndCombo();
        }
        ImGui.PopStyleVar(2);
    }
    private void DrawQuickEmotesPage()
    {
        var scale=Scale;PadPlan(12);
        var width=ImGui.GetContentRegionAvail().X;var top=ImGui.GetCursorScreenPos();
        var bottom=top.Y+ImGui.GetContentRegionAvail().Y-12*scale;
        var compact=(bottom-top.Y)<470*scale;
        var tiny=(bottom-top.Y)<410*scale;
        if(QuickIcon("back",FontAwesomeIcon.ChevronLeft,new(23*scale,26*scale),"Back to home")){screen=Screen.Welcome;return;}
        ImGui.SetCursorScreenPos(top+new Vector2(30,1)*scale);
        using(fonts?.Heading.Push())ImGui.TextUnformatted("Quick Emotes");
        ImGui.SetCursorScreenPos(top+new Vector2(width-40*scale,2*scale));
        var enabled=quickEmotes.Enabled;ImGui.BeginDisabled(quickLoadBlocked);
        if(QuickEnableSwitch(ref enabled))
        {quickEmotes.Enabled=enabled;EditQuickLibrary();if(!enabled){StopQuickDockPreview();quickBarOpen=false;StopQuickPlayback();}}
        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(SnapToPixel(top+new Vector2(width-78*scale,0)));
        ImGui.BeginDisabled(!quickEmotes.Enabled);
        var openPanelSettings=ImGui.InvisibleButton("##quick-panel-settings",new Vector2(26*scale));
        var settingsMin=ImGui.GetItemRectMin();var settingsMax=ImGui.GetItemRectMax();
        var settingsHovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        var settingsDraw=ImGui.GetWindowDrawList();
        settingsDraw.AddRectFilled(settingsMin,settingsMax,Tint(.065f,.13f,.21f),7*scale);
        settingsDraw.AddRect(settingsMin,settingsMax,ImGui.GetColorU32(Accent with{W=settingsHovered?.8f:.48f}),7*scale);
        DrawGlyph(FontAwesomeIcon.Cog,(settingsMin+settingsMax)/2,Accent);
        if(settingsHovered)ShowTooltip("Panel settings");
        ImGui.EndDisabled();
        if(openPanelSettings)
        {quickDragEntry=null;quickDragActive=false;screen=Screen.QuickEmoteSettings;return;}
        var error=quickSettingsError??quickPlaybackError;
        var layoutY=39*scale;
        if(error is not null)
        {
            ImGui.SetCursorScreenPos(top+new Vector2(0,layoutY));
            using(fonts?.Small.Push())ImGui.TextColored(Amber,"Quick Emotes needs attention");
            if(ImGui.IsItemHovered())ShowTooltip(error);
            layoutY+=20*scale;
        }
        ImGui.BeginDisabled(!quickEmotes.Enabled);
        var draw=ImGui.GetWindowDrawList();
        var heading=top+new Vector2(0,layoutY);
        ImGui.SetCursorScreenPos(heading);using(fonts?.Header.Push())ImGui.TextColored(QuickHeading,"Emotes");
        var categoryAt=heading+new Vector2(0,25*scale);
        ImGui.SetCursorScreenPos(categoryAt);
        QuickCategoryCombo("editor",Math.Max(50*scale,width-72*scale));
        ImGui.SetCursorScreenPos(categoryAt+new Vector2(width-64*scale,0));
        if(QuickIcon("add-category",FontAwesomeIcon.Plus,new(28*scale),"Add category")){quickCategoryName="";quickCategoryAction="Add";}
        ImGui.SetCursorScreenPos(categoryAt+new Vector2(width-30*scale,0));
        if(QuickIcon("manage-category",FontAwesomeIcon.EllipsisH,new(28*scale),"Rename, reorder or delete category"))quickCategoryAction="Manage";
        var entries=QuickEntries();
        using(fonts?.Small.Push())
        {
            var count=$"{entries.Length} {(entries.Length==1?"entry":"entries")}";var text=ImGui.CalcTextSize(count);
            draw.AddText(SnapToPixel(heading+new Vector2(width-text.X,2*scale)),ImGui.GetColorU32(Muted),count);
            DrawQuickDockPreviewButton(heading,width,heading+new Vector2(width-text.X-118*scale,-3*scale));
        }
        var listStart=categoryAt+new Vector2(0,38*scale);
        var rowStep=(tiny?44:compact?47:52)*scale;
        var listRoom=Math.Max(24*scale,bottom-listStart.Y-43*scale);
        var listHeight=Math.Min(Math.Max(48*scale,entries.Length*rowStep+8*scale),listRoom);
        draw.AddRectFilled(listStart,listStart+new Vector2(width,listHeight),Tint(.07f,.125f,.17f),7*scale);
        draw.AddRect(listStart,listStart+new Vector2(width,listHeight),ImGui.GetColorU32(Accent with{W=.35f}),7*scale);
        ImGui.SetCursorScreenPos(listStart);
        var shown=BeginPageScroll("quick-entry-list",listHeight);
        try
        {
            if(shown)
            {
                ImGui.Indent(7*scale);var listOrigin=ImGui.GetCursorScreenPos()+new Vector2(0,4*scale);
                if(entries.Length==0)
                {ImGui.SetCursorScreenPos(listOrigin+new Vector2(5*scale,8*scale));using(fonts?.Small.Push())ImGui.TextColored(Muted,"Add animations from Animation tools.");}
                var first=Math.Max(0,(int)(ImGui.GetScrollY()/rowStep)-1);
                var last=Math.Min(entries.Length,first+(int)Math.Ceiling(listHeight/rowStep)+2);
                for(var i=first;i<last;i++)
                {
                    var entry=entries[i];var at=listOrigin+new Vector2(0,i*rowStep);var inner=width-14*scale;
                    ImGui.PushID(entry.Id);ImGui.SetCursorScreenPos(at);
                    var rowDraw=ImGui.GetWindowDrawList();
                    if(i>0)rowDraw.AddLine(at-new Vector2(0,2*scale),at+new Vector2(inner,-2*scale),ImGui.GetColorU32(Accent with{W=.2f}));
                    ImGui.InvisibleButton("##drag",new Vector2(18*scale,rowStep-3*scale));
                    DrawGlyph(FontAwesomeIcon.GripVertical,at+new Vector2(8*scale,(rowStep-3*scale)/2),Muted);
                    if(quickDragEntry is null&&ImGui.IsItemHovered())ShowTooltip("Drag to rearrange");
                    if(ImGui.IsItemActivated()){quickDragEntry=entry.Id;quickDragActive=false;}
                    if(quickDragActive&&quickDragEntry==entry.Id)rowDraw.AddRectFilled(at,at+new Vector2(inner,rowStep-3*scale),ImGui.GetColorU32(Accent with{W=.08f}),5*scale);
                    var icon=(compact?29:32)*scale;
                    ImGui.SetCursorScreenPos(at+new Vector2(22*scale,(rowStep-3*scale-icon)/2));DrawIcon(new(entry.Name,entry.Icon,null,""),icon);
                    var textWidth=Math.Max(20*scale,inner-122*scale);
                    using(fonts?.Subtitle.Push())rowDraw.AddText(SnapToPixel(at+new Vector2(60,5)*scale),ImGui.GetColorU32(QuickHeading),FitSingleLine(entry.Name,textWidth));
                    var context=entry.ModName+" · "+ReviewOptionLabel(entry.OptionLabel).Name;
                    using(fonts?.Small.Push())rowDraw.AddText(SnapToPixel(at+new Vector2(60,25)*scale),ImGui.GetColorU32(Muted),FitSingleLine(context,textWidth));
                    if(quickDragEntry is null&&!PromptOpen&&ImGui.IsWindowHovered()&&ImGui.IsMouseHoveringRect(at+new Vector2(58*scale,0),at+new Vector2(inner-62*scale,rowStep)))ShowTooltip(entry.Name+"\n"+context);
                    ImGui.SetCursorScreenPos(at+new Vector2(inner-55*scale,(rowStep-29*scale)/2));
                    if(QuickIcon("edit",FontAwesomeIcon.PencilAlt,new(25*scale),"Edit Quick Emote"))Run(()=>OpenQuickEntry(entry));
                    ImGui.SetCursorScreenPos(at+new Vector2(inner-26*scale,(rowStep-29*scale)/2));
                    if(QuickToolbarIcon("delete",FontAwesomeIcon.TrashAlt,new(25*scale),"Remove from Quick Emotes")){quickEmotes.Entries.Remove(entry);EditQuickLibrary();}
                    ImGui.PopID();
                }
                DrawQuickEntryDropTarget(entries,listOrigin,listStart,new Vector2(width,listHeight),rowStep,width-14*scale);
                ImGui.SetCursorScreenPos(listOrigin+new Vector2(0,Math.Max(entries.Length*rowStep,40*scale)));ImGui.Dummy(Vector2.One);ImGui.Unindent(7*scale);
            }
        }
        finally{EndPageScroll();}
        DrawQuickEntryDragPreview(entries);
        if(!ImGui.IsMouseDown(ImGuiMouseButton.Left)||PromptOpen){quickDragEntry=null;quickDragActive=false;}
        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(new Vector2(top.X,bottom-32*scale));
        if(Primary("Done##quick-emotes",new Vector2(width,32*scale),out _))screen=Screen.Welcome;
    }
    private void DrawQuickCategoryDialog(Vector2 window,Vector2 windowSize)
    {
        var scale=Scale;var current=quickEmotes.Current;var mode=quickCategoryAction!;
        var dimensions=new Vector2(Math.Min(300*scale,windowSize.X-30*scale),(mode=="Manage"?202:174)*scale);
        var at=SnapToPixel(window+(windowSize-dimensions)/2);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window,window+windowSize,Tint(.02f,.04f,.06f,.7f),14*scale);
        draw.AddRectFilled(at,at+dimensions,Tint(.065f,.115f,.15f),9*scale);draw.AddRect(at,at+dimensions,Tint(.3f,.47f,.57f),9*scale);
        ImGui.SetCursorScreenPos(at+new Vector2(14,12)*scale);using(fonts?.Subtitle.Push())ImGui.TextUnformatted(mode=="Manage"?current.Name:mode+" category");
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)){quickCategoryAction=null;return;}
        var width=dimensions.X-28*scale;ImGui.SetCursorScreenPos(at+new Vector2(14,43)*scale);
        if(mode=="Manage")
        {
            if(DrawReviewButton("Rename",new(width,28*scale))){quickCategoryName=current.Name;quickCategoryAction="Rename";}
            var index=quickEmotes.Categories.IndexOf(current);
            ImGui.SetCursorScreenPos(at+new Vector2(14,78)*scale);
            if(DrawReviewButton("Move earlier",new((width-6*scale)/2,28*scale))&&index>0)
            {quickEmotes.Categories.Remove(current);quickEmotes.Categories.Insert(index-1,current);EditQuickLibrary();}
            ImGui.SameLine(0,6*scale);
            if(DrawReviewButton("Move later",new((width-6*scale)/2,28*scale))&&index<quickEmotes.Categories.Count-1)
            {quickEmotes.Categories.Remove(current);quickEmotes.Categories.Insert(index+1,current);EditQuickLibrary();}
            ImGui.SetCursorScreenPos(at+new Vector2(14,113)*scale);ImGui.BeginDisabled(quickEmotes.Categories.Count<=1);
            if(DrawReviewButton("Delete category…",new(width,28*scale))){quickCategoryDestination=quickEmotes.Categories.First(c=>c!=current).Id;quickCategoryAction="Delete";}
            ImGui.EndDisabled();ImGui.SetCursorScreenPos(at+new Vector2(14,162)*scale);
            if(DrawReviewButton("Done",new(width,28*scale)))quickCategoryAction=null;
        }
        else
        {
            if(mode=="Delete")
            {
                using(fonts?.Small.Push())ImGui.TextWrapped("Move this category’s emotes to:");
                // Text advances to the parent window's left edge; anchor this
                // control explicitly inside the drawn category dialog.
                ImGui.SetCursorScreenPos(at+new Vector2(14,64)*scale);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(9,6)*scale);
                ImGui.SetNextItemWidth(width);
                if(ImGui.BeginCombo("##quick-category-destination",QuickCategoryLabel(quickCategoryDestination)))
                {foreach(var c in quickEmotes.Categories.Where(c=>c!=current))if(ImGui.Selectable(QuickCategoryLabel(c.Id)+"##"+c.Id,c.Id==quickCategoryDestination))quickCategoryDestination=c.Id;ImGui.EndCombo();}
                ImGui.PopStyleVar();
            }
            else{ImGui.SetNextItemWidth(width);ImGui.InputTextWithHint("##quick-category-name","Category name",ref quickCategoryName,40);}
            var valid=mode=="Delete"||!string.IsNullOrWhiteSpace(quickCategoryName)&&!quickEmotes.Categories.Any(c=>c.Id!=(mode=="Rename"?current.Id:"")&&c.Name.Equals(quickCategoryName.Trim(),StringComparison.OrdinalIgnoreCase));
            ImGui.SetCursorScreenPos(at+new Vector2(14,133)*scale);
            if(DrawReviewButton("Cancel##quick-category",new(80*scale,28*scale)))quickCategoryAction=null;
            ImGui.SameLine(0,6*scale);ImGui.BeginDisabled(!valid);
            if(Primary(mode=="Delete"?"Move & delete":"Save##quick-category",new(width-86*scale,28*scale),out _))
            {
                if(mode=="Delete")quickEmotes.RemoveCategory(current.Id,quickCategoryDestination);
                else if(mode=="Rename")current.Name=quickCategoryName.Trim();
                else{var added=new QuickEmoteCategory{Name=quickCategoryName.Trim()};quickEmotes.Categories.Add(added);quickEmotes.SelectedCategory=added.Id;}
                EditQuickLibrary();quickCategoryAction=null;
            }
            ImGui.EndDisabled();
        }
        QuickOverlayDrag(window,windowSize);
    }
    private void QuickOverlayDrag(Vector2 window,Vector2 size)
    {
        if(ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive()
            &&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)&&ImGui.IsMouseHoveringRect(window,window+size))
        {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
    }
}
