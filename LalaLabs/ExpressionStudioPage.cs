using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly ExpressionLibrary expressionLibrary;
    private bool studioSavedTab;
    private uint? studioEditing;
    private string studioName="";
    private string? studioEyes,studioMouth;
    private uint studioIcon;
    private bool studioCustomIcons;
    private string? studioPicker;
    private string studioSearch="";
    private CustomExpression? studioDelete;
    private bool studioPreview;
    private int studioPreviewEpoch;
    private (nint Address,int Index,string Race,string Face)? studioPreviewActor;
    private long studioPreviewCheck;
    private string studioStatus="";
    private VanillaExpression[]? studioSources;
    private Dictionary<string,HashSet<string>> studioFavourites=[];
    private Task studioFavouritesWrite=Task.CompletedTask;
    private bool studioFavouritesOnly;
    private string? studioGridKind;
    private int studioSourceFilter;
    private string? studioTag;
    private bool studioTagPopup;
    private bool studioResetSourceScroll;

    private IReadOnlyList<VanillaExpression> ExpressionChoices()=>emotes.Expressions()
        .Concat(expressionLibrary.Entries.Select(e=>new VanillaExpression(e.Id,e.Name,e.Icon,e.Library,e))).ToArray();

    private void OpenExpressionStudio()
    {
        EndTest();settingsOpen=helpOpen=changelogOpen=botEditorOpen=false;
        studioPicker=null;screen=Screen.ExpressionStudio;notice="";notification=null;
        if(studioIcon==0)studioIcon=emotes.Expressions().FirstOrDefault()?.Icon??0;
        if(studioSources is null)
        {
            var vanilla=emotes.Expressions().ToArray();var token=OperationToken;
            StartStage("Finding compatible facial poses…",.3f,
                RunDisk(()=>ExpressionSourceCatalog.Build(vanilla,facialConversion.NativeGameFile,token,message=>log.Warning(message))),
                sources=>studioSources=sources.Select(e=>e.Source is {} source&&emotes.CommandIcon(source.Command) is >0 and var icon?e with{Icon=icon}:e).ToArray(),Screen.ExpressionStudio);
        }
    }
    private void StudioChanged()
    {
        if(studioPreview)StopStudioPreview();
        studioStatus="Preview needs updating";
    }
    private void StopStudioPreview()
    {
        var redraw=studioPreview;var actor=studioPreviewActor;studioPreviewActor=null;
        var epoch=++studioPreviewEpoch;studioPreview=false;EndTest();studioStatus="Preview stopped";
        if(redraw&&!stopping)
            _=backgroundWork.Start(()=>framework.RunOnTick(()=>
            {
                if(penumbra.HasTemporaryTest||epoch!=studioPreviewEpoch)return;
                try{if(actor is {} original&&playback.IsPreviewActor(original.Address))penumbra.Redraw(original.Index);}
                catch(Exception ex) when(ex is UserNoticeException or InvalidOperationException){log.Debug(ex,"Expression preview character no longer available");}
            },cancellationToken:lifetime.Token));
    }
    private void MaintainExpressionStudioPreview()
    {
        if(studioPicker is not null&&screen!=Screen.ExpressionStudio)studioPicker=null;
        if(studioPreview&&(screen!=Screen.ExpressionStudio||settingsOpen||helpOpen||changelogOpen||testToken is null||testToken.IsCancellationRequested))
            StopStudioPreview();
        if(studioPreview&&studioPreviewActor is {} actor&&Environment.TickCount64>=studioPreviewCheck)
        {
            studioPreviewCheck=Environment.TickCount64+250;
            try
            {
                if(playback.StudioActor()!=actor || penumbra.HasTemporaryTest&&!penumbra.IsCurrent(actor.Index))
                    StopStudioPreview();
            }
            catch(Exception ex)when(ex is UserNoticeException or InvalidOperationException)
            {StopStudioPreview();log.Debug(ex,"Expression preview character or collection changed");}
        }
    }
    private CustomExpression StudioRecipe()=>new(studioEditing??0xfffffffeu,
        string.IsNullOrWhiteSpace(studioName)?"Preview":studioName.Trim(),studioIcon,studioEyes,studioMouth);

    private void DrawExpressionStudio()
    {
        var scale=Scale;PadPlan(12);var width=ImGui.GetContentRegionAvail().X;
        var top=ImGui.GetCursorScreenPos();
        ImGui.BeginDisabled(stage is not null);
        var back=DrawReviewButton("##studio-back",new Vector2(23,26)*scale);
        DrawGlyph(FontAwesomeIcon.ChevronLeft,top+new Vector2(11.5f,13)*scale,Accent);
        ImGui.EndDisabled();
        if(back){StopStudioPreview();screen=Screen.Welcome;return;}
        ImGui.SetCursorScreenPos(top+new Vector2(29,1)*scale);
        using(fonts?.Heading.Push())ImGui.TextUnformatted("Expression Studio");
        ImGui.SetCursorScreenPos(top+new Vector2(0,34)*scale);
        var half=(width-8*scale)/2;
        ImGui.BeginDisabled(stage is not null);
        if(StudioTab("Create##studio-tab",new Vector2(half,27*scale),!studioSavedTab))studioSavedTab=false;
        ImGui.SameLine(0,8*scale);
        if(StudioTab("My expressions##studio-tab",new Vector2(half,27*scale),studioSavedTab)){StopStudioPreview();studioSavedTab=true;}
        ImGui.EndDisabled();
        var tabLine=ImGui.GetItemRectMax().Y+3*scale;
        var x=top.X+(studioSavedTab?half+8*scale:0);
        ImGui.GetWindowDrawList().AddLine(new(top.X,tabLine),new(top.X+width,tabLine),Tint(.25f,.39f,.49f),scale);
        ImGui.GetWindowDrawList().AddLine(new(x,tabLine),new(x+half,tabLine),ImGui.GetColorU32(Accent),2*scale);
        PadPlan(6);
        if(expressionLibrary.Error is {} error){ImGui.TextColored(Amber,"Your expression library could not be read.");ImGui.TextWrapped(error);return;}
        if(studioSavedTab){DrawStudioLibrary(width);return;}
        ImGui.BeginDisabled(stage is not null);
        try
        {
            using(fonts?.Small.Push())ImGui.TextColored(Muted,"Mix facial parts to make your own expression.");
            PadPlan(6);
            var selectors=ImGui.GetCursorScreenPos();var selectorWidth=(width-8*scale)/2;
            StudioCard("Eyes & brows",FontAwesomeIcon.Eye,studioEyes,"Eyes, eyelids and eyebrows","eyes",selectorWidth);
            ImGui.SetCursorScreenPos(selectors+new Vector2(selectorWidth+8*scale,0));
            StudioCard("Mouth & cheeks",FontAwesomeIcon.Smile,studioMouth,"Mouth, jaw and cheeks","mouth",selectorWidth);
            ImGui.SetCursorScreenPos(selectors+new Vector2(0,67*scale));ImGui.Dummy(new Vector2(width,0));
            PadPlan(8);
            using(fonts?.Subtitle.Push())
            if(DrawReviewButton(studioPreview?"Stop preview":"Preview on character",new Vector2(width,32*scale)))
                Run(()=>{if(studioPreview)StopStudioPreview();else PreviewStudio();});
            var previewMin=ImGui.GetItemRectMin();var previewMax=ImGui.GetItemRectMax();
            using(fonts?.Subtitle.Push())
            {
                var label=studioPreview?"Stop preview":"Preview on character";
                DrawGlyph(studioPreview?FontAwesomeIcon.Stop:FontAwesomeIcon.Play,
                    new Vector2((previewMin.X+previewMax.X-ImGui.CalcTextSize(label).X)/2-12*scale,(previewMin.Y+previewMax.Y)/2),Accent);
            }
            if(stage is not null||studioStatus.Length>0)
            {
            PadPlan(2);
            using(fonts?.Small.Push())
            {
                ImGui.PushStyleColor(ImGuiCol.Text,studioPreview?Accent:Muted);
                Center(stage?.Label??studioStatus,studioPreview?Accent:Muted);ImGui.PopStyleColor();
            }
            }
            PadPlan(6);ImGui.Separator();PadPlan(6);
            var identity=ImGui.GetCursorScreenPos();
            var iconSize=new Vector2(52*scale);
            var iconClicked=ImGui.InvisibleButton("##studio-icon",iconSize);
            var iconHovered=ImGui.IsItemHovered();
            var identityDraw=ImGui.GetWindowDrawList();
            identityDraw.AddRectFilled(identity,identity+iconSize,Tint(.085f,.145f,.18f),8*scale);
            identityDraw.AddRect(identity,identity+iconSize,ImGui.GetColorU32(Accent with{W=iconHovered?.85f:.45f}),8*scale);
            if(iconHovered)ShowTooltip("Choose expression icon");
            if(iconClicked){studioSearch="";studioCustomIcons=ExpressionSymbolIcon.IsSymbol(studioIcon);studioPicker="icon";}
            ImGui.SetCursorScreenPos(identity+new Vector2(6*scale));
            DrawIcon(new("Expression icon",studioIcon,null,""),40*scale);
            var badge=identity+new Vector2(43,43)*scale;
            identityDraw.AddCircleFilled(badge,9*scale,Tint(.075f,.13f,.17f));
            DrawGlyph(FontAwesomeIcon.PencilAlt,badge,Accent);
            var nameLeft=identity.X+64*scale;
            ImGui.SetCursorScreenPos(new Vector2(nameLeft,identity.Y+2*scale));
            using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Expression name");
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(10,6)*scale);
            ImGui.SetCursorScreenPos(new Vector2(nameLeft,identity.Y+23*scale));
            ImGui.SetNextItemWidth(width-64*scale);ImGui.InputTextWithHint("##studio-name","Name your expression",ref studioName,80);
            ImGui.PopStyleVar();
            ImGui.SetCursorScreenPos(identity+new Vector2(0,60*scale));
            ImGui.BeginDisabled(string.IsNullOrWhiteSpace(studioName));
            if(Primary(studioEditing is null?"Save expression":"Save changes",new Vector2(width,36*scale),out var saveTextWidth))Run(SaveStudioExpression);
            var saveMin=ImGui.GetItemRectMin();var saveMax=ImGui.GetItemRectMax();
            DrawGlyph(FontAwesomeIcon.Save,new Vector2((saveMin.X+saveMax.X-saveTextWidth)/2-13*scale,(saveMin.Y+saveMax.Y)/2),Ink);
            ImGui.EndDisabled();
            if(studioEditing is not null)
            {
                PadPlan(6);
                if(DrawReviewButton("Start a new expression",new Vector2(width,28*scale)))
                    ResetStudioDraft();
            }
        }
        finally{ImGui.EndDisabled();}
        PadPlan(6);
    }
    private void StudioCard(string title,FontAwesomeIcon icon,string? stem,string description,string kind,float width)
    {
        var scale=Scale;var p=ImGui.GetCursorScreenPos();var size=new Vector2(width,67*scale);var d=ImGui.GetWindowDrawList();
        d.AddRectFilled(p,p+size,Tint(.085f,.145f,.18f),10*scale);d.AddRect(p,p+size,Tint(.24f,.39f,.48f),10*scale);
        DrawGlyph(icon,p+new Vector2(16,16)*scale,Accent);
        ImGui.SetCursorScreenPos(p+new Vector2(29,8)*scale);
        using(fonts?.Small.Push())ImGui.TextUnformatted(FitSingleLine(title,width-59*scale));
        if(ImGui.IsItemHovered())ShowTooltip(description);
        ImGui.SetCursorScreenPos(p+new Vector2(8,31)*scale);
        var label=StudioPartName(stem);
        var clicked=Primary("##studio-"+kind,new Vector2(width-16*scale,28*scale),out _ ,semibold:true);
        // Use the normal button input and frame, with a left-aligned selection.
        var a=ImGui.GetItemRectMin();var b=ImGui.GetItemRectMax();
        using(fonts?.Header.Push())d.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(a+new Vector2(8*scale,(b.Y-a.Y-ImGui.GetTextLineHeight())/2)),ImGui.GetColorU32(Ink),FitSingleLine(label,width-49*scale));
        if(ImGui.IsItemHovered())ShowTooltip(label+"\n"+description);
        if(clicked)
        {studioPicker=kind;studioSearch="";}
        DrawGlyph(FontAwesomeIcon.ChevronDown,p+new Vector2(width-21*scale,45*scale),Ink);
        ImGui.SetCursorScreenPos(p+new Vector2(width-28*scale,6*scale));
        if(ImGui.InvisibleButton("##reset-studio-"+kind,new Vector2(23,20)*scale))
        {if(kind=="eyes")studioEyes=null;else studioMouth=null;StudioChanged();}
        DrawGlyph(FontAwesomeIcon.UndoAlt,p+new Vector2(width-16.5f*scale,16*scale),Accent);
        if(ImGui.IsItemHovered())ShowTooltip("Reset to neutral");
        ImGui.SetCursorScreenPos(p);ImGui.Dummy(size);
    }
    private bool StudioTab(string label,Vector2 size,bool selectedTab)
    {
        using var font=(selectedTab?fonts?.Subtitle:fonts?.Body)?.Push();
        ImGui.PushStyleColor(ImGuiCol.Button,Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered,Accent with{W=.06f});
        ImGui.PushStyleColor(ImGuiCol.ButtonActive,Accent with{W=.1f});
        ImGui.PushStyleColor(ImGuiCol.Text,selectedTab?new Vector4(.92f,.96f,.99f,1):Muted);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,0);
        try{return ImGui.Button(label,size);}
        finally{ImGui.PopStyleVar();ImGui.PopStyleColor(4);}
    }
    private void DrawStudioLibrary(float width)
    {
        if(expressionLibrary.Entries.Count==0){PadPlan(15);ImGui.TextWrapped("No saved expressions yet. Create one to use it on your animations.");return;}
        foreach(var entry in expressionLibrary.Entries)
        {
            ImGui.PushID((int)entry.Id);
            DrawIcon(new(entry.Name,entry.Icon,null,""),28*Scale);ImGui.SameLine();
            using(fonts?.Subtitle.Push())ImGui.TextUnformatted(FitSingleLine(entry.Name,width-40*Scale));
            using(fonts?.Small.Push())ImGui.TextWrapped($"{StudioPartName(entry.Eyes)} eyes · {StudioPartName(entry.Mouth)} mouth");
            var third=(width-12*Scale)/3;
            ImGui.BeginDisabled(stage is not null);
            if(DrawReviewButton("Edit",new Vector2(third,28*Scale)))
            {studioEditing=entry.Id;studioName=entry.Name;studioIcon=entry.Icon;studioEyes=entry.Eyes;studioMouth=entry.Mouth;studioSavedTab=false;studioStatus="";}
            ImGui.SameLine(0,6*Scale);
            if(DrawReviewButton("Duplicate",new Vector2(third,28*Scale)))
                Run(()=>SaveStudioRecord(expressionLibrary.New(entry.Name.Length>73?entry.Name[..73]+" copy":entry.Name+" copy",entry.Icon,entry.Eyes,entry.Mouth),showLibrary:true));
            ImGui.SameLine(0,6*Scale);
            if(DrawReviewButton("Delete",new Vector2(third,28*Scale))){studioDelete=entry;studioPicker="delete";}
            ImGui.EndDisabled();PadPlan(10);ImGui.Separator();PadPlan(10);ImGui.PopID();
        }
    }
    private string StudioPartName(string? stem)=>stem is null?"Neutral":(studioSources??emotes.Expressions().ToArray()).FirstOrDefault(e=>e.Stem==stem)?.Name??stem;
    private void SaveStudioExpression()
    {
        var recipe=studioEditing is {} id?new CustomExpression(id,studioName.Trim(),studioIcon,studioEyes,studioMouth)
            :expressionLibrary.New(studioName,studioIcon,studioEyes,studioMouth);
        SaveStudioRecord(recipe);
    }
    private void ResetStudioDraft(bool showLibrary=false)
    {
        StopStudioPreview();studioEditing=null;studioName="";studioEyes=studioMouth=null;
        studioIcon=emotes.Expressions().FirstOrDefault()?.Icon??0;studioCustomIcons=false;
        studioPicker=null;studioStatus="";studioSavedTab=showLibrary;
    }
    private void SaveStudioRecord(CustomExpression recipe,bool showLibrary=false)
    {
        recipe.Validate();
        var token=OperationToken;
        StartStage("Saving expression…",.4f,RunDisk(()=>
        {
            // Validate every standard Lalafell face before publishing the recipe.
            foreach(var race in new[]{"c1101","c1201"})foreach(var face in new[]{"f0002","f0004"})
                ExpressionBuilder.Build(recipe,race,face,facialConversion.NativeGameFile,token);
            expressionLibrary.Save(recipe);return recipe;
        },writes:true),_=>{ResetStudioDraft(showLibrary);Notify("Expression saved",FontAwesomeIcon.CheckCircle);},Screen.ExpressionStudio);
    }
    private void DrawStudioPicker(Vector2 window,Vector2 size)
    {
        try
        {
        var scale=Scale;var kind=studioPicker!;var panelSize=new Vector2(Math.Min(340*scale,size.X-28*scale),Math.Min((kind=="delete"?190:410)*scale,size.Y-84*scale));
        var p=SnapToPixel(window+(size-panelSize)/2);var d=ImGui.GetWindowDrawList();
        d.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.02f,.04f,.06f,.72f),14*scale);
        d.AddRectFilled(p,p+panelSize,Tint(.065f,.115f,.15f),10*scale);d.AddRect(p,p+panelSize,Tint(.3f,.47f,.57f),10*scale);
        ImGui.SetCursorScreenPos(p+new Vector2(14,14)*scale);using(fonts?.Subtitle.Push())ImGui.TextUnformatted(kind switch{"eyes"=>"Choose eyes & brows","mouth"=>"Choose mouth & cheeks","icon"=>"Choose an icon",_=>"Delete expression?"});
        ImGui.SetCursorScreenPos(p+new Vector2(panelSize.X-35*scale,8*scale));
        if(DrawReviewButton("×##studio-picker",new Vector2(25*scale))){studioPicker=null;studioTagPopup=false;return;}
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false))
        {if(studioTagPopup)studioTagPopup=false;else studioPicker=null;return;}
        var width=panelSize.X-28*scale;
        if(kind=="delete")
        {
            ImGui.SetCursorScreenPos(p+new Vector2(14,50)*scale);ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
            ImGui.TextWrapped($"Delete “{studioDelete?.Name}” from My expressions? Animations already using it will keep their applied expression.");ImGui.PopTextWrapPos();
            ImGui.SetCursorScreenPos(p+new Vector2(14*scale,panelSize.Y-47*scale));
            if(DrawReviewButton("Cancel##studio-delete",new Vector2((width-8*scale)/2,32*scale)))studioPicker=null;
            ImGui.SameLine(0,8*scale);
            if(Primary("Delete##studio-confirm",new Vector2((width-8*scale)/2,32*scale),out _)&&studioDelete is {} entry)
            {
                studioPicker=null;Run(()=>StartStage("Deleting expression…",.4f,RunDisk(()=>{expressionLibrary.Delete(entry.Id);return true;},writes:true),_=>{if(studioEditing==entry.Id)studioEditing=null;},Screen.ExpressionStudio));
            }
            return;
        }
        var resetScroll=studioResetSourceScroll;studioResetSourceScroll=false;string? tooltip=null;
        if(studioGridKind!=kind){studioGridKind=kind;studioFavouritesOnly=false;studioTag=null;studioTagPopup=false;resetScroll=true;}
        var favourites=kind=="icon"?new HashSet<string>():studioFavourites.GetValueOrDefault(kind)??[];
        ImGui.BeginDisabled(studioTagPopup);
        try
        {
        ImGui.SetCursorScreenPos(p+new Vector2(14,48)*scale);
        var searchAt=ImGui.GetCursorScreenPos();var searchWidth=width-(kind=="icon"?0:72*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(29,7)*scale);
        ImGui.SetNextItemWidth(searchWidth);
        if(ImGui.InputTextWithHint("##studio-search",kind=="icon"?"Search icons":"Search expressions",ref studioSearch,80))resetScroll=true;
        var searchHeight=ImGui.GetItemRectSize().Y;
        ImGui.PopStyleVar();DrawGlyph(FontAwesomeIcon.Search,SnapToPixel(searchAt+new Vector2(14*scale,searchHeight/2)),Muted);
        if(kind!="icon")
        {
            var at=searchAt+new Vector2(searchWidth+6*scale,0);ImGui.SetCursorScreenPos(at);
            if(DrawReviewButton("##studio-tag-filter",new Vector2(30*scale,searchHeight),studioTag is not null))studioTagPopup=true;
            DrawGlyph(FontAwesomeIcon.Filter,at+new Vector2(15*scale,searchHeight/2),Accent);
            if(ImGui.IsItemHovered())tooltip="Filter by expression tags";
            at.X+=36*scale;ImGui.SetCursorScreenPos(at);
            if(DrawReviewButton("##studio-favourites-only",new Vector2(30*scale,searchHeight),studioFavouritesOnly))
            {studioFavouritesOnly=!studioFavouritesOnly;resetScroll=true;}
            DrawLibraryStar(at+new Vector2(15*scale,searchHeight/2),studioFavouritesOnly);
            if(ImGui.IsItemHovered())tooltip=studioFavouritesOnly?"Show all expressions":"Show favourites only";
        }
        var gridY=48*scale+searchHeight+10*scale;
        if(kind=="icon")
        {
            ImGui.SetCursorScreenPos(p+new Vector2(14*scale,gridY));var tabWidth=(width-8*scale)/2;
            if(StudioTab("Emote icons##icon-source",new Vector2(tabWidth,25*scale),!studioCustomIcons))
            {studioCustomIcons=false;resetScroll=true;}
            ImGui.SameLine(0,8*scale);
            if(StudioTab("Custom icons##icon-source",new Vector2(tabWidth,25*scale),studioCustomIcons))
            {studioCustomIcons=true;resetScroll=true;}
            var lineY=p.Y+gridY+28*scale;var lineX=p.X+14*scale+(studioCustomIcons?tabWidth+8*scale:0);
            d.AddLine(new(p.X+14*scale,lineY),new(p.X+14*scale+width,lineY),Tint(.25f,.39f,.49f),scale);
            d.AddLine(new(lineX,lineY),new(lineX+tabWidth,lineY),ImGui.GetColorU32(Accent),2*scale);
            gridY+=35*scale;
        }
        else
        {
            ImGui.SetCursorScreenPos(p+new Vector2(14*scale,gridY));
            var filterWidth=(width-8*scale)/3;
            for(var filter=0;filter<3;filter++)
            {
                if(filter>0)ImGui.SameLine(0,4*scale);
                var label=new[]{"All","Expressions","From emotes"}[filter];
                if(StudioTab(label+"##studio-source",new Vector2(filterWidth,24*scale),studioSourceFilter==filter))
                {studioSourceFilter=filter;resetScroll=true;}
            }
            gridY+=30*scale;
            if(studioTag is not null)
            {
                ImGui.SetCursorScreenPos(p+new Vector2(14*scale,gridY));
                using(fonts?.Small.Push())
                {
                    var chipWidth=ImGui.CalcTextSize(studioTag).X+30*scale;
                    if(DrawReviewButton(studioTag+"##active-studio-tag",new Vector2(chipWidth,22*scale),true))
                    {studioTag=null;resetScroll=true;}
                    else DrawGlyph(FontAwesomeIcon.Times,p+new Vector2(14*scale+chipWidth-9*scale,gridY+11*scale),Accent);
                    if(ImGui.IsItemHovered())tooltip="Remove tag filter";
                }
                gridY+=28*scale;
            }
        }
        ImGui.SetCursorScreenPos(p+new Vector2(14*scale,gridY));
        var shown=ImGui.BeginChild("studio-source-grid-"+kind,new Vector2(width,panelSize.Y-gridY-14*scale),false,
            ImGuiWindowFlags.AlwaysVerticalScrollbar);
        try
        {
            if(!shown)return;
            if(resetScroll)ImGui.SetScrollY(0);
            var entries=(kind=="icon"?(studioCustomIcons?ExpressionSymbolIcon.Choices:emotes.Expressions()):studioSources??[])
                .Where(e=>kind=="icon"||(e.IsAuthored?studioSourceFilter==0&&(kind=="mouth"?e.Authored is not null:e.AuthoredEye is not null):
                    (e.Source is null?studioSourceFilter!=2:studioSourceFilter!=1)
                    &&(e.Source is null||(kind=="eyes"?e.Source.Eyes:e.Source.Mouth))))
                .Where(e=>(kind=="icon"?(studioCustomIcons?ExpressionSymbolIcon.Find(e.Icon)!.Matches(studioSearch):e.Name.Contains(studioSearch,StringComparison.OrdinalIgnoreCase))
                    :ExpressionSourceCatalog.Matches(e,kind,studioSearch,studioTag))&&(!studioFavouritesOnly||favourites.Contains(e.Stem))).ToArray();
            var gap=6*scale;var tileSize=new Vector2((ImGui.GetContentRegionAvail().X-2*gap)/3,(kind=="icon"?79:98)*scale);
            var origin=ImGui.GetCursorScreenPos();var neutral=kind!="icon"&&!studioFavouritesOnly&&studioSourceFilter!=2
                &&ExpressionSourceCatalog.Matches(null,kind,studioSearch,studioTag);var total=entries.Length+(neutral?1:0);
            for(var i=0;i<total;i++)
            {
                var item=neutral&&i==0?null:entries[i-(neutral?1:0)];
                var at=origin+new Vector2(i%3*(tileSize.X+gap),i/3*(tileSize.Y+gap));
                ImGui.SetCursorScreenPos(at);ImGui.PushID(item?.Stem??"neutral");
                var clicked=ImGui.InvisibleButton("##expression-tile",tileSize);var hovered=ImGui.IsItemHovered();
                var selectedTile=kind=="icon"?item?.Icon==studioIcon:(kind=="eyes"?studioEyes:studioMouth)==item?.Stem;
                var starAt=at+new Vector2(tileSize.X-12*scale,11*scale);
                var starHover=item is not null&&kind!="icon"&&ImGui.IsMouseHoveringRect(starAt-new Vector2(10*scale),starAt+new Vector2(10*scale));
                var tileDraw=ImGui.GetWindowDrawList();
                tileDraw.AddRectFilled(at,at+tileSize,selectedTile||hovered?Tint(.12f,.23f,.29f):Tint(.085f,.145f,.18f),8*scale);
                tileDraw.AddRect(at,at+tileSize,selectedTile?ImGui.GetColorU32(Accent):Tint(.24f,.39f,.48f),8*scale);
                if(selectedTile)DrawGlyph(FontAwesomeIcon.CheckCircle,at+new Vector2(12,11)*scale,Accent);
                if(item is null)DrawGlyph(FontAwesomeIcon.UndoAlt,at+new Vector2(tileSize.X/2,29*scale),Accent);
                else
                {
                    ImGui.SetCursorScreenPos(at+new Vector2((tileSize.X-30*scale)/2,13*scale));DrawIcon(new(item.Name,item.Icon,null,""),30*scale);
                    if(kind!="icon")DrawLibraryStar(starAt,favourites.Contains(item.Stem));
                }
                using(fonts?.Small.Push())
                {
                    var name=item?.Name??"Neutral";
                    var textWidth=tileSize.X-8*scale;var text=ImGui.CalcTextSize(name,false,textWidth);
                    var textAt=SnapToPixel(at+new Vector2(Math.Max(4*scale,(tileSize.X-text.X)/2),47*scale));
                    tileDraw.PushClipRect(at,at+new Vector2(tileSize.X,(kind=="icon"?79:77)*scale),true);
                    try{tileDraw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),textAt,ImGui.GetColorU32(selectedTile?new Vector4(.92f,.96f,.99f,1):Muted),name,textWidth);}
                    finally{tileDraw.PopClipRect();}
                }
                if(kind!="icon")
                {
                    using(fonts?.Small.Push())
                    {
                        var badge=item?.IsAuthored==true?(item.IsTrial?"Test":"Custom"):item?.Source is null?"Expression":"Emote";
                        var badgeWidth=ImGui.CalcTextSize(badge).X+10*scale;
                        var badgeAt=at+new Vector2((tileSize.X-badgeWidth)/2,80*scale);
                        var badgeColor=item?.IsAuthored==true?(item.IsTrial?Amber:new Vector4(.75f,.68f,.9f,1)):
                            item?.Source is null?new Vector4(.57f,.69f,.77f,1):new Vector4(.48f,.85f,.77f,1);
                        tileDraw.AddRectFilled(badgeAt,badgeAt+new Vector2(badgeWidth,14*scale),ImGui.GetColorU32(badgeColor with{W=.12f}),6*scale);
                        tileDraw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(badgeAt+new Vector2(5,0)*scale),ImGui.GetColorU32(badgeColor),badge);
                    }
                }
                if(hovered&&!starHover&&kind!="icon")
                {
                    var tags=ExpressionSourceCatalog.TagsFor(item?.Stem,kind);
                    tooltip=(item?.Name??"Neutral")+(tags.Length>0?"\n"+string.Join(" · ",tags):"")+"\n"
                        +(item?.IsAuthored==true?(item.IsTrial?"Experimental custom pose\nPlease review its appearance in-game.":"Custom facial pose"):
                            item?.Source is {} source?source.Tooltip:"Standalone vanilla expression");
                }
                if(hovered&&starHover)tooltip=favourites.Contains(item!.Stem)?"Remove from favourites":"Add to favourites";
                if(clicked)
                {
                    if(starHover)
                    {
                        if(!favourites.Add(item!.Stem))favourites.Remove(item.Stem);
                        studioFavourites[kind]=favourites;SaveStudioFavourites();
                    }
                    else
                    {
                        if(kind=="eyes")studioEyes=item?.Stem;else if(kind=="mouth")studioMouth=item?.Stem;else if(item is not null)studioIcon=item.Icon;
                        if(kind!="icon")StudioChanged();studioPicker=null;
                    }
                }
                ImGui.PopID();
            }
            ImGui.SetCursorScreenPos(origin+new Vector2(0,((total+2)/3)*(tileSize.Y+gap)));
            if(total==0)
                using(fonts?.Small.Push())ImGui.TextWrapped(kind=="icon"?"No icons match your search.":studioFavouritesOnly?"No favourite expressions match.":"No expressions match your search and filters.");
            ImGui.Dummy(new Vector2(1));
        }
        finally{ImGui.EndChild();}
        }
        finally{ImGui.EndDisabled();}
        if(studioTagPopup&&kind!="icon")
        {
            ImGui.SetCursorScreenPos(p);
            var layer=ImGui.BeginChild("studio-tag-filter-layer",panelSize,false,
                ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
            try{if(layer)DrawStudioTagFilter(p,panelSize,kind);}finally{ImGui.EndChild();}
            return;
        }
        if(tooltip is not null)
        {
            ImGui.SetCursorScreenPos(window+Vector2.One);
            var layer=ImGui.BeginChild("studio-picker-tooltip",size-new Vector2(2),false,
                ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
            try{if(layer)DrawWindowTooltip(tooltip,window,size);}finally{ImGui.EndChild();}
        }
    }
        finally
        {
            // Keep the entire picker draggable from unused space, including
            // empty search results and the nested filter popup.
            if(studioPicker is not null&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)
                &&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive()
                &&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)&&ImGui.IsMouseHoveringRect(window,window+size))
            {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
        }
    }
    private void DrawStudioTagFilter(Vector2 panel,Vector2 panelSize,string kind)
    {
        var scale=Scale;var tags=ExpressionSourceCatalog.AvailableTags(kind);
        var width=panelSize.X-28*scale;var rows=(tags.Length+1)/2;
        var height=Math.Min((76+rows*27)*scale,panelSize.Y-20*scale);var at=SnapToPixel(panel+new Vector2(14*scale,(panelSize.Y-height)/2));
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(panel,panel+panelSize,Tint(.02f,.04f,.06f,.7f),10*scale);
        draw.AddRectFilled(at,at+new Vector2(width,height),Tint(.065f,.115f,.15f),8*scale);
        draw.AddRect(at,at+new Vector2(width,height),Tint(.3f,.47f,.57f),8*scale);
        ImGui.SetCursorScreenPos(at+new Vector2(10,10)*scale);
        using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Filter expressions");
        ImGui.SetCursorScreenPos(at+new Vector2(width-29*scale,5*scale));
        if(DrawReviewButton("##close-studio-tags",new Vector2(24*scale)))studioTagPopup=false;
        DrawGlyph(FontAwesomeIcon.Times,at+new Vector2(width-17*scale,17*scale),Muted);
        ImGui.SetCursorScreenPos(at+new Vector2(10,38)*scale);
        var shown=ImGui.BeginChild("studio-tag-options",new Vector2(width-20*scale,height-76*scale),false);
        try
        {
            if(shown)
            {
                var origin=ImGui.GetCursorScreenPos();var column=(ImGui.GetContentRegionAvail().X-6*scale)/2;
                for(var i=0;i<tags.Length;i++)
                {
                    ImGui.SetCursorScreenPos(origin+new Vector2(i%2*(column+6*scale),i/2*27*scale));
                    using(fonts?.Small.Push())
                    if(DrawReviewButton(tags[i]+"##studio-tag-choice",new Vector2(column,23*scale),studioTag==tags[i]))
                    {studioTag=tags[i];if(studioTag is "Test" or "Custom")studioSourceFilter=0;studioTagPopup=false;studioResetSourceScroll=true;}
                }
                ImGui.SetCursorScreenPos(origin+new Vector2(0,rows*27*scale));ImGui.Dummy(Vector2.One);
            }
        }
        finally{ImGui.EndChild();}
        ImGui.SetCursorScreenPos(at+new Vector2(10*scale,height-29*scale));
        if(DrawReviewButton("Show all tags##studio-clear-tags",new Vector2(width-20*scale,23*scale)))
        {studioTag=null;studioTagPopup=false;studioResetSourceScroll=true;}
    }
    private void SaveStudioFavourites()
    {
        var snapshot=studioFavourites.ToDictionary(p=>p.Key,p=>new HashSet<string>(p.Value,StringComparer.Ordinal));
        var previous=studioFavouritesWrite;
        studioFavouritesWrite=backgroundWork.Start(async()=>
        {
            try{await previous.ConfigureAwait(false);}catch{ /* A failed earlier write must not prevent a retry. */ }
            try{await Task.Run(()=>expressionLibrary.SaveFavourites(snapshot)).ConfigureAwait(false);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){log.Warning(ex,"Could not save Expression Studio favourites");}
        });
    }
    private void PreviewStudio()
    {
        if(PenumbraStatus!=Readiness.Ready)throw new UserNoticeException("Enable Penumbra before previewing an expression.");
        penumbra.CheckExpressionStudioApi();
        studioPreviewEpoch++;
        EndTest();var recipe=StudioRecipe();recipe.Validate();
        var actor=playback.StudioActor();var happy=emotes.Expressions().FirstOrDefault(e=>e.Stem=="happysmile")
            ??throw new UserNoticeException("The vanilla smile preview is unavailable.");
        studioPreviewActor=actor;studioPreviewCheck=0;
        var modRoot=penumbra.Directory();var previewKey=ExpressionPreviewMod.Key(pi.GetPluginConfigDirectory());
        testToken=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=testToken.Token;
        async Task<bool> Work()
        {
            var assets=await RunDisk(()=>
            {
                var files=new Dictionary<string,byte[]>();
                foreach(var face in new[]{actor.Face})
                {
                    var bytes=ExpressionBuilder.Build(recipe,actor.Race,face,facialConversion.NativeGameFile,token,nativeIdentity:true);
                    files[$"chara/human/{actor.Race}/animation/{face}/nonresident/happysmile.pap"]=bytes;
                }
                return files;
            }).ConfigureAwait(false);
            Dictionary<string,string> paths=[];
            await penumbra.WithPreviewLease(framework,()=>playback.StudioActor().Index,previewKey,lease=>
            {
                if(playback.StudioActor()!=actor)throw new UserNoticeException("Your character changed. Preview again.");
                if(!Path.GetFullPath(penumbra.Directory()).Equals(Path.GetFullPath(modRoot),StringComparison.OrdinalIgnoreCase))
                    throw new UserNoticeException("Your Penumbra mod folder changed. Preview again.");
                penumbra.PrepareExpressionStudio(actor.Address,actor.Index,token,lease);
                return true;
            },token,installedExpression:true,prepare:async()=>
            {
                paths=await RunDisk(()=>ExpressionPreviewMod.Publish(modRoot,previewKey,assets,token),writes:true).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await playback.PreviewStudioFace(paths,actor,happy.Id,token).ConfigureAwait(false);
            return true;
        }
        studioPreview=true;
        StartStage("Preparing expression preview…",.4f,backgroundWork.Start(Work),_=>studioStatus="Preview active",Screen.ExpressionStudio);
    }
}
