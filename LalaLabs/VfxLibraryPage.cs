using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private VfxLibraryStore vfxLibraryStore=null!;
    private sealed class VfxLibraryPanel(Review original,ReviewTest? test,EmoteDisplay? emote,List<VfxLibraryEntry> entries,HashSet<string> favourites)
    {
        internal Review Original=original;
        internal Review Current=original;
        internal ModEntry Mod=null!;
        internal readonly ReviewTest? Test=test;
        internal readonly EmoteDisplay? Emote=emote;
        internal readonly List<VfxLibraryEntry> Entries=entries;
        internal readonly HashSet<string> Favourites=favourites;
        internal VfxLibraryEntry? Selected;
        internal VfxImportSource[] Sources=[];
        internal VfxImportSource? Source;
        internal bool Imported,Importing,FavouritesOnly,Form,Delete,ResetScroll,Filters,FiltersJustOpened;
        internal string Search="",Category="All categories",Size="All sizes",Name="",Icon="Magic",EditCategory="Other";
        internal VfxLibraryEntry? Editing;
        internal bool Preview,Removing,CloseRecoveryRequested;
        internal VfxLibraryEntry? PreviewEntry;
        internal string? Error;
        internal ReviewTest CurrentTest(Review value)
        {
            var source=Test??throw new UserNoticeException("Choose an animation before previewing VFX.");
            var option=value.Session.Options.Single(o=>o.Id==source.Option.Id);
            return new(option,option.Animations.Where(a=>source.Animations.Any(old=>old.Id==a.Id)).ToArray())
                {Versions=option.Animations.Where(a=>source.Versions.Any(old=>old.Id==a.Id)).ToArray()};
        }
    }
    private VfxLibraryPanel? vfxLibrary;
    private string? VfxLibraryUnavailable(ReviewTest test,bool ownPreview=false)=>modBatch is not null || expressQueue is not null
        ? "Open this mod in standard conversion to attach VFX."
        : test.PlaybackAnimations.Length==0 || test.PlaybackAnimations.Any(a=>!ExpressionConversion.IsBody(a)||a.SafetyBlocked||a.DisabledLalafell is not null||a.TargetKeys.Any(PapInspector.IsMovementTarget))
            ? "Select a prepared body emote or pose." : !ownPreview && livePosePreviews.Exists ? "Finish the current animation preview first." : null;

    private void OpenVfxLibrary(ReviewTest? test=null,EmoteDisplay? emote=null,bool importing=false)
    {
        if(test is not null && VfxLibraryUnavailable(test)is {} reason)throw new UserNoticeException(reason);
        if(modBatch is not null || expressQueue is not null)throw new UserNoticeException("Open this mod in standard conversion to use the VFX library.");
        RequirePenumbraReady();var original=review!;var mod=selected!;EndTest();
        StartStage("Opening VFX library…",.2f,RunDisk(()=> (vfxLibraryStore.Load(),vfxLibraryStore.LoadFavourites())),loaded=>
        {
            if(!ReferenceEquals(original,review))return;
            vfxLibrary=new(original,test,emote,loaded.Item1,loaded.Item2){Mod=mod,Importing=importing,Imported=importing,Sources=VfxAttachmentConversion.Sources(original)};
            if(test?.PlaybackAnimations.FirstOrDefault()?.AddedVfx is {Active:true} current)
            {
                vfxLibrary.Selected=loaded.Item1.FirstOrDefault(e=>e.Id==current.LibraryId);
                vfxLibrary.Imported=vfxLibrary.Selected?.Included==false;
            }
        },Screen.Review);
    }
    private void ApplyLibraryVfx(VfxLibraryPanel state,bool remove=false)
    {
        if(stage is not null || state.Test is null || !ReferenceEquals(state.Current,review))return;
        if(VfxLibraryUnavailable(state.CurrentTest(state.Current),state.Preview)is {} reason)throw new UserNoticeException(reason);
        var entry=state.Selected; if(!remove && entry is null)return;
        RequirePenumbraReady(state.Mod);EndTest();state.Error=null;
        if(livePosePreviews.Exists)RestoreLibraryVfxPreview(state,false,()=>BuildLibraryVfxPreview(state,entry,remove));
        else BuildLibraryVfxPreview(state,entry,remove);
    }
    private void BuildLibraryVfxPreview(VfxLibraryPanel state,VfxLibraryEntry? entry,bool remove)
    {
        var test=state.CurrentTest(state.Original);
        RequirePenumbraReady(state.Mod);screen=Screen.Convert;
        StartStage(remove?"Removing added VFX…":"Preparing VFX attachment…",.2f,RunDisk(()=>
        {
            var payload=remove?null:vfxLibraryStore.Read(entry!,manualLipGame,OperationToken);
            var legacyRepair=remove && test.PlaybackAnimations.Any(a=>a.AddedVfx is {FormatVersion:0})
                ? vfxLibraryStore.Read(state.Entries.Single(e=>e.Id=="included_001"),manualLipGame,OperationToken):null;
            return VfxAttachmentConversion.Change(state.Original,test,payload,OperationToken,legacyRepair);
        }),changed=>StartStage("Applying temporary VFX preview…",.65f,RunPrepared(changed,()=>
        {
            RequirePenumbraReady(state.Mod);
            backups.Prepare(state.Mod,changed,OperationToken);
            var rows=BoneFilterConversion.TailTargets(state.Original,test,"VFX attachment");
            livePosePreviews.BeginEdited(state.Mod,state.Original,changed.Review,rows,changed.Writer.PreparedAssetPaths.ToArray());
            changed.Writer.Write(()=>RequirePenumbraReady(state.Mod));
            backups.SaveReview(state.Mod,changed.Review);return changed.Review;
        },writes:true),ready=>
        {
            review=state.Current=ready;reviewSummary=null;state.Preview=true;state.PreviewEntry=remove?null:entry;state.Removing=remove;
            StartStage("Reloading VFX preview…",.9f,ReloadOnFramework(state.Mod),_=>
            {
                screen=Screen.Review;
                if(visible&&!docked&&state.Emote is {} emote)Run(()=>StartReviewTest(ready,state.CurrentTest(ready),emote));
            },Screen.Review);
        },Screen.Review),Screen.Review);
    }
    private void RestoreLibraryVfxPreview(VfxLibraryPanel state,bool leave,Action? afterwards=null)
    {
        EndTest();screen=Screen.Convert;
        StartStage("Restoring the previous VFX…",.4f,RunDisk(()=>livePosePreviews.RestoreOrLoadCurrent(backups,state.Mod,OperationToken),writes:true),restored=>
        {
            review=state.Current=state.Original=restored.Review??throw new UserNoticeException("The VFX preview could not be restored. Reopen the mod to recover it.");
            state.Preview=false;state.PreviewEntry=null;state.Removing=false;reviewSummary=null;
            StartStage("Reloading the previous VFX…",.85f,ReloadOnFramework(state.Mod),_=>
            {
                screen=Screen.Review;
                if(leave)vfxLibrary=null;
                else if(restored.Restored)afterwards?.Invoke();
                else state.Error="No pending preview was found. The installed mod was left unchanged.";
            },Screen.Review);
        },Screen.Review);
    }
    private void CancelLibraryVfx()
    {
        if(stage is not null||vfxLibrary is not {} state)return;
        EndTest();state.Error=null;
        if(livePosePreviews.Exists)RestoreLibraryVfxPreview(state,true);
        else vfxLibrary=null;
    }
    private void KeepLibraryVfx(VfxLibraryPanel state)
    {
        if(stage is not null||!state.Preview||!ReferenceEquals(state.Current,review))return;
        RequirePenumbraReady(state.Mod);EndTest();state.Error=null;
        StartStage("Keeping VFX…",.8f,RunDisk(()=>livePosePreviews.Keep(backups),writes:true),kept=>
        {
            review=kept;reviewSummary=null;vfxLibrary=null;screen=Screen.Review;
            Notify(state.Removing?"Added VFX removed. Original effects were kept.":"VFX saved.",FontAwesomeIcon.CheckCircle);
        },Screen.Review);
    }
    private void SaveLibraryForm(VfxLibraryPanel state)
    {
        if(!ReferenceEquals(state.Current,review))return;
        var name=state.Name.Trim();if(name.Length==0){state.Error="Enter a name for this effect.";return;}
        var icon=state.Icon;var category=state.EditCategory;var editing=state.Editing;var source=state.Source;
        if(editing is null && source is null)return;
        state.Error=null;
        StartLibraryWrite(state,editing is null?"Copying VFX into your library…":"Saving VFX details…",()=>
        {
            if(editing is null)return VfxAttachmentConversion.Import(state.Current,source!,vfxLibraryStore,name,icon,category,manualLipGame,OperationToken);
            var copy=ExpressStore.Copy(editing);copy.Name=name;copy.Icon=icon;copy.Category=category;vfxLibraryStore.SaveMetadata(copy);return copy;
        },saved=>
        {
            state.Entries.RemoveAll(e=>e.Id==saved.Id);state.Entries.Add(saved);state.Selected=saved;
            state.Form=state.Importing=false;state.Imported=true;state.Search="";state.Category="All categories";state.Size="All sizes";
            Notify(editing is null?"VFX saved to your library.":"VFX details updated.");
        });
    }
    private void StartLibraryWrite<T>(VfxLibraryPanel state,string label,Func<T> work,Action<T> done) where T:class
    {
        state.Error=null;
        StartStage(label,.2f,RunDisk(()=>
        {
            try{return(Value:work(),Error:(string?)null);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or UserNoticeException)
            {return(Value:(T?)null,Error:ex.Message);}
        },writes:true),result=>
        {if(result.Value is {} value)done(value);else state.Error=result.Error??"The effect could not be saved.";},Screen.Review);
    }
    private void DrawVfxLibrary(Vector2 window,Vector2 windowSize)
    {
        var state=vfxLibrary!;
        if(stage is null&&!ReferenceEquals(state.Current,review)){vfxLibrary=null;return;}
        var busy=stage is not null||reloadPending;
        if(!busy&&ImGui.IsKeyPressed(ImGuiKey.Escape,false))
        {if(state.Form||state.Delete){state.Form=state.Delete=false;}else if(state.Filters)state.Filters=false;else if(state.Importing && state.Test is not null)state.Importing=false;else Run(CancelLibraryVfx);return;}
        using var bodyFont=fonts?.Body.Push();
        var s=Scale;var dimensions=new Vector2(Math.Min(366*s,windowSize.X-36*s),Math.Min(554*s,windowSize.Y-88*s));
        var panel=SnapToPixel(window+(windowSize-dimensions)/2);var pad=14*s;var width=dimensions.X-2*pad;
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+windowSize-Vector2.One,Tint(.025f,.05f,.06f,.65f),14*s);
        draw.AddRectFilled(panel,panel+dimensions,Tint(.078f,.135f,.155f),11*s);
        draw.AddRect(panel,panel+dimensions,Tint(.30f,.48f,.50f),11*s);
        void At(float x,float y)=>ImGui.SetCursorScreenPos(SnapToPixel(panel+new Vector2(x,y)*s));
        At(14,12);using(fonts?.Heading.Push())ImGui.TextUnformatted(state.Importing?"Save VFX to library":state.Test is null?"VFX library":"Attach VFX");
        ImGui.SetCursorScreenPos(panel+new Vector2(dimensions.X-33*s,8*s));
        ImGui.BeginDisabled(busy);
        var close=ImGui.InvisibleButton("##close-vfx-library",new Vector2(25*s));
        ImGui.EndDisabled();
        if(close){Run(CancelLibraryVfx);return;}
        DrawGlyph(FontAwesomeIcon.Times,ImGui.GetItemRectMin()+new Vector2(12*s),Muted);
        At(14,42);using(fonts?.Small.Push())ImGui.TextColored(Muted,FitSingleLine(state.Test is null?"Save effects from this mod for other animations.":$"{state.Emote?.Name} · {ReviewOptionLabel(state.Test.Option.Label).Name}",width));
        string? tooltip=null;
        // The form is an in-window dialog, with the underlying list disabled.
        ImGui.BeginDisabled(busy||state.Form||state.Delete||state.Filters);
        try
        {
            var tabWidth=Math.Min(98*s,width/2);
            for(var tab=0;tab<2;tab++)
            {
                var at=panel+new Vector2(pad+tab*tabWidth,63*s);ImGui.SetCursorScreenPos(at);
                if(ImGui.InvisibleButton("##vfx-library-tab-"+tab,new(tabWidth,29*s)))
                {state.Imported=tab==1;state.Importing=false;state.Selected=null;state.ResetScroll=true;}
                var active=state.Imported==(tab==1);var label=tab==0?"Included":"Imported";
                using(fonts?.Subtitle.Push())draw.AddText(SnapToPixel(at+new Vector2((tabWidth-ImGui.CalcTextSize(label).X)/2,5*s)),ImGui.GetColorU32(active?Accent:Muted),label);
                if(active)draw.AddRectFilled(at+new Vector2(0,27*s),at+new Vector2(tabWidth,29*s),ImGui.GetColorU32(Accent),s);
            }
            if(!state.Importing)
            {
                var starAt=panel+new Vector2(dimensions.X-pad-28*s,63*s);ImGui.SetCursorScreenPos(starAt);
                if(DrawReviewButton("##only-vfx-favourites",new Vector2(28*s)))
                {state.FavouritesOnly=!state.FavouritesOnly;state.ResetScroll=true;}
                DrawLibraryStar(starAt+new Vector2(14*s),state.FavouritesOnly);
                if(ImGui.IsItemHovered())tooltip="Show favourites only";
            }
            draw.AddLine(panel+new Vector2(pad,92*s),panel+new Vector2(dimensions.X-pad,92*s),Tint(.25f,.40f,.43f));
            At(14,98);
            var searchAt=ImGui.GetCursorScreenPos();var searchWidth=width-36*s;
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(29,7)*s);
            ImGui.SetNextItemWidth(searchWidth);
            if(ImGui.InputTextWithHint("##vfx-library-search",state.Importing?"Search attached effects":"Search effects",ref state.Search,100))state.ResetScroll=true;
            var searchMin=ImGui.GetItemRectMin();var searchHeight=ImGui.GetItemRectSize().Y;
            ImGui.PopStyleVar();DrawGlyph(FontAwesomeIcon.Search,SnapToPixel(searchMin+new Vector2(14*s,searchHeight/2)),Muted);
            ImGui.SetCursorScreenPos(searchAt+new Vector2(searchWidth+6*s,0));
            if(DrawReviewButton("##vfx-library-filters",new(30*s,searchHeight))){state.Filters=!state.Filters;state.FiltersJustOpened=state.Filters;}
            DrawGlyph(FontAwesomeIcon.Filter,SnapToPixel(searchAt+new Vector2(searchWidth+21*s,searchHeight/2)),state.Filters||state.Category!="All categories"||state.Size!="All sizes"?Accent:Muted);
            if(ImGui.IsItemHovered())tooltip="Filter by category and size";
            var entries=state.Entries.Where(e=>e.Included!=state.Imported&&(state.Category=="All categories"||e.Category==state.Category)
                &&(state.Size=="All sizes"||e.Size==state.Size)&&(!state.FavouritesOnly||state.Favourites.Contains(e.Id))
                &&(e.Name.Contains(state.Search,StringComparison.OrdinalIgnoreCase)||e.Category.Contains(state.Search,StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e=>e.Included?e.Id:"",StringComparer.Ordinal).ThenBy(e=>e.Name).ToArray();
            At(14,136);
            using(fonts?.Small.Push())ImGui.TextColored(state.Error is null?Muted:Amber,FitSingleLine(state.Error??(state.Importing?"Attached effects":$"{entries.Length} {(state.Imported?"imported":"included")} effects"+(state.Size=="All sizes"?"":" · "+state.Size)),width-58*s));
            if(state.Error is not null&&ImGui.IsItemHovered())tooltip=state.Error;
            var footer=dimensions.Y-64*s;
            const float gridTop=158;
            var gridHeight=Math.Max(35*s,footer-(gridTop+8)*s);
            var tileHeight=Math.Clamp((gridHeight-12*s)/3,60*s,74*s);
            var tileStep=tileHeight+6*s;
            At(14,gridTop);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize,10*s);ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding,5*s);
            var open=ImGui.BeginChild("vfx-library-grid",new(width,gridHeight),false,ImGuiWindowFlags.NoBackground);
            try
            {
                if(open)
                {
                    if(state.ResetScroll){ImGui.SetScrollY(0);state.ResetScroll=false;}
                    if(state.Importing)
                    {
                        var sources=state.Sources.Where(e=>e.Name.Contains(state.Search,StringComparison.OrdinalIgnoreCase)||e.Path.Contains(state.Search,StringComparison.OrdinalIgnoreCase)).ToArray();
                        foreach(var source in sources)
                        {
                            ImGui.PushID(source.Option+source.Path);
                            if(DrawReviewButton(FitSingleLine(source.Name,ImGui.GetContentRegionAvail().X-16*s),new(ImGui.GetContentRegionAvail().X,35*s)))
                            {state.Source=source;state.Editing=null;state.Name=Path.GetFileNameWithoutExtension(source.Path);state.Icon="Magic";state.EditCategory="Other";state.Form=true;state.Error=null;}
                            if(ImGui.IsItemHovered())tooltip=source.Name+"\n"+source.Path;
                            ImGui.PopID();PadPlan(5);
                        }
                        if(sources.Length==0)WrappedLibraryText("No attached effects were found in this mod.",Muted);
                    }
                    else
                    {
                        const int columns=3;var available=ImGui.GetContentRegionAvail().X-4*s;var tileWidth=(available-12*s)/columns;var top=ImGui.GetCursorScreenPos();
                        for(var i=0;i<entries.Length;i++)
                        {
                            var entry=entries[i];var at=SnapToPixel(top+new Vector2(i%columns*(tileWidth+6*s),i/columns*tileStep));
                            ImGui.SetCursorScreenPos(at);var tile=new Vector2(tileWidth,tileHeight);
                            // Do not generate icon or label geometry for clipped rows.
                            if(!ImGui.IsRectVisible(tile)){ImGui.Dummy(tile);continue;}
                            var clicked=ImGui.InvisibleButton("##vfx-tile-"+entry.Id,tile);
                            var favouriteAt=at+new Vector2(tileWidth-22*s,2*s);
                            var favouriteHovered=ImGui.IsMouseHoveringRect(favouriteAt,favouriteAt+new Vector2(22*s));
                            if(clicked)
                            {
                                if(favouriteHovered)ToggleLibraryFavourite(state,entry);
                                else state.Selected=entry;
                            }
                            var hovered=ImGui.IsItemHovered();var selected=state.Selected?.Id==entry.Id;var childDraw=ImGui.GetWindowDrawList();
                            childDraw.AddRectFilled(at,at+tile,selected?Tint(.10f,.25f,.30f):hovered?Tint(.11f,.20f,.26f):Tint(.075f,.15f,.20f),7*s);
                            childDraw.AddRect(at,at+tile,selected?ImGui.GetColorU32(Accent):Tint(.28f,.43f,.52f),7*s,ImDrawFlags.None,selected?1.5f*s:s);
                            DrawLibraryEffectIcon(entry,at+new Vector2(tileWidth/2,(tileHeight-20*s)/2));
                            using(fonts?.Small.Push())
                            {
                                var label=FitSingleLine(entry.Name,tileWidth-8*s);var textSize=ImGui.CalcTextSize(label);
                                childDraw.AddText(SnapToPixel(at+new Vector2((tileWidth-textSize.X)/2,tileHeight-20*s)),ImGui.GetColorU32(selected?Accent:new Vector4(.88f,.93f,.96f,1)),label);
                            }
                            if(selected){childDraw.AddCircleFilled(at+new Vector2(10*s),6*s,ImGui.GetColorU32(Accent));DrawLibraryCheck(at+new Vector2(10*s));}
                            DrawLibraryStar(favouriteAt+new Vector2(11*s),state.Favourites.Contains(entry.Id));
                            if(hovered&&favouriteHovered)tooltip="Add or remove favourite";
                        }
                        ImGui.SetCursorScreenPos(top+new Vector2(0,(entries.Length+2)/3*tileStep));ImGui.Dummy(new Vector2(1));
                        if(entries.Length==0)WrappedLibraryText(state.Imported?"No imported effects match. Save an attached effect from a mod to get started.":"No effects match these filters.",Muted);
                    }
                }
            }
            finally{ImGui.EndChild();ImGui.PopStyleVar(3);}
            var line=panel+new Vector2(pad,footer);draw.AddLine(line,line+new Vector2(width,0),Tint(.25f,.40f,.43f));
            ImGui.SetCursorScreenPos(line+new Vector2(0,8*s));
            if(state.Importing)
            {
                if(DrawReviewButton("Back to library",new(width,30*s))){state.Importing=false;state.Search="";}
            }
            else
            {
                var chosen=state.Selected;
                var summary=busy?"Preparing VFX…":state.Preview
                    ?"Previewing: "+(state.Removing?"No added VFX":state.PreviewEntry?.Name??"VFX")
                    :chosen?.Name??"Choose an effect to attach.";
                ImGui.SetCursorScreenPos(line+new Vector2(0,7*s));
                using(fonts?.Small.Push())ImGui.TextColored(state.Preview?Accent:Muted,FitSingleLine(summary,width-(chosen is {Included:false}?30:0)*s));
                var summaryEntry=state.Preview?state.PreviewEntry:chosen;
                if(ImGui.IsItemHovered())tooltip=summaryEntry is null?summary:summary+"\n"+summaryEntry.Size+" · "+summaryEntry.Category+"\n"+summaryEntry.Description;
                if(chosen is {Included:false})
                {
                    var at=line+new Vector2(width-25*s,2*s);ImGui.SetCursorScreenPos(at);
                    if(ImGui.InvisibleButton("##edit-imported-vfx",new Vector2(25*s,23*s)))
                    {state.Editing=chosen;state.Source=null;state.Name=chosen.Name;state.Icon=chosen.Icon;state.EditCategory=chosen.Category;state.Form=true;state.Error=null;}
                    DrawGlyph(FontAwesomeIcon.Edit,at+new Vector2(12,11)*s,Accent);
                    if(ImGui.IsItemHovered())tooltip="Edit or delete selected VFX: "+chosen.Name;
                }
                var hasAdded=state.Test is not null&&state.CurrentTest(state.Current).PlaybackAnimations.Any(a=>a.AddedVfx is {Active:true});
                ImGui.SetCursorScreenPos(line+new Vector2(0,27*s));
                if(state.Test is null)
                {if(DrawReviewButton("Save VFX from this mod",new(width,27*s))){state.Importing=true;state.Search="";state.ResetScroll=true;}}
                else
                {
                    ImGui.SetCursorScreenPos(line+new Vector2(0,27*s));
                    var buttonWidth=width-14*s;
                    var cancel=DrawReviewButton("Cancel",new(buttonWidth*.24f,32*s));
                    ImGui.SameLine(0,7*s);ImGui.BeginDisabled(chosen is null);
                    var preview=DrawReviewButton("Preview",new(buttonWidth*.33f,32*s));ImGui.EndDisabled();
                    ImGui.SameLine(0,7*s);ImGui.BeginDisabled(!state.Preview);
                    var keep=Primary("Keep VFX",new(buttonWidth*.43f,32*s),out _);ImGui.EndDisabled();
                    if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))tooltip=state.Preview
                        ? "Keep the previewed effect: "+(state.Removing?"No added VFX":state.PreviewEntry?.Name??"VFX")
                        : "Preview an effect first, then keep it when you are happy.";
                    if(cancel)Run(CancelLibraryVfx);
                    else if(preview)Run(()=>ApplyLibraryVfx(state));
                    else if(keep)Run(()=>KeepLibraryVfx(state));
                }
                // Low-frequency management stays in the count row, keeping
                // the selection summary and primary action uncluttered.
                ImGui.SetCursorScreenPos(panel+new Vector2(dimensions.X-pad-25*s,132*s));
                if(state.Imported)
                {
                    if(ImGui.InvisibleButton("##save-attached-vfx",new Vector2(25*s,23*s)))
                    {state.Importing=true;state.Search="";state.ResetScroll=true;}
                    DrawGlyph(FontAwesomeIcon.Plus,ImGui.GetItemRectMin()+new Vector2(12,11)*s,Accent);
                    if(ImGui.IsItemHovered())tooltip="Save an attached effect from this mod";
                }
                if(hasAdded)
                {
                    ImGui.SetCursorScreenPos(panel+new Vector2(dimensions.X-pad-(state.Imported?53:25)*s,132*s));
                    if(ImGui.InvisibleButton("##remove-attached-vfx",new Vector2(25*s,23*s)))Run(()=>ApplyLibraryVfx(state,remove:true));
                    DrawGlyph(FontAwesomeIcon.TrashAlt,ImGui.GetItemRectMin()+new Vector2(12,11)*s,Muted);
                    if(ImGui.IsItemHovered())tooltip="Remove the added VFX. Original animation effects are kept.";
                }
            }
        }
        finally{ImGui.EndDisabled();}
        if(state.Form||state.Delete)
        {ImGui.BeginDisabled(busy);try{DrawLibraryForm(state,window,windowSize,panel,dimensions);}finally{ImGui.EndDisabled();}}
        else if(state.Filters)
        {ImGui.BeginDisabled(busy);try{DrawLibraryFilters(state,window,windowSize,panel,dimensions);}finally{ImGui.EndDisabled();}}
        else if(tooltip is not null)DrawLibraryTooltip(tooltip,window,windowSize);
        if(ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive()
            &&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)&&ImGui.IsMouseHoveringRect(window,window+windowSize))
        {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
    }
    private void ToggleLibraryFavourite(VfxLibraryPanel state,VfxLibraryEntry entry)
    {
        if(!state.Favourites.Add(entry.Id))state.Favourites.Remove(entry.Id);
        var snapshot=state.Favourites.ToHashSet();
        StartLibraryWrite(state,"Saving favourite…",()=>{vfxLibraryStore.SaveFavourites(snapshot);return snapshot;},_=>{});
    }
    private void DrawLibraryCheck(Vector2 center)
    {
        var d=ImGui.GetWindowDrawList();var s=Scale;var color=Tint(.025f,.09f,.12f);
        d.AddLine(center+new Vector2(-3,0)*s,center+new Vector2(-1,2)*s,color,1.4f*s);
        d.AddLine(center+new Vector2(-1,2)*s,center+new Vector2(3,-2)*s,color,1.4f*s);
    }
    private void DrawLibraryStar(Vector2 center,bool filled)
    {
        if(filled){DrawGlyph(FontAwesomeIcon.Star,center,Amber);return;}
        var draw=ImGui.GetWindowDrawList();var colour=ImGui.GetColorU32(Muted);var radius=6.5f*Scale;
        Vector2 Point(int i){var angle=-MathF.PI/2+i*MathF.PI/5;return center+new Vector2(MathF.Cos(angle),MathF.Sin(angle))*radius*(i%2==0?1:.46f);}
        for(var i=0;i<10;i++)draw.AddLine(Point(i),Point((i+1)%10),colour,Scale);
    }
    private void DrawLibraryEffectIcon(VfxLibraryEntry entry,Vector2 center)
    {
        using var face=(fonts?.IconAt(28) is {Available:true} local?local:pi.UiBuilder.IconFontHandle).Push();
        var glyph=LibraryIcon(entry.Icon).ToIconString();
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(center-ImGui.CalcTextSize(glyph)/2),ImGui.GetColorU32(Accent),glyph);
    }
    private void DrawLibraryFilters(VfxLibraryPanel state,Vector2 window,Vector2 size,Vector2 parent,Vector2 parentSize)
    {
        ImGui.SetCursorScreenPos(window+Vector2.One);
        var visible=ImGui.BeginChild("vfx-library-filter-overlay",size-new Vector2(2),false,ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if(!visible)return;
            var s=Scale;var dimensions=new Vector2(Math.Min(244*s,parentSize.X-28*s),204*s);
            var panel=SnapToPixel(parent+new Vector2(parentSize.X-dimensions.X-14*s,131*s));
            panel=Vector2.Clamp(panel,window+new Vector2(12,60)*s,window+size-dimensions-new Vector2(12*s));
            var opening=state.FiltersJustOpened;state.FiltersJustOpened=false;
            if(!opening && !ImGui.IsPopupOpen("",ImGuiPopupFlags.AnyPopupId) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!ImGui.IsMouseHoveringRect(panel,panel+dimensions))
            {state.Filters=false;return;}
            var d=ImGui.GetWindowDrawList();d.AddRectFilled(panel,panel+dimensions,Tint(.065f,.12f,.16f),8*s);
            d.AddRect(panel,panel+dimensions,Tint(.32f,.48f,.56f),8*s);
            ImGui.SetCursorScreenPos(panel+new Vector2(12,12)*s);using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Filter effects");
            var width=dimensions.X-24*s;
            ImGui.SetCursorScreenPos(panel+new Vector2(12,40)*s);using(fonts?.Small.Push())ImGui.TextColored(Muted,"Category");
            ImGui.SetCursorScreenPos(panel+new Vector2(12,57)*s);
            ImGui.SetNextItemWidth(width);
            if(ImGui.BeginCombo("##library-filter-category",state.Category))
            {foreach(var category in new[]{"All categories"}.Concat(VfxLibraryStore.Categories))if(ImGui.Selectable(category,state.Category==category)){state.Category=category;state.ResetScroll=true;}ImGui.EndCombo();}
            ImGui.SetCursorScreenPos(panel+new Vector2(12,91)*s);using(fonts?.Small.Push())ImGui.TextColored(Muted,"Size");
            ImGui.SetCursorScreenPos(panel+new Vector2(12,108)*s);ImGui.SetNextItemWidth(width);
            if(ImGui.BeginCombo("##library-filter-size",state.Size))
            {foreach(var choice in new[]{"All sizes","Small","Medium","Large","Unknown"})if(ImGui.Selectable(choice,state.Size==choice)){state.Size=choice;state.ResetScroll=true;}ImGui.EndCombo();}
            ImGui.SetCursorScreenPos(panel+new Vector2(12,160)*s);
            if(DrawReviewButton("Reset",new((width-6*s)*.4f,30*s))){state.Category="All categories";state.Size="All sizes";state.FavouritesOnly=false;state.ResetScroll=true;}
            ImGui.SameLine(0,6*s);if(Primary("Done",new((width-6*s)*.6f,30*s),out _))state.Filters=false;
        }
        finally{ImGui.EndChild();}
    }
    private static FontAwesomeIcon LibraryIcon(string name)=>Enum.TryParse<FontAwesomeIcon>(name,out var icon)?icon:FontAwesomeIcon.Magic;
    private void WrappedLibraryText(string text,Vector4 colour)
    {using var font=fonts?.Small.Push();ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+ImGui.GetContentRegionAvail().X);ImGui.TextColored(colour,text);ImGui.PopTextWrapPos();}
    private void DrawLibraryTooltip(string text,Vector2 window,Vector2 size)
    {
        ImGui.SetCursorScreenPos(window+Vector2.One);
        var visible=ImGui.BeginChild("vfx-library-tooltip",size-new Vector2(2),false,ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
        try{if(visible)DrawWindowTooltip(text,window,size);}finally{ImGui.EndChild();}
    }
    private void DrawLibraryForm(VfxLibraryPanel state,Vector2 window,Vector2 size,Vector2 parent,Vector2 parentSize)
    {
        // Later sibling keeps dialog controls and text above the scrolling grid.
        ImGui.SetCursorScreenPos(window+Vector2.One);
        var visible=ImGui.BeginChild("vfx-library-form-overlay",size-new Vector2(2),false,ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if(!visible)return;
            var s=Scale;var draw=ImGui.GetWindowDrawList();var dimensions=new Vector2(Math.Min(310*s,size.X-48*s),Math.Min(376*s,parentSize.Y-12*s));
            var panel=SnapToPixel(window+(size-dimensions)/2);var width=dimensions.X-28*s;
            draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.015f,.03f,.04f,.58f),14*s);
            draw.AddRectFilled(panel,panel+dimensions,Tint(.078f,.135f,.155f),9*s);draw.AddRect(panel,panel+dimensions,Tint(.30f,.48f,.50f),9*s);
            ImGui.SetCursorScreenPos(panel+new Vector2(14,13)*s);using(fonts?.Header.Push())ImGui.TextUnformatted(state.Delete?"Delete imported VFX?":state.Editing is null?"Save VFX":"Edit imported VFX");
            ImGui.SetCursorScreenPos(panel+new Vector2(14,46)*s);
            var content=ImGui.BeginChild("vfx-library-form-body",new(width,Math.Max(40*s,dimensions.Y-(state.Error is null?105:166)*s)),false,ImGuiWindowFlags.NoBackground);
            try
            {
            if(content)
            {
            if(state.Delete)WrappedLibraryText("Delete this effect from your library? Copies already attached to animations will stay in their mods.",Muted);
            else
            {
                using(fonts?.Small.Push())ImGui.TextColored(Muted,"Name");ImGui.SetNextItemWidth(width);ImGui.InputText("##vfx-import-name",ref state.Name,80);
                PadPlan(7);using(fonts?.Small.Push())ImGui.TextColored(Muted,"Category");ImGui.SetNextItemWidth(width);
                if(ImGui.BeginCombo("##vfx-import-category",state.EditCategory))
                {foreach(var category in VfxLibraryStore.Categories)if(ImGui.Selectable(category,state.EditCategory==category))state.EditCategory=category;ImGui.EndCombo();}
                PadPlan(7);using(fonts?.Small.Push())ImGui.TextColored(Muted,"Icon");
                foreach(var (icon,index) in VfxLibraryStore.Icons.Select((name,i)=>(name,i)))
                {
                    if(index%8!=0)ImGui.SameLine(0,3*s);
                    var at=ImGui.GetCursorScreenPos();var tile=new Vector2((width-21*s)/8,25*s);
                    if(ImGui.InvisibleButton("##vfx-import-icon-"+icon,tile))state.Icon=icon;
                    if(state.Icon==icon)ImGui.GetWindowDrawList().AddRect(at,at+tile,ImGui.GetColorU32(Accent),4*s);
                    DrawGlyph(LibraryIcon(icon),at+tile/2,Accent);
                }
                if(state.Editing is not null)
                {
                    PadPlan(5);var small=(width-7*s)/2;
                    if(DrawReviewButton("Duplicate",new(small,25*s)))
                    {
                        var source=state.Editing;var name=state.Name.Trim();var icon=state.Icon;var category=state.EditCategory;
                        StartLibraryWrite(state,"Copying library entry…",()=>{var payload=vfxLibraryStore.Read(source,manualLipGame,OperationToken);return vfxLibraryStore.SaveImport((name.Length>70?name[..70]:name)+" — Copy",icon,category,payload.Main,payload.Custom);},saved=>
                        {state.Entries.Add(saved);state.Selected=saved;state.Form=false;});
                    }
                    ImGui.SameLine(0,7*s);if(DrawReviewButton("Delete",new(small,25*s)))state.Delete=true;
                }
            }
            }
            }
            finally{ImGui.EndChild();}
            if(state.Error is {} error)
            {
                var top=panel+new Vector2(14*s,dimensions.Y-108*s);ImGui.SetCursorScreenPos(top);
                ImGui.PushClipRect(top,panel+new Vector2(dimensions.X-14*s,dimensions.Y-49*s),true);
                using(fonts?.Small.Push()){ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);ImGui.TextColored(Amber,error);ImGui.PopTextWrapPos();}
                ImGui.PopClipRect();
            }
            ImGui.SetCursorScreenPos(panel+new Vector2(14*s,dimensions.Y-44*s));
            var cancel=DrawReviewButton("Cancel",new((width-7*s)*.4f,30*s));ImGui.SameLine(0,7*s);
            var save=Primary(state.Delete?"Delete":"Save",new((width-7*s)*.6f,30*s),out _);
            if(cancel){state.Form=state.Delete=false;state.Error=null;}
            if(save && state.Delete && state.Editing is {} removing)
                StartLibraryWrite(state,"Removing library entry…",()=>{vfxLibraryStore.Delete(removing);return removing;},_=>{state.Entries.RemoveAll(e=>e.Id==removing.Id);state.Selected=null;state.Form=state.Delete=false;});
            else if(save)Run(()=>SaveLibraryForm(state));
        }
        finally{ImGui.EndChild();}
    }
}
