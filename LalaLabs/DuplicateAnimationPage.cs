using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record DuplicateAnimationPrompt(ReviewTest Test,EmoteDisplay Emote);
    private DuplicateAnimationPrompt? duplicateAnimationPrompt;
    private string duplicateOptionName="";
    private bool duplicateFullOption=true;
    private bool duplicateLipSync;
    private bool jumpToDuplicate=true;
    private (string Directory,int Option,int Animation)? duplicateScrollTarget;

    private void OpenDuplicateAnimation(ReviewTest test,EmoteDisplay emote)
    {
        ActivateBatchOption(test.Option);
        if(review is not {} current)return;
        if(OptionDuplication.Unavailable(current,test) is {} reason)throw new UserNoticeException(reason);
        duplicateOptionName=OptionDuplication.SuggestName(current,test.Option);
        duplicateFullOption=true;
        duplicateLipSync=false;
        duplicateAnimationPrompt=new(test,emote);
    }

    private void DrawDuplicateAnimation(Vector2 window,Vector2 size,bool focus)
    {
        if(duplicateAnimationPrompt is not {} prompt || review is not {} current)return;
        if(focus)ImGui.SetWindowFocus();
        var scale=Scale;
        string? lipTooltip=null;
        const string fullDescription="Copies all content in this option value, including any non-Lalafell versions.";
        const string singleDescription="Keeps connected animations and shared support files. Other animations in this value are excluded.";
        var panelWidth=Math.Min(366*scale,size.X-32*scale);
        var width=panelWidth-32*scale;
        var contentWidth=width-ImGui.GetStyle().ScrollbarSize;
        var issue=OptionDuplication.NameIssue(current,prompt.Test.Option,duplicateOptionName);
        var lipScope=OptionDuplication.LipSyncScope(current,prompt.Test,duplicateFullOption);
        var bodyHeight=ImGui.GetTextLineHeight();
        float smallHeight,descriptionHeight,issueHeight;
        using(fonts?.Small.Push())
        {
            smallHeight=ImGui.GetTextLineHeight();
            descriptionHeight=ImGui.CalcTextSize(fullDescription,false,Math.Max(1,contentWidth-26*scale)).Y
                +ImGui.CalcTextSize(singleDescription,false,Math.Max(1,contentWidth-26*scale)).Y;
            issueHeight=issue is null?0:ImGui.CalcTextSize(issue,false,Math.Max(1,contentWidth)).Y+12*scale;
        }
        // Size around the actual wrapped content; retain scrolling for short windows.
        var contentHeight=2*smallHeight+5*bodyHeight+122*scale+descriptionHeight+issueHeight+(lipScope.Attached?52*scale:0);
        var panelSize=new Vector2(panelWidth,Math.Min(contentHeight+112*scale,size.Y-92*scale));
        var panel=SnapToPixel(window+(size-panelSize)/2);
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)){duplicateAnimationPrompt=null;return;}
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.025f,.05f,.06f,.72f),14*scale);
        draw.AddRectFilled(panel,panel+panelSize,Tint(.078f,.135f,.155f),10*scale);
        draw.AddRect(panel,panel+panelSize,Tint(.32f,.49f,.60f),10*scale);
        ImGui.SetCursorScreenPos(panel+new Vector2(16,16)*scale);
        using(fonts?.Action.Push())ImGui.TextUnformatted("Duplicate animation");
        var close=panel+new Vector2(panelSize.X-35*scale,10*scale);
        ImGui.SetCursorScreenPos(close);
        if(ImGui.InvisibleButton("Close##duplicate",new Vector2(24*scale))){duplicateAnimationPrompt=null;return;}
        DrawGlyph(FontAwesomeIcon.Times,close+new Vector2(12*scale),Muted);
        ImGui.SetCursorScreenPos(panel+new Vector2(16,49)*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(8,5)*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,5*scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize,scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(6,6)*scale);
        ImGui.PushStyleColor(ImGuiCol.FrameBg,ThemeColor(.12f,.20f,.26f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,ThemeColor(.18f,.30f,.37f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive,ThemeColor(.22f,.36f,.43f));
        ImGui.PushStyleColor(ImGuiCol.Border,Accent with{W=.65f});
        ImGui.PushStyleColor(ImGuiCol.CheckMark,Accent);
        try
        {
            if(ImGui.BeginChild("duplicate-content",new Vector2(width,panelSize.Y-112*scale),false))
            {
                using(fonts?.Small.Push())ImGui.TextColored(Muted,FitSingleLine($"{prompt.Emote.Name} · {ReviewOptionLabel(prompt.Test.Option.Label).Name}",contentWidth));
                PadPlan(8);
                ImGui.TextUnformatted("New option name");
                ImGui.SetNextItemWidth(contentWidth);
                ImGui.InputText("##duplicate-name",ref duplicateOptionName,512);
                PadPlan(8);
                ImGui.TextUnformatted("What to include");
                if(ImGui.RadioButton("Full option (recommended)",duplicateFullOption))duplicateFullOption=true;
                Description(fullDescription);
                PadPlan(4);
                if(ImGui.RadioButton("This animation only",!duplicateFullOption))duplicateFullOption=false;
                Description(singleDescription);
                PadPlan(8);
                if(lipScope.Attached)
                {
                    if(lipScope.CopyReason is not null)duplicateLipSync=false;
                    var lipRowStart=ImGui.GetCursorScreenPos();
                    ImGui.BeginDisabled(lipScope.CopyReason is not null);
                    ImGui.Checkbox("Also duplicate lip sync",ref duplicateLipSync);
                    var hover=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);ImGui.EndDisabled();
                    Description(lipScope.CopyReason is not null?"Lip sync is controlled by another option.":duplicateLipSync?"Creates a separate lip-sync copy for this option.":"Keeps the existing lip-sync connection.");
                    if(hover||ImGui.IsMouseHoveringRect(lipRowStart,new Vector2(lipRowStart.X+contentWidth,ImGui.GetCursorScreenPos().Y)))
                        lipTooltip=lipScope.CopyReason??"On: create an independent lip-sync copy. Off: keep the duplicate connected to the existing lip-sync file.";
                    PadPlan(8);
                }
                using(fonts?.Small.Push())ImGui.Checkbox("Jump to duplicate after creation",ref jumpToDuplicate);
                if(issue is not null)
                {
                    PadPlan(6);
                    using(fonts?.Small.Push())
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text,Amber);
                        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+contentWidth);
                        ImGui.TextWrapped(issue);
                        ImGui.PopTextWrapPos();ImGui.PopStyleColor();
                    }
                }
            }
            ImGui.EndChild();
        }
        finally {ImGui.PopStyleColor(5);ImGui.PopStyleVar(4);}
        ImGui.SetCursorScreenPos(panel+new Vector2(16*scale,panelSize.Y-49*scale));
        var half=(width-8*scale)/2;
        if(DrawReviewButton("Cancel##duplicate",new Vector2(half,33*scale)))duplicateAnimationPrompt=null;
        ImGui.SameLine(0,8*scale);
        ImGui.BeginDisabled(OptionDuplication.NameIssue(current,prompt.Test.Option,duplicateOptionName) is not null);
        var create=Primary("Create duplicate",new Vector2(half,33*scale),out _);
        ImGui.EndDisabled();
        if(create)Run(()=>CreateDuplicateAnimation(prompt));
        if(lipTooltip is not null)
        {
            ImGui.SetCursorScreenPos(window+Vector2.One);
            var shown=ImGui.BeginChild("duplicate-lip-tooltip",size-new Vector2(2),false,
                ImGuiWindowFlags.NoBackground|ImGuiWindowFlags.NoInputs|ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse);
            try{if(shown)DrawWindowTooltip(lipTooltip,window,size);}finally{ImGui.EndChild();}
        }

        void Description(string text)
        {
            using var font=fonts?.Small.Push();
            ImGui.Indent(26*scale);
            ImGui.PushStyleColor(ImGuiCol.Text,Muted);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+Math.Max(1,contentWidth-26*scale));
            ImGui.TextWrapped(text);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
            ImGui.Unindent(26*scale);
        }
    }

    private void CreateDuplicateAnimation(DuplicateAnimationPrompt prompt)
    {
        ActivateBatchOption(prompt.Test.Option);
        if(review is not {} current || selected is not {} mod)return;
        RequirePenumbraReady(mod);
        EndTest();
        var name=duplicateOptionName;
        var full=duplicateFullOption;
        var copyLip=duplicateLipSync&&OptionDuplication.LipSyncScope(current,prompt.Test,full).Attached;
        var jump=jumpToDuplicate;
        var pendingFeedback=feedbackWrite;
        duplicateAnimationPrompt=null;
        screen=Screen.Convert;
        StartStage("Creating independent option files…",.2f,RunDisk(()=>
        {
            pendingFeedback?.GetAwaiter().GetResult();
            var originals=backups.OriginalRedirects(mod,current).GetValueOrDefault(prompt.Test.Option.Id);
            return OptionDuplication.Create(current,prompt.Test,name,full,originals,OperationToken,duplicateLipSync:copyLip);
        }),conversion=>Apply(conversion,retry:true,reapplyAdjustments:false,recordConversion:false,afterApply:ready=>
        {
            reviewSummary=batchSummary=null;
            ClearReviewRendering();
            if(jump)
            {
                reviewSearch="";reviewSearchMod=null;
                reviewStatusFilters.Clear();reviewStatusFilters.UnionWith(ReviewFilters.AllStatuses);
                reviewTypeFilters.Clear();reviewTypeFilters.UnionWith(ReviewFilters.AllTypes);
                reviewEmoteFilters.Clear();reviewFilterRevision++;
                duplicateScrollTarget=(mod.Directory,ready.Session.Options.Max(o=>o.Id),prompt.Test.Versions[0].Id);
            }
            Notify("Duplicate created. Each version can now be edited separately.",FontAwesomeIcon.CheckCircle);
        }),Screen.Review);
    }
}
