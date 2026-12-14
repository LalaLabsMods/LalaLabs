using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly VanillaModSlot[] createModSlots = [new(), new(), new()];
    private int createModPickerSlot;
    private int? createModCopyPicker;
    private VanillaModSource? createModSource => createModSlots[createModPickerSlot].Source;
    private VanillaModSource[] createModSources=[];
    private Task<VanillaModSource[]>? createModCatalogue;
    private VanillaModCreationAttempt? createModAttempt;
    private VanillaModSource[] createModFiltered=[];
    private (VanillaModSource[] Sources,string Search,int Type,bool FavouritesOnly)? createModFilter;
    private string createModName="",createModSearch="";
    private bool createModPicker,createModFavouritesOnly,createModNameEdited,createModResetScroll;
    private int createModType;
    private void OpenCreateMod()
    {
        EndTest();ClearModBatch();selected=null;review=null;plan?.Writer.Dispose();plan=null;
        settingsOpen=helpOpen=changelogOpen=botEditorOpen=false;
        studioFavourites.TryAdd("vanilla-mod",[]);
        if(createModSources.Length==0&&createModCatalogue is null)
            createModCatalogue=backgroundWork.Start(()=>Task.Factory.StartNew(()=>
            {Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;return emotes.CreationSources(lifetime.Token);},
                lifetime.Token,TaskCreationOptions.LongRunning,TaskScheduler.Default));
        createModPicker=false;createModCopyPicker=null;createModFilter=null;
        screen=Screen.CreateMod;notice="";notification=null;
    }
    private void DrawCreateMod()
    {
        if(createModCatalogue is {IsCompleted:true} catalogue)
        {
            createModCatalogue=null;
            Run(()=>{createModSources=catalogue.GetAwaiter().GetResult();createModFilter=null;});
        }
        var scale=Scale;PadPlan(12);var width=ImGui.GetContentRegionAvail().X;var top=ImGui.GetCursorScreenPos();
        if(DrawReviewButton("##create-mod-back",new Vector2(23,26)*scale)){screen=Screen.Welcome;return;}
        DrawGlyph(FontAwesomeIcon.ChevronLeft,top+new Vector2(11.5f,13)*scale,Accent);
        ImGui.SetCursorScreenPos(top+new Vector2(29,1)*scale);using(fonts?.Heading.Push())ImGui.TextUnformatted("Create a mod");
        ImGui.SetCursorScreenPos(top+new Vector2(0,43)*scale);
        ImGui.PushStyleColor(ImGuiCol.Text,Muted);
        ImGui.TextWrapped("Combine up to three different animations into one mod, then customise them with animation tools.");
        ImGui.PopStyleColor();PadPlan(16);
        if(createModAttempt is {RecoveryAvailable:true} pending)
        {
            ImGui.TextWrapped($"{pending.Mod.Name} was created, but setup did not finish. Continue with this mod to avoid creating another copy.");
            PadPlan(12);
            ImGui.BeginDisabled(PenumbraStatus!=Readiness.Ready||stage is not null);
            if(Primary("Continue setup",new Vector2(width,38*scale),out _))Run(()=>StartVanillaModCreation(pending.Sources,pending.Mod.Name,null,pending));
            ImGui.EndDisabled();PadPlan(8);
            if(DrawReviewButton("Keep mod and start another",new Vector2(width,30*scale)))createModAttempt=null;
            return;
        }
        using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Mod name");
        PadPlan(4);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(10,6)*scale);ImGui.SetNextItemWidth(width);
        if(ImGui.InputTextWithHint("##create-mod-name","Name your mod",ref createModName,100))createModNameEdited=true;
        ImGui.PopStyleVar();PadPlan(12);
        using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Animations");
        PadPlan(5);
        var selections=createModSlots.Select(s=>s.Selection).OfType<VanillaModSource>().ToArray();
        var filled=0;
        for(var i=0;i<createModSlots.Length;i++)
            DrawCreateModSlot(i,width,createModSlots[i].Source is null?null:selections[filled++].Name);
        if(createModCatalogue is not null)
            using(fonts?.Small.Push())ImGui.TextColored(Muted,"Loading animations…");
        ImGui.BeginDisabled(selections.Length==0||VanillaModCreation.NameIssue(createModName) is not null||PenumbraStatus!=Readiness.Ready||stage is not null);
        if(Primary("Create & edit",new Vector2(width,38*scale),out var labelWidth))Run(CreateVanillaMod);
        var bounds=(ImGui.GetItemRectMin()+ImGui.GetItemRectMax())/2;
        DrawGlyph(FontAwesomeIcon.Plus,bounds-new Vector2(labelWidth/2+14*scale,0),Ink);ImGui.EndDisabled();
        PadPlan(8);using(fonts?.Small.Push())
        {
            ImGui.TextColored(Muted,$"{selections.Length} animation{(selections.Length==1?"":"s")}");
            ImGui.TextColored(Muted,"Your original game files stay unchanged.");
        }
    }
    private void CreateVanillaMod()
    {
        var sources=createModSlots.Select(s=>s.Selection).OfType<VanillaModSource>().ToArray();
        if(sources.Length==0||sources.Any(s=>s.Unavailable is not null))return;
        RequirePenumbraReady();penumbra.CheckModCreationApi();
        var name=createModName;
        var preferences=playbackSettings.LalafellConversion;
        var genders=new LalafellConversionSettings{Male=preferences.Male,Female=preferences.Female,Default=preferences.Default,LinkVersions=preferences.LinkVersions};
        StartVanillaModCreation(sources,name,genders);
    }
    private void StartVanillaModCreation(VanillaModSource[] sources,string name,LalafellConversionSettings? genders,VanillaModCreationAttempt? pending=null)
    {
        RequirePenumbraReady();penumbra.CheckModCreationApi();
        var root=penumbra.Directory();var token=OperationToken;
        screen=Screen.CreatingMod;createModPicker=false;createModCopyPicker=null;
        var work=backgroundWork.Start(()=>PrepareVanillaMod(root,name,sources,genders,pending,token));
        diskWork=work;diskWorkIsWriting=true;
        StartStage("Creating and registering your mod…",.5f,work,ready=>
        {
                var mod=createModAttempt!.Mod;
                selected=mod;ClearModTestSettings();labels.Clear();ClearReviewRendering();openReviewDetails.Clear();
                for(var i=0;i<sources.Length;i++)if(sources[i].Expression)
                    foreach(var row in ready.Review.Rows.Where(r=>r.Option.Label.EndsWith(" / "+sources[i].Name,StringComparison.Ordinal)))
                        labels[row.Animation]=emotes.CreationDisplay(sources[i]);
                vfxPanelExpanded=summonPanelExpanded=false;reviewSummary=null;planSummary=null;
                review=ready.Review;reloadPending=restorePending=false;
                Apply(ready,retry:true,existingOnly:true,reapplyAdjustments:false,recordConversion:false);
                createModAttempt=null;
                for(var i=0;i<createModSlots.Length;i++)createModSlots[i]=new();
                createModPickerSlot=0;createModCopyPicker=null;createModName="";createModNameEdited=false;
        },Screen.CreateMod);
    }
    private async Task<Conversion> PrepareVanillaMod(string root,string name,VanillaModSource[] sources,LalafellConversionSettings? genders,
        VanillaModCreationAttempt? pending,CancellationToken token)
    {
        var attempt=pending;Conversion? ready=null;
        Task<T> Disk<T>(Func<T> action)=>Task.Factory.StartNew(()=>
        {Thread.CurrentThread.Priority=ThreadPriority.BelowNormal;token.ThrowIfCancellationRequested();return action();},
            CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        try
        {
            attempt??=await Disk(()=>new VanillaModCreationAttempt(
                VanillaModCreation.CreateMany(root,name,sources,facialConversion.NativeGameFile,token,ReportScanProgress,genders),sources)).ConfigureAwait(false);
            createModAttempt=attempt;
            // Never race a late registration against cleanup: await the actual
            // framework task, rather than abandoning it with WaitAsync.
            await framework.RunOnTick(()=>
            {
                token.ThrowIfCancellationRequested();RequirePenumbraReady();
                attempt.Register(penumbra.AddCreatedMod,m=>penumbra.Mods().ContainsKey(m.Key),token);
            },cancellationToken:lifetime.Token).ConfigureAwait(false);
            ready=await Disk(()=>VanillaModCreation.RefreshRegistered(attempt.Original,attempt.Mod,token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();return ready;
        }
        catch{ready?.Writer.Dispose();throw;}
        finally
        {
            if(attempt is not null)
            {
                attempt.Release();
                if(!attempt.RecoveryAvailable)Interlocked.CompareExchange(ref createModAttempt,null,attempt);
            }
        }
    }
    private void DrawCreateModPicker(Vector2 window,Vector2 size)
    {
        var scale=Scale;var panelSize=new Vector2(Math.Min(340*scale,size.X-28*scale),Math.Min(440*scale,size.Y-84*scale));
        var p=SnapToPixel(window+(size-panelSize)/2);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.02f,.04f,.06f,.72f),14*scale);
        draw.AddRectFilled(p,p+panelSize,Tint(.065f,.115f,.15f),10*scale);draw.AddRect(p,p+panelSize,Tint(.3f,.47f,.57f),10*scale);
        ImGui.SetCursorScreenPos(p+new Vector2(14,14)*scale);using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Choose an animation");
        ImGui.SetCursorScreenPos(p+new Vector2(panelSize.X-35*scale,8*scale));
        if(DrawReviewButton("##close-create-picker",new Vector2(25*scale))||ImGui.IsKeyPressed(ImGuiKey.Escape,false)){createModPicker=false;return;}
        DrawGlyph(FontAwesomeIcon.Times,p+new Vector2(panelSize.X-22.5f*scale,20.5f*scale),Muted);
        var width=panelSize.X-28*scale;var search=p+new Vector2(14,48)*scale;
        ImGui.SetCursorScreenPos(search);ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(29,7)*scale);
        ImGui.SetNextItemWidth(width-36*scale);
        if(ImGui.InputTextWithHint("##create-source-search","Search names or /commands",ref createModSearch,80))createModResetScroll=true;
        var searchHeight=ImGui.GetItemRectSize().Y;ImGui.PopStyleVar();DrawGlyph(FontAwesomeIcon.Search,search+new Vector2(14*scale,searchHeight/2),Muted);
        ImGui.SetCursorScreenPos(search+new Vector2(width-30*scale,0));
        if(DrawReviewButton("##create-source-favourites",new Vector2(30*scale,searchHeight),createModFavouritesOnly))
        {createModFavouritesOnly=!createModFavouritesOnly;createModResetScroll=true;}
        DrawLibraryStar(search+new Vector2(width-15*scale,searchHeight/2),createModFavouritesOnly);
        if(ImGui.IsItemHovered())ShowTooltip("Show favourites");
        var tabsY=search.Y+searchHeight+8*scale;var tabWidth=width/3;
        foreach(var (text,type) in new[]{("All",0),("Emotes",1),("Expressions",2)})
        {
            ImGui.SetCursorScreenPos(new(p.X+14*scale+type*tabWidth,tabsY));
            if(StudioTab(text+"##create-source-type",new Vector2(tabWidth,27*scale),createModType==type)){createModType=type;createModResetScroll=true;}
        }
        var line=tabsY+29*scale;draw.AddLine(new(p.X+14*scale,line),new(p.X+panelSize.X-14*scale,line),Tint(.25f,.39f,.49f),scale);
        draw.AddLine(new(p.X+14*scale+createModType*tabWidth,line),new(p.X+14*scale+(createModType+1)*tabWidth,line),ImGui.GetColorU32(Accent),2*scale);
        var gridY=line+10*scale;ImGui.SetCursorScreenPos(new(p.X+14*scale,gridY));
        var favourites=studioFavourites["vanilla-mod"];
        var filter=(createModSources,createModSearch,createModType,createModFavouritesOnly);
        if(createModFilter!=filter)
        {
            var words=createModSearch.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            createModFiltered=createModSources.Where(e=>
            {
                if((createModType!=0&&e.Expression!=(createModType==2))||createModFavouritesOnly&&!favourites.Contains(e.FavouriteKey))return false;
                var text=e.SearchText;return words.All(w=>text.Contains(w,StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            createModFilter=filter;
        }
        var entries=createModFiltered;
        var shown=ImGui.BeginChild("create-source-grid",new Vector2(width,p.Y+panelSize.Y-gridY-14*scale),false,ImGuiWindowFlags.AlwaysVerticalScrollbar);
        string? tooltip=null;
        try
        {
            if(!shown)return;
            if(createModResetScroll){ImGui.SetScrollY(0);createModResetScroll=false;}
            if(entries.Length==0){ImGui.TextColored(Muted,"No matching animations.");return;}
            var gap=6*scale;var tile=new Vector2((ImGui.GetContentRegionAvail().X-2*gap)/3,98*scale);
            var origin=ImGui.GetCursorScreenPos();var rowHeight=tile.Y+gap;var rows=(entries.Length+2)/3;
            var first=Math.Max(0,(int)(ImGui.GetScrollY()/rowHeight)-1);
            var last=Math.Min(rows,first+(int)Math.Ceiling(ImGui.GetWindowHeight()/rowHeight)+3);
            for(var i=first*3;i<Math.Min(entries.Length,last*3);i++)
            {
                var item=entries[i];var at=origin+new Vector2(i%3*(tile.X+gap),i/3*rowHeight);
                var duplicate=createModSlots.Where((_,slot)=>slot!=createModPickerSlot).Any(s=>s.Source is {} chosen&&VanillaModCreation.SameAnimation(chosen,item));
                var blocked=item.Unavailable??(duplicate?VanillaModCreation.DuplicateSelectionNotice:null);
                ImGui.SetCursorScreenPos(at);ImGui.PushID((int)item.Id);
                var click=ImGui.InvisibleButton("##vanilla-tile",tile);var hover=ImGui.IsItemHovered();var active=createModSource?.Id==item.Id;
                var star=at+new Vector2(tile.X-12*scale,11*scale);var starHover=ImGui.IsMouseHoveringRect(star-new Vector2(10*scale),star+new Vector2(10*scale));
                draw=ImGui.GetWindowDrawList();draw.AddRectFilled(at,at+tile,active||hover?Tint(.12f,.23f,.29f):Tint(.085f,.145f,.18f),8*scale);
                draw.AddRect(at,at+tile,active?ImGui.GetColorU32(Accent):Tint(.24f,.39f,.48f),8*scale);
                if(active)DrawGlyph(FontAwesomeIcon.CheckCircle,at+new Vector2(12,11)*scale,Accent);
                ImGui.SetCursorScreenPos(at+new Vector2((tile.X-30*scale)/2,13*scale));
                if(blocked is not null)ImGui.PushStyleVar(ImGuiStyleVar.Alpha,.4f);
                DrawIcon(new(item.Name,item.Icon,null,item.Command),30*scale);
                if(blocked is not null)ImGui.PopStyleVar();
                DrawLibraryStar(star,favourites.Contains(item.FavouriteKey));
                using(fonts?.Small.Push())
                {
                    var textWidth=tile.X-8*scale;var textSize=ImGui.CalcTextSize(item.Name,false,textWidth);
                    draw.PushClipRect(at,at+new Vector2(tile.X,77*scale),true);
                    try{draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(at+new Vector2(Math.Max(4*scale,(tile.X-textSize.X)/2),47*scale)),ImGui.GetColorU32(blocked is not null?Muted with{W=.45f}:active?Vector4.One:Muted),item.Name,textWidth);}
                    finally{draw.PopClipRect();}
                    var badge=duplicate?"Already added":blocked is not null?"Unavailable":item.Expression?"Expression":"Emote";var badgeWidth=ImGui.CalcTextSize(badge).X+10*scale;
                    var badgeAt=at+new Vector2((tile.X-badgeWidth)/2,80*scale);var colour=item.Expression?Muted:Accent;
                    draw.AddRectFilled(badgeAt,badgeAt+new Vector2(badgeWidth,14*scale),ImGui.GetColorU32(colour with{W=.12f}),6*scale);
                    draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(badgeAt+new Vector2(5,0)*scale),ImGui.GetColorU32(colour),badge);
                }
                if(hover)tooltip=starHover?"Toggle favourite":item.Name+(item.Command.Length>0?"\n"+item.Command:"")+(blocked is {} reason?"\n\n"+reason:"");
                if(click)
                {
                    if(starHover)
                    {if(!favourites.Add(item.FavouriteKey))favourites.Remove(item.FavouriteKey);studioFavourites["vanilla-mod"]=favourites;createModFilter=null;SaveStudioFavourites();}
                    else if(blocked is null)
                    {createModSlots[createModPickerSlot].Source=item;createModSlots[createModPickerSlot].Pose=0;UpdateCreateModName();createModPicker=false;}
                }
                ImGui.PopID();
            }
            ImGui.SetCursorScreenPos(origin+new Vector2(0,rows*rowHeight));ImGui.Dummy(new Vector2(1,1));
        }
        finally
        {
            ImGui.EndChild();
            // Empty picker/overlay space moves the parent; tiles, search, tabs
            // and the scrollbar keep their own normal input handling.
            if(createModPicker&&ImGui.IsMouseClicked(ImGuiMouseButton.Left)
                &&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive()
                &&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)&&ImGui.IsMouseHoveringRect(window,window+size))
            {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
        }
        if(tooltip is not null)
        {
            ImGui.SetCursorScreenPos(window+Vector2.One);
            var layer=ImGui.BeginChild("create-picker-tooltip",size-new Vector2(2),false,
                ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
            try{if(layer)DrawWindowTooltip(tooltip,window,size);}finally{ImGui.EndChild();}
        }
    }
}
