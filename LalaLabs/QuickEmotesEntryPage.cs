using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void AddQuickEmote(ReviewTest test,EmoteDisplay display)
    {
        if(QuickEmoteUnavailable(test,display) is {} reason)throw new UserNoticeException(reason);
        ActivateBatchOption(test.Option);
        if(review is not {} current||selected is not {} mod)return;
        var entry=QuickEmoteEntry.Capture(mod,current,test,display.Name,display.Icon,GenderLinked(test));
        entry.Category=quickEmotes.Current.Id;entry.SitDozeAnywhere=playbackSettings.SitDozeAnywhere;
        if(TestSettingEdits(mod) is {} extra)entry.Settings=extra.ToDictionary(p=>p.Key,p=>new Dictionary<string,bool>(p.Value),StringComparer.Ordinal);
        var editor=new QuickEntryEditor(entry,true){Resolved=new(mod,current,test),ReturnMenu=animationMenu};
        PrepareQuickEditor(editor);quickEntryEditor=editor;animationMenu=null;
    }
    private void OpenQuickEntry(QuickEmoteEntry entry)
    {
        CloseQuickEntry();
        var copy=JsonSerializer.Deserialize<QuickEmoteEntry>(JsonSerializer.Serialize(entry))!;
        var editor=new QuickEntryEditor(copy,false){PendingOptionsLoad=true};quickEntryEditor=editor;
    }
    private void StartQuickEntryLoading(QuickEntryEditor editor)
    {
        if(!editor.PendingOptionsLoad||editor.Loading is not null||PenumbraStatus!=Readiness.Ready)return;
        editor.PendingOptionsLoad=false;
        try
        {
            var mod=QuickMod(editor.Entry);var gender=playback.TestGender;
            editor.Cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=editor.Cancellation.Token;
            editor.Loading=backgroundWork.Start(()=>Task.Run(()=>ResolveQuickEmote(editor.Entry,mod,gender,token),token));
        }
        catch(Exception ex){editor.Error=ex.Message;}
    }
    private void CloseQuickEntry(bool returnToMenu=false)
    {
        var editor=quickEntryEditor;quickEntryEditor=null;
        if(returnToMenu&&editor?.ReturnMenu is {} menu)animationMenu=menu;
        if(editor?.Cancellation is not {} cancellation)return;
        cancellation.Cancel();
        if(editor.Loading is {IsCompleted:false} task)_=task.ContinueWith(t=>{_=t.Exception;cancellation.Dispose();},TaskScheduler.Default);
        else{_=editor.Loading?.Exception;cancellation.Dispose();}
    }
    private static IReadOnlyDictionary<string,IReadOnlyDictionary<string,bool>> QuickSettings(QuickEmoteEntry entry)
        =>entry.Settings.ToDictionary(p=>p.Key,p=>(IReadOnlyDictionary<string,bool>)p.Value,StringComparer.Ordinal);
    private void PrepareQuickEditor(QuickEntryEditor editor)
    {
        var resolved=editor.Resolved!;var settings=penumbra.ReadTestSettings(resolved.Mod);
        editor.Baseline=settings.Settings;editor.Available=settings.Available;editor.Conditions=new(resolved.Review.Session);
        RefreshQuickEditor(editor);
    }
    private void RefreshQuickEditor(QuickEntryEditor editor)
    {
        if(editor.Conditions is not {} conditions||editor.Resolved is not {} resolved)return;
        var working=new Dictionary<string,IReadOnlyList<string>>(editor.Baseline,StringComparer.Ordinal);
        conditions.ApplyPreview([resolved.Test.Option],working,editor.Available,resolved.Test.PlaybackAnimations.SelectMany(a=>a.TargetKeys));
        conditions.ApplyTestSettings(working,editor.Available,QuickSettings(editor.Entry));
        editor.Groups=conditions.TestSettings(working,editor.Available);
        editor.Entry.Settings=conditions.CaptureTestSettings(working,editor.Available,QuickSettings(editor.Entry))
            .ToDictionary(p=>p.Key,p=>new Dictionary<string,bool>(p.Value),StringComparer.Ordinal);
    }
    private void DrawQuickEntryDialog(Vector2 window,Vector2 size)
    {
        if(quickEntryEditor is not {} editor)return;
        StartQuickEntryLoading(editor);
        if(editor.Loading is {IsCompleted:true} loaded)
        {
            editor.Loading=null;
            try{editor.Resolved=loaded.GetAwaiter().GetResult();PrepareQuickEditor(editor);}
            catch(Exception ex){editor.Error=ex.Message;}
        }
        if(editor.PlaybackOptionsOpen){DrawQuickPlaybackOptions(window,size,editor);return;}
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)){CloseQuickEntry(true);return;}
        var entry=editor.Entry;var scale=Scale;
        var dimensions=new Vector2(Math.Min(340*scale,size.X-28*scale),Math.Min((editor.Adding&&quickEmotes.Entries.Count>0?300:255)*scale,size.Y-82*scale));
        var panel=SnapToPixel(window+(size-dimensions)/2);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window,window+size,Tint(.02f,.04f,.06f,.7f),14*scale);
        draw.AddRectFilled(panel,panel+dimensions,Tint(.065f,.115f,.15f),9*scale);draw.AddRect(panel,panel+dimensions,Tint(.3f,.47f,.57f),9*scale);
        ImGui.SetCursorScreenPos(panel+new Vector2(14,13)*scale);using(fonts?.Action.Push())ImGui.TextUnformatted(editor.Adding?"Add Quick Emote":"Edit Quick Emote");
        if(!editor.Adding)
        {
            ImGui.SetCursorScreenPos(panel+new Vector2(dimensions.X-64*scale,8*scale));
            if(QuickToolbarIcon("remove-entry",FontAwesomeIcon.TrashAlt,new(24*scale),"Remove from Quick Emotes"))
            {quickEmotes.Entries.RemoveAll(e=>e.Id==entry.Id);EditQuickLibrary();CloseQuickEntry();return;}
        }
        ImGui.SetCursorScreenPos(panel+new Vector2(dimensions.X-34*scale,8*scale));
        if(QuickToolbarIcon("close-entry",FontAwesomeIcon.Times,new(24*scale),"Cancel")){CloseQuickEntry(true);return;}
        var width=dimensions.X-28*scale;
        ImGui.SetCursorScreenPos(panel+new Vector2(14,47)*scale);
        var shown=ImGui.BeginChild("quick-entry-fields",new Vector2(width,dimensions.Y-100*scale),false);
        try
        {
            if(shown)
            {
                var identity=ImGui.GetCursorScreenPos();var identityDraw=ImGui.GetWindowDrawList();
                identityDraw.AddRectFilled(identity,identity+new Vector2(48*scale),Tint(.08f,.145f,.19f),7*scale);
                identityDraw.AddRect(identity,identity+new Vector2(48*scale),ImGui.GetColorU32(Accent with{W=.5f}),7*scale);
                ImGui.SetCursorScreenPos(identity+new Vector2(3*scale));DrawIcon(new(entry.Name,entry.Icon,null,""),42*scale);
                ImGui.SetCursorScreenPos(identity+new Vector2(59,8)*scale);ImGui.SetNextItemWidth(Math.Max(50*scale,ImGui.GetContentRegionAvail().X));
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(8,7)*scale);
                var name=entry.Name;if(ImGui.InputText("##quick-entry-name",ref name,80))entry.Name=name;
                ImGui.PopStyleVar();
                ImGui.SetCursorScreenPos(identity+new Vector2(0,61)*scale);ImGui.TextColored(QuickHeading,"Category");
                ImGui.SetCursorScreenPos(identity+new Vector2(62,55)*scale);ImGui.SetNextItemWidth(Math.Max(40*scale,ImGui.GetContentRegionAvail().X));
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(8,6)*scale);
                if(ImGui.BeginCombo("##quick-entry-category",QuickCategoryLabel(entry.Category)))
                {foreach(var c in quickEmotes.Categories)if(ImGui.Selectable(QuickCategoryLabel(c.Id)+"##"+c.Id,c.Id==entry.Category))entry.Category=c.Id;ImGui.EndCombo();}
                ImGui.PopStyleVar();
                ImGui.SetCursorScreenPos(identity+new Vector2(0,90)*scale);
                if(editor.Adding&&quickEmotes.Entries.Count>0)
                {
                    PadPlan(4);using(fonts?.Small.Push())ImGui.TextColored(Muted,"Save as");ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                    var replace=quickEmotes.Entries.FirstOrDefault(e=>e.Id==editor.ReplaceId);
                    if(ImGui.BeginCombo("##quick-replace-slot",replace is null?"New Quick Emote":"Update: "+replace.Name))
                    {
                        if(ImGui.Selectable("New Quick Emote",replace is null))editor.ReplaceId="";
                        foreach(var old in quickEmotes.Entries)
                            if(ImGui.Selectable("Update: "+old.Name+"##"+old.Id,editor.ReplaceId==old.Id))
                            {editor.ReplaceId=old.Id;entry.Name=old.Name;entry.Category=old.Category;}
                        ImGui.EndCombo();
                    }
                }
                PadPlan(7);using(fonts?.Small.Push())ImGui.TextWrapped($"{entry.ModName} · {ReviewOptionLabel(entry.OptionLabel).Name}");
                if(editor.PendingOptionsLoad||editor.Loading is not null){PadPlan(6);using(fonts?.Small.Push())ImGui.TextWrapped(editor.PendingOptionsLoad?"Playback options will load when Penumbra is ready.":"Loading saved options…");}
                if(editor.Error is {} error&&error!="Check the Penumbra status before continuing.")
                {PadPlan(6);using(fonts?.Small.Push())ImGui.TextWrapped(error);}
                PadPlan(6);
                if(DrawReviewButton("Playback options##quick-entry-options",new(ImGui.GetContentRegionAvail().X,26*scale)))editor.PlaybackOptionsOpen=true;

            }
        }
        finally{ImGui.EndChild();}
        ImGui.SetCursorScreenPos(panel+new Vector2(14*scale,dimensions.Y-41*scale));
        if(DrawReviewButton("Cancel##quick-entry",new(85*scale,29*scale))){CloseQuickEntry(true);return;}
        ImGui.SameLine(0,7*scale);
        var valid=quickEmotes.Enabled&&!string.IsNullOrWhiteSpace(entry.Name)&&!entry.Name.Any(char.IsControl)&&quickEmotes.Categories.Any(c=>c.Id==entry.Category)&&editor.Loading is null;
        ImGui.BeginDisabled(!valid);
        if(Primary(editor.Adding?"Add to bar":"Save##quick-entry",new(width-92*scale,29*scale),out _))
        {
            entry.Name=entry.Name.Trim();
            if(editor.Adding&&editor.ReplaceId.Length==0)quickEmotes.Entries.Add(entry);
            else if(editor.Adding)
            {var index=quickEmotes.Entries.FindIndex(e=>e.Id==editor.ReplaceId);if(index>=0){entry.Id=editor.ReplaceId;quickEmotes.Entries[index]=entry;}}
            else{var index=quickEmotes.Entries.FindIndex(e=>e.Id==entry.Id);if(index>=0)quickEmotes.Entries[index]=entry;}
            EditQuickLibrary();CloseQuickEntry();Notify(editor.Adding?"Added to Quick Emotes.":"Quick Emote saved.");
        }
        ImGui.EndDisabled();QuickOverlayDrag(window,size);
    }
}
