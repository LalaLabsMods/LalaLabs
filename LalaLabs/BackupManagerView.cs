using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawManagedRestoreConfirmation(BackupManager state,Backups.RecoveryPlan approved,Vector2 panel,Vector2 available)
    {
        var scale=Scale;var padding=16*scale;var gap=8*scale;
        var width=Math.Min(available.X,360*scale);var contentWidth=width-2*padding;
        var message=state.Reconnect
            ?"Reconnect this backup to the selected mod? Existing backup records will be kept."
            :"Restore these LalaLabs changes? Conflicting edits and the restore backup will be kept.";
        var textHeight=ImGui.CalcTextSize(message,false,contentWidth).Y;
        var headingHeight=ImGui.GetTextLineHeight();
        var buttonHeight=34*scale;
        var height=padding*2+headingHeight+12*scale+textHeight+18*scale+buttonHeight;
        var origin=SnapToPixel(panel+(available-new Vector2(width,height))/2);
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin,origin+new Vector2(width,height),Tint(.078f,.135f,.155f),10*scale);
        draw.AddRect(origin,origin+new Vector2(width,height),ImGui.GetColorU32(Accent with{W=.5f}),10*scale);
        ImGui.SetCursorScreenPos(origin+new Vector2(padding));
        ImGui.TextUnformatted(state.Reconnect?"Reconnect backup?":"Restore changes?");
        ImGui.SetCursorScreenPos(origin+new Vector2(padding,padding+headingHeight+12*scale));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+contentWidth);
        ImGui.TextUnformatted(message);
        ImGui.PopTextWrapPos();
        var buttons=origin+new Vector2(padding,height-padding-buttonHeight);
        var half=(contentWidth-gap)/2;
        ImGui.SetCursorScreenPos(buttons);
        if(DrawReviewButton("Cancel##confirm-backups",new Vector2(half,buttonHeight)))state.Confirm=false;
        ImGui.SetCursorScreenPos(buttons+new Vector2(half+gap,0));
        if(Primary(state.Reconnect?"Reconnect":"Restore",new Vector2(half,buttonHeight),out _))
        {
            state.Confirm=false;var reconnect=state.Reconnect;var selectedIds=state.Selected.ToHashSet(StringComparer.Ordinal);
            StartManagedBackupAction(state,approved.Mod,()=>
            {
                RequirePenumbraReady(approved.Mod);
                if(reconnect){backups.ReconnectBackup(approved.Backup.Id,approved.Mod,approved.Fingerprint,OperationToken);return -1;}
                return backups.RestoreSelected(approved,selectedIds,OperationToken);
            });
        }
    }

    private void DrawBackupManager(Vector2 window,Vector2 size)
    {
        if(backupManager is not {} state)return;
        PollBackupManager(state);
        if(!state.Busy&&ImGui.IsKeyPressed(ImGuiKey.Escape,false))
        {if(state.Confirm)state.Confirm=false;else backupManager=null;return;}
        var scale=Scale;
        var panelSize=new Vector2(Math.Min(size.X-24*scale,480*scale),Math.Min(size.Y-40*scale,660*scale));
        var panel=SnapToPixel(window+(size-panelSize)/2);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.025f,.05f,.06f,.68f),14*scale);
        // A confirmation replaces the interactive backup page for this frame.
        // Parent draw-list overlays cannot cover or intercept an existing child
        // window reliably; do not submit that child behind the confirmation.
        if(state.Confirm&&!state.Busy&&state.Plan is {} approved)
        {
            DrawManagedRestoreConfirmation(state,approved,panel,panelSize);
            return;
        }
        draw.AddRectFilled(panel,panel+panelSize,Tint(.078f,.135f,.155f),10*scale);
        draw.AddRect(panel,panel+panelSize,ImGui.GetColorU32(Accent with{W=.5f}),10*scale);
        ImGui.SetCursorScreenPos(panel+new Vector2(8,5)*scale);
        ImGui.InvisibleButton("##drag-backups",new Vector2(panelSize.X-50*scale,35*scale));
        if(ImGui.IsItemActivated()){chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}
        ImGui.SetCursorScreenPos(panel+new Vector2(16,15)*scale);
        using(fonts?.Heading.Push())ImGui.TextUnformatted("Manage backups");
        var close=panel+new Vector2(panelSize.X-36*scale,11*scale);
        ImGui.SetCursorScreenPos(close);ImGui.BeginDisabled(state.Busy);
        if(DrawReviewButton("##close-backups",new Vector2(24*scale)))backupManager=null;
        DrawGlyph(FontAwesomeIcon.Times,close+new Vector2(12*scale),Muted);ImGui.EndDisabled();
        var width=panelSize.X-32*scale;
        string Fit(string text,float available)
        {
            var fontSize=ImGui.GetFontSize();
            if(!state.TextCache.TryGetValue(text,out var cached)||cached.Width!=available||cached.Size!=fontSize)
            {
                if(state.TextCache.Count>4096)state.TextCache.Clear();
                state.TextCache[text]=cached=(available,fontSize,FitSingleLine(text,available));
            }
            return cached.Text;
        }
        ImGui.SetCursorScreenPos(panel+new Vector2(16,43)*scale);
        using(fonts?.Small.Push())
        {
            var name=state.Mod?.Name??"All saved backups";
            ImGui.TextColored(Muted,Fit(name,width));if(ImGui.IsItemHovered())ShowTooltip(name);
        }
        ImGui.BeginDisabled(state.Busy||state.Confirm);
        ImGui.SetCursorScreenPos(panel+new Vector2(16,65)*scale);
        var tabWidth=(width-9*scale)/4;
        var tabs=new[]{"Overview","Animations","History","PMP files"};
        for(var i=0;i<tabs.Length;i++)
        {
            if(i>0)ImGui.SameLine(0,3*scale);
            if(DrawReviewButton(tabs[i],new Vector2(tabWidth,28*scale),state.Tab==i)){state.Tab=i;state.Page=0;}
        }
        ImGui.EndDisabled();

        // Header and footer stay fixed. Everything scrollable is laid out using
        // this child's true content width, which already excludes its scrollbar.
        ImGui.SetCursorScreenPos(panel+new Vector2(16,104)*scale);
        if(ImGui.BeginChild("backups-scroll-body",new Vector2(width,panelSize.Y-185*scale),false,ImGuiWindowFlags.AlwaysVerticalScrollbar))
        {
            if(state.DrawnTab!=state.Tab||state.DrawnPage!=state.Page)
            {ImGui.SetScrollY(0);state.DrawnTab=state.Tab;state.DrawnPage=state.Page;}
            var bodyWidth=Math.Max(20*scale,ImGui.GetContentRegionAvail().X-6*scale);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+bodyWidth);
            ImGui.BeginDisabled(state.Busy||state.Confirm);
            try
            {
                if(state.Error is {} error){ImGui.TextColored(Amber,error);PadPlan(8);}
                if(state.Info is {} info){ImGui.TextWrapped(info);PadPlan(8);}
                if(state.Busy)ImGui.TextColored(Muted,state.Action is not null?"Applying backup action…":state.Reload is not null?"Reloading mod in Penumbra…":"Checking backups…");
                if(state.ReloadFailed&&state.ReloadTarget is {} reloadMod)
                {
                    if(DrawReviewButton("Retry Penumbra reload",new Vector2(bodyWidth,30*scale)))RetryManagedReload(state,reloadMod);
                    PadPlan(8);
                }
                switch(state.Tab)
                {
                    case 0: Overview(bodyWidth);break;
                    case 1: Animations(bodyWidth);break;
                    case 2: History(bodyWidth);break;
                    case 3:
                        Section("Full mod snapshots");
                        ImGui.TextWrapped("PMP files contain the whole mod. They are separate from the animation restore backup.");PadPlan(8);
                        ImGui.TextColored(Amber,"Importing a snapshot may replace edits made afterwards.");PadPlan(10);
                        if(DrawReviewButton("Open PMP backups folder",new Vector2(bodyWidth,30*scale)))Run(()=>
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(backups.PmpDirectory){UseShellExecute=true}));
                        break;
                }
            }
            finally{ImGui.EndDisabled();ImGui.PopTextWrapPos();}
        }
        ImGui.EndChild();
        var footer=panel+new Vector2(16,panelSize.Y/scale-70)*scale;
        draw.AddLine(footer-new Vector2(0,8*scale),footer+new Vector2(width,-8*scale),ImGui.GetColorU32(Muted with{W=.3f}));
        ImGui.SetCursorScreenPos(footer);
        var recovery=state.Recovery;
        var count=state.Tab==1?state.Selected.Count:recovery?.Available.Length??0;
        using(fonts?.Small.Push())ImGui.TextColored(Muted,state.Tab==1?$"{count} changes selected":recovery is null?"Choose a backup in History to begin.":$"{recovery.Available.Length} available · {recovery.Conflicts} need attention");
        ImGui.SetCursorScreenPos(footer+new Vector2(0,20*scale));
        ImGui.BeginDisabled(state.Busy||state.Confirm||recovery is null||recovery.Moved||state.Plan?.Backup.Pending==true||state.ReloadFailed||count==0||state.Tab==3);
        var action=state.Tab==1?"Restore selected changes":recovery?.Conflicts>0?"Restore available changes":"Restore all LalaLabs changes";
        if(Primary(action,new Vector2(width,34*scale),out _))
        {
            if(state.Tab!=1)state.Selected=recovery!.Available.ToHashSet(StringComparer.Ordinal);
            state.Reconnect=false;state.Confirm=true;
        }
        ImGui.EndDisabled();

        if(ImGui.IsMouseClicked(ImGuiMouseButton.Left)&&!ImGui.IsAnyItemHovered()&&!ImGui.IsAnyItemActive()
            &&ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)&&ImGui.IsMouseHoveringRect(window,window+size))
        {chromeDragging=false;chromeDragStart=(ImGui.GetMousePos(),window);}

        void Section(string title)
        {using(fonts?.Action.Push())ImGui.TextUnformatted(title);PadPlan(7);}
        void Small(string text,Vector4? colour=null)
        {using(fonts?.Small.Push())ImGui.TextColored(colour??Muted,text);}
        void Overview(float w)
        {
            var row=state.Presentation.Find(state.Id);
            if(row is null){ImGui.TextWrapped("Choose a dated backup in History to review or restore it.");if(DrawReviewButton("Choose a backup",new Vector2(w,30*scale)))state.Tab=2;return;}
            Section(row.Status);Small(row.DateLabel);PadPlan(10);
            ImGui.TextWrapped("Restore the original animation mappings while keeping your other mod edits.");PadPlan(10);
            if(state.Recovery is {} summary)
            {
                Section($"{summary.Groups.Length} animation / settings entries");
                Small($"{summary.Available.Length} changes can be restored.");
                if(summary.Restored>0)Small($"{summary.Restored} changes are already restored.");
                if(summary.Conflicts>0)ImGui.TextColored(Amber,$"{summary.Conflicts} changes need attention. See Animations for details.");
                PadPlan(10);
                if(DrawReviewButton("Review individual animations",new Vector2(w,30*scale)))state.Tab=1;
            }
            PadPlan(8);
            if(DrawReviewButton("Choose a different backup",new Vector2(w,28*scale)))state.Tab=2;
            Locate(w);
        }
        void Locate(float w)
        {
            if(state.Id is null)return;
            var row=state.Presentation.Find(state.Id);
            if(row?.Backup.Pending==true&&state.Mod is {} interrupted)
                if(DrawReviewButton("Recover interrupted restore",new Vector2(w,30*scale)))
                {
                    var id=state.Id;
                    StartManagedBackupAction(state,interrupted,()=>{RequirePenumbraReady(interrupted);return backups.RecoverInterruptedRestore(id,interrupted,OperationToken);});
                }
            if(state.Mod is not null&&state.Recovery?.Moved!=true)return;
            PadPlan(10);ImGui.TextWrapped("The original mod folder is not connected. Locate the moved mod to verify it before restoring.");
            if(DrawReviewButton("Locate moved mod",new Vector2(w,28*scale)))state.Locate=!state.Locate;
            if(state.Locate)
            {
                ImGui.SetNextItemWidth(w);
                if(ImGui.BeginCombo("##locate-backup-mod",Fit(state.Mod?.Name??"Select the moved mod",w-30*scale)))
                {
                    var clipper=ImGui.ImGuiListClipper();
                    try
                    {
                        clipper.Begin(state.Installed.Length);
                        while(clipper.Step())for(var i=clipper.DisplayStart;i<clipper.DisplayEnd;i++)
                        {
                            var mod=state.Installed[i];
                            if(ImGui.Selectable(mod.Name+"##"+mod.Key,state.Mod?.Key==mod.Key))
                            {state.Mod=mod;InspectManagedBackup(state,state.Id);}
                        }
                    }
                    finally{clipper.Destroy();}
                    ImGui.EndCombo();
                }
            }
            if(state.Recovery is {Moved:true,Plan.Evidence:>0})
                if(DrawReviewButton("Verify and reconnect",new Vector2(w,30*scale))){state.Reconnect=true;state.Confirm=true;}
        }
        void History(float w)
        {
            Section("Choose a backup");Small("Dates refer to the saved snapshot, not each file edit.");PadPlan(5);
            if(state.AllMods){ImGui.SetNextItemWidth(w);if(ImGui.InputTextWithHint("##backup-history-search","Search backup names",ref state.Search,200))state.Page=0;}
            var rows=state.Presentation.Visible(state.Mod,state.AllMods,state.Search);
            if(rows.Length==0)ImGui.TextWrapped("No backups found in this view.");
            Pagination(rows.Length);
            for(var i=state.Page*20;i<Math.Min(rows.Length,(state.Page+1)*20);i++)
            {
                var row=rows[i];ImGui.PushID(row.Backup.Id);
                var label=Fit(row.Backup.Name,w-20*scale);
                if(DrawReviewButton(label+"##history",new Vector2(w,29*scale),state.Id==row.Backup.Id))
                {
                    state.Id=row.Backup.Id;state.Plan=null;state.Recovery=null;state.Selected.Clear();state.Error=row.Backup.Error;
                    if(state.AllMods||state.Mod is null)state.Mod=row.Installed;
                    if(state.Mod is not null)InspectManagedBackup(state,row.Backup.Id);
                    state.Tab=0;
                }
                Small(row.DateLabel);Small(row.Status+" · "+row.Summary);
                if(ImGui.IsItemHovered())ShowTooltip(row.Backup.Directory??"Original folder not recorded.");
                if(row.Backup.Error is {} recoveryError)Small(recoveryError,Amber);
                PadPlan(12);ImGui.PopID();
            }
        }
        void Pagination(int count)
        {
            var pages=Math.Max(1,(count+19)/20);state.Page=Math.Clamp(state.Page,0,pages-1);
            if(pages<2)return;
            if(DrawReviewButton("Previous",new Vector2(75*scale,25*scale)))state.Page=Math.Max(0,state.Page-1);
            ImGui.SameLine();ImGui.TextUnformatted($"{state.Page+1}/{pages}");ImGui.SameLine();
            if(DrawReviewButton("Next",new Vector2(55*scale,25*scale)))state.Page=Math.Min(pages-1,state.Page+1);
            PadPlan(6);
        }
        void Animations(float w)
        {
            if(state.Recovery is not {} summary){ImGui.TextWrapped("Choose a backup in History first.");return;}
            Section("Select animations to restore");
            Small("Related files and face variants are grouped together.");PadPlan(8);
            if(summary.Conflicts>0&&ImGui.Checkbox("Only show items needing attention",ref state.ConflictsOnly))state.Page=0;
            // Grouping and labels are cached; only the current page is rendered.
            var groups=state.ConflictsOnly?summary.AttentionGroups:summary.Groups;
            Pagination(groups.Length);
            for(var i=state.Page*20;i<Math.Min(groups.Length,(state.Page+1)*20);i++)
            {
                var group=groups[i];ImGui.PushID(group.Id);
                var chosen=group.Available.Length>0&&group.Available.All(state.Selected.Contains);
                ImGui.BeginDisabled(group.Available.Length==0||summary.Moved);
                ImGui.SetNextItemWidth(w);
                if(ImGui.Checkbox(Fit(group.Heading,w-35*scale),ref chosen))
                    foreach(var id in group.Available){if(chosen)state.Selected.Add(id);else state.Selected.Remove(id);}
                ImGui.EndDisabled();
                Small(Fit(group.Context,w));if(ImGui.IsItemHovered())ShowTooltip(group.Context);
                Small(Fit(group.Adjustment,w));if(ImGui.IsItemHovered())ShowTooltip(group.Adjustment);
                Small(group.SavedUtc is {} date?"Settings snapshot saved "+date.ToLocalTime().ToString("dd MMM yyyy, HH:mm"):"Change date not recorded in this older backup.");
                var status=group.Conflict?"Needs attention · your conflicting edits will be kept":group.Available.Length==0?"Already restored":$"{group.Available.Length} mapping changes available";
                Small(status,group.Conflict?Amber:Muted);
                var expanded=state.Details.Contains(group.Id);
                var at=ImGui.GetCursorScreenPos();
                if(DrawReviewButton("##restore-file-details",new Vector2(w,26*scale)))
                {if(expanded)state.Details.Remove(group.Id);else state.Details.Add(group.Id);}
                var glyphs=ImGui.GetWindowDrawList();
                glyphs.AddText(at+new Vector2(8*scale,(26*scale-ImGui.GetTextLineHeight())/2),ImGui.GetColorU32(Accent),$"Files and restore details ({group.Changes.Length})");
                DrawGlyph(expanded?FontAwesomeIcon.ChevronDown:FontAwesomeIcon.ChevronRight,at+new Vector2(w-13*scale,13*scale),Accent);
                if(expanded)
                foreach(var change in group.Changes)
                {
                    PadPlan(4);Small(summary.FileLabels[change.Id]);
                    Small(change.Available?"Can restore original mapping":change.Restored?"Already restored":change.Reason??"Cannot safely restore",change.Available?Muted:Amber);
                    if(ImGui.IsItemHovered())ShowTooltip(change.Label);
                }
                PadPlan(10);ImGui.Separator();PadPlan(9);ImGui.PopID();
            }
        }
    }
}
