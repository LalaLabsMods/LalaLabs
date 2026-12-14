using System.Numerics;
using System.Globalization;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private bool changelogOpen;
    private bool changelogResetScroll;
    private readonly string changelogReadPath;
    private readonly ChangelogReadState changelogRead;
    private readonly HashSet<string> expandedChangelog = [ChangelogContent.Entries[0].Id];
    private Task? changelogSave;
    private bool HasUnreadChangelog => ChangelogContent.Entries.Any(e=>changelogRead.IsUnread(e.Id));

    private void ToggleChangelog()
    {
        changelogOpen = !changelogOpen;
        if (!changelogOpen) return;
        changelogResetScroll=true;
        settingsOpen = helpOpen = botEditorOpen = false;
    }

    private void MarkChangelogRead(string id)
    {
        if (changelogRead.MarkRead(id) is not {} json) return;
        var previous = changelogSave;
        changelogSave = backgroundWork.Start(async () =>
        {
            // Keep writes ordered if several entries are opened in quick succession.
            if (previous is not null) try { await previous.ConfigureAwait(false); } catch { }
            try { await Task.Run(()=>Storage.AtomicText(changelogReadPath,json)).ConfigureAwait(false); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            { log.Debug(ex,"LalaLabs could not save changelog read status"); }
        });
    }

    private void DrawChangelog()
    {
        var scale = Scale;
        PadPlan(16);
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var backSize = new Vector2(22,26)*scale;
        ImGui.PushStyleColor(ImGuiCol.Button,Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##back-changelog",backSize); }
        finally { ImGui.PopStyleColor(); }
        DrawGlyph(FontAwesomeIcon.ChevronLeft,start+backSize/2,ImGui.IsItemHovered()?Accent:Muted);
        if(ImGui.IsItemHovered()) ShowTooltip("Back");
        if (back) { changelogOpen=false; return; }
        using(fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(start+new Vector2(27*scale,(backSize.Y-ImGui.GetTextLineHeight())/2));
            ImGui.TextUnformatted("What’s new");
        }

        const string reminder="After an update, mods that previously failed may now convert. Restore a mod or a single animation to try conversion again.";
        var reminderTop=start+new Vector2(0,44)*scale;
        float reminderHeight;
        using(fonts?.Body.Push()) reminderHeight=ImGui.CalcTextSize(reminder,false,Math.Max(1,width-64*scale)).Y+28*scale;
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(reminderTop,reminderTop+new Vector2(width,reminderHeight),ImGui.GetColorU32(Amber with{W=.09f}),9*scale);
        draw.AddRect(reminderTop,reminderTop+new Vector2(width,reminderHeight),ImGui.GetColorU32(Amber with{W=.8f}),9*scale);
        DrawGlyph(FontAwesomeIcon.InfoCircle,reminderTop+new Vector2(18*scale,reminderHeight/2),Amber);
        draw.AddLine(reminderTop+new Vector2(34,14)*scale,reminderTop+new Vector2(34*scale,reminderHeight-14*scale),ImGui.GetColorU32(Amber with{W=.5f}));
        ImGui.SetCursorScreenPos(reminderTop+new Vector2(48,14)*scale);
        using(fonts?.Body.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+Math.Max(1,width-64*scale));
            try { ImGui.TextUnformatted(reminder); } finally { ImGui.PopTextWrapPos(); }
        }
        ImGui.SetCursorScreenPos(reminderTop+new Vector2(0,reminderHeight+14*scale));
        var opened=BeginPageScroll("changelog-entries",Math.Max(30*scale,ImGui.GetContentRegionAvail().Y));
        try
        {
            if (!opened) return;
            if(changelogResetScroll) { ImGui.SetScrollY(0);changelogResetScroll=false; }
            foreach(var entry in ChangelogContent.Entries)
            {
                DrawChangelogEntry(entry);
                PadPlan(12);
            }
        }
        finally { EndPageScroll(); }
    }

    private void DrawChangelogEntry(ChangelogContent.Entry entry)
    {
        var scale=Scale;
        var start=ImGui.GetCursorScreenPos();
        var width=ImGui.GetContentRegionAvail().X;
        var expanded=expandedChangelog.Contains(entry.Id);
        var unread=changelogRead.IsUnread(entry.Id);
        var draw=ImGui.GetWindowDrawList();
        const float headerHeight=72;
        var bottom=start.Y+headerHeight*scale;
        draw.ChannelsSplit(2);
        try
        {
            draw.ChannelsSetCurrent(1);
            if(ImGui.InvisibleButton("##changelog-"+entry.Id,new Vector2(width,headerHeight*scale)))
            { if(expanded)expandedChangelog.Remove(entry.Id);else expandedChangelog.Add(entry.Id);expanded=!expanded; }
            DrawGlyph(expanded?FontAwesomeIcon.ChevronUp:FontAwesomeIcon.ChevronDown,start+new Vector2(width-18*scale,27*scale),Muted);
            ImGui.SetCursorScreenPos(start+new Vector2(16,14)*scale);
            using(fonts?.Heading.Push()) ImGui.TextUnformatted(FitSingleLine("Version "+entry.Version,width-(unread?104:50)*scale));
            if(unread)
            {
                using var font=fonts?.Subtitle.Push();
                var labelSize=ImGui.CalcTextSize("NEW");
                var badgeSize=new Vector2(labelSize.X+12*scale,22*scale);
                var badge=start+new Vector2(width-38*scale-badgeSize.X,16*scale);
                draw.AddRectFilled(badge,badge+badgeSize,ImGui.GetColorU32(Amber),5*scale);
                draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(badge+(badgeSize-labelSize)/2),ImGui.GetColorU32(Ink),"NEW");
            }
            ImGui.SetCursorScreenPos(start+new Vector2(16,42)*scale);
            using(fonts?.Body.Push()) ImGui.TextColored(Muted,entry.Date.ToString("d MMMM yyyy",CultureInfo.InvariantCulture));
            if(expanded)
            {
                ImGui.SetCursorScreenPos(start+new Vector2(16,80)*scale);
                ImGui.Indent(16*scale);
                try
                {
                    using var font=fonts?.Body.Push();
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+Math.Max(1,width-32*scale));
                    try
                    {
                        if(entry.Sample)
                        {
                            using(fonts?.Small.Push()) ImGui.TextColored(Muted,"Sample update — layout preview only.");
                            PadPlan(16);
                        }
                        foreach(var section in entry.Sections)
                        {
                            using(fonts?.Action.Push()) ImGui.TextColored(Accent,section.Title);
                            PadPlan(6);
                            foreach(var item in section.Items)
                            {
                                var bullet=ImGui.GetCursorScreenPos()+new Vector2(3*scale,ImGui.GetTextLineHeight()/2);
                                draw.AddCircleFilled(bullet,2*scale,ImGui.GetColorU32(Accent));
                                ImGui.Indent(12*scale);
                                try { ImGui.TextWrapped(item); }
                                finally { ImGui.Unindent(12*scale); }
                                PadPlan(6);
                            }
                            PadPlan(12);
                        }
                    }
                    finally { ImGui.PopTextWrapPos(); }
                    bottom=ImGui.GetCursorScreenPos().Y+4*scale;
                }
                finally { ImGui.Unindent(16*scale); }
            }
            draw.ChannelsSetCurrent(0);
            draw.AddRectFilled(start,new Vector2(start.X+width,bottom),Tint(.07f,.14f,.18f),10*scale);
            draw.AddRect(start,new Vector2(start.X+width,bottom),Tint(.30f,.46f,.50f),10*scale);
        }
        finally { draw.ChannelsMerge(); }
        if(expanded&&unread&&ImGui.IsRectVisible(start+new Vector2(0,headerHeight*scale),new Vector2(start.X+width,bottom))) MarkChangelogRead(entry.Id);
        ImGui.SetCursorScreenPos(new Vector2(start.X,bottom));
        ImGui.Dummy(Vector2.Zero);
    }
}
