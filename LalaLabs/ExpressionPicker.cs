using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private sealed record ExpressionPicker(ReviewTest Test, EmoteDisplay Emote, IReadOnlyList<ExpressionApplicationChoice> Choices, bool StandaloneFace, bool FullAnimation);
    private ExpressionPicker? expressionPicker;
    private sealed record ExpressionLipChoice(ExpressionPicker Picker,uint Selection,ExpressionLipConflict Conflict,Review Original,string ModKey);
    private ExpressionLipChoice? expressionLipPrompt;
    private uint? expressionSelection;
    private bool expressionCustomTab;
    private string expressionSearch="";
    private bool expressionFavouritesOnly;
    private bool expressionFullAnimation = true;

    private void OpenExpressionPicker(ReviewTest test, EmoteDisplay emote)
    {
        if (test.PlaybackAnimations.Any(animation => animation.IsLipSync && animation.LipSyncFullFace)) return;
        ActivateBatchOption(test.Option);
        var standalone=test.Animations.Length>0 && test.Animations.All(a=>FacialConversion.IsFace(a) && !a.IsLipSync);
        var targets=standalone ? ExpressionConversion.StandaloneFaces(test) : test.PlaybackAnimations;
        if(targets.Length==0)return;
        expressionSelection = targets.First().AttachedExpression;
        expressionCustomTab=targets.First().AttachedExpression is not null&&targets.First().AttachedCustomExpression is not null;
        var choices=ExpressionChoices();
        if(targets.First().AttachedCustomExpression is {} applied&&!choices.Any(c=>c.Id==applied.Id))
            choices=choices.Append(new(applied.Id,applied.Name,applied.Icon,applied.Library,applied)).ToArray();
        expressionSearch="";expressionFavouritesOnly=false;
        expressionFullAnimation=targets.First().ExpressionFullAnimation??true;
        expressionPicker = new(test, emote, ExpressionApplicationChoice.Build(choices),standalone,expressionFullAnimation);
    }

    private void DrawExpressionPicker(Vector2 window, Vector2 size, bool focus)
    {
        if (expressionPicker is not { } picker) return;
        if (focus) ImGui.SetWindowFocus();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { expressionPicker = null; return; }
        var scale = Scale;
        var panelSize = new Vector2(MathF.Min(354 * scale, size.X - 24 * scale), MathF.Min(456 * scale, size.Y - 76 * scale));
        var panel = SnapToPixel(window + (size - panelSize) / 2);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(window + Vector2.One, window + size - Vector2.One, Tint(.025f, .05f, .06f, .72f), 14 * scale);
        draw.AddRectFilled(panel, panel + panelSize, Tint(.065f, .115f, .15f), 10 * scale);
        draw.AddRect(panel, panel + panelSize, Tint(.3f, .47f, .57f), 10 * scale);
        var padding = 14 * scale;
        var width = panelSize.X - 2 * padding;
        string? hoveredExpression = null;
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, padding));
        using (fonts?.Subtitle.Push()) ImGui.TextUnformatted("Choose an expression");
        var infoAt = new Vector2(ImGui.GetItemRectMax().X + 5 * scale, panel.Y + 10 * scale);
        ImGui.SetCursorScreenPos(infoAt);
        ImGui.InvisibleButton("##expression-mod-details",new Vector2(22 * scale));
        DrawGlyph(FontAwesomeIcon.InfoCircle,infoAt+new Vector2(11 * scale),Muted);
        if(ImGui.IsItemHovered())hoveredExpression=$"{picker.Emote.Name} · {ReviewOptionLabel(picker.Test.Option.Label).Name}";
        ImGui.SetCursorScreenPos(panel+new Vector2(panelSize.X-35*scale,8*scale));
        if(DrawReviewButton("##close-expression-picker",new Vector2(25*scale))){expressionPicker=null;return;}
        DrawGlyph(FontAwesomeIcon.Times,panel+new Vector2(panelSize.X-22.5f*scale,20.5f*scale),Muted);

        var resetScroll=false;
        var favourites=studioFavourites.GetValueOrDefault("apply")??[];
        ImGui.SetCursorScreenPos(panel+new Vector2(padding,36*scale));
        var searchAt=ImGui.GetCursorScreenPos();var searchWidth=width-36*scale;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(29,7)*scale);
        ImGui.SetNextItemWidth(searchWidth);
        if(ImGui.InputTextWithHint("##apply-expression-search","Search expressions",ref expressionSearch,80))resetScroll=true;
        var searchHeight=ImGui.GetItemRectSize().Y;
        ImGui.PopStyleVar();
        DrawGlyph(FontAwesomeIcon.Search,SnapToPixel(searchAt+new Vector2(14*scale,searchHeight/2)),Muted);
        var favouriteAt=searchAt+new Vector2(searchWidth+6*scale,0);
        ImGui.SetCursorScreenPos(favouriteAt);
        if(DrawReviewButton("##apply-expression-favourites",new Vector2(30*scale,searchHeight),expressionFavouritesOnly))
        {expressionFavouritesOnly=!expressionFavouritesOnly;resetScroll=true;}
        DrawLibraryStar(favouriteAt+new Vector2(15*scale,searchHeight/2),expressionFavouritesOnly);
        if(ImGui.IsItemHovered())hoveredExpression=expressionFavouritesOnly?"Show all expressions":"Show favourites only";
        var tabsY=36*scale+searchHeight+8*scale;
        ImGui.SetCursorScreenPos(panel + new Vector2(padding, tabsY));
        var tabWidth=(width-8*scale)/2;
        if(StudioTab("Default##expression-tab",new Vector2(tabWidth,26*scale),!expressionCustomTab))
        {expressionCustomTab=false;resetScroll=true;}
        ImGui.SameLine(0,8*scale);
        if(StudioTab("My expressions##expression-tab",new Vector2(tabWidth,26*scale),expressionCustomTab))
        {expressionCustomTab=true;resetScroll=true;}
        var lineX=panel.X+padding+(expressionCustomTab?tabWidth+8*scale:0);
        draw.AddLine(new(panel.X+padding,panel.Y+tabsY+29*scale),new(panel.X+padding+width,panel.Y+tabsY+29*scale),Tint(.25f,.39f,.49f),scale);
        draw.AddLine(new(lineX,panel.Y+tabsY+29*scale),new(lineX+tabWidth,panel.Y+tabsY+29*scale),ImGui.GetColorU32(Accent),2*scale);
        var gridY=tabsY+37*scale;var bottom=panel.Y+panelSize.Y-46*scale;
        var promptY=bottom-35*scale;
        var timingAvailable=!picker.StandaloneFace&&picker.Test.PlaybackAnimations.All(ExpressionConversion.IsBody);
        var timingY=promptY-27*scale;
        ImGui.SetCursorScreenPos(panel+new Vector2(padding,gridY));
        var gridHeight = MathF.Max(30 * scale,(timingAvailable?timingY:promptY)-panel.Y-gridY-8*scale);
        var words=expressionSearch.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var choices=picker.Choices.Where(c=>(c.Expression.Custom is not null)==expressionCustomTab
            &&c.Matches(words)&&(!expressionFavouritesOnly||favourites.Contains(c.FavouriteKey))).ToArray();
        var restoreSearch=picker.StandaloneFace?"vanilla default original restore":"original default restore";
        var showOriginal=!expressionCustomTab&&!expressionFavouritesOnly&&words.All(w=>restoreSearch.Contains(w.TrimStart('/'),StringComparison.OrdinalIgnoreCase));
        var opened = ImGui.BeginChild("expression-grid", new Vector2(width, gridHeight), false,ImGuiWindowFlags.AlwaysVerticalScrollbar);
        try
        {
            if (opened)
            {
                if(resetScroll)ImGui.SetScrollY(0);
                var gap = 6 * scale;
                var cellWidth = (ImGui.GetContentRegionAvail().X - 2 * gap) / 3;
                var cellSize = new Vector2(cellWidth, 98 * scale);
                var origin = ImGui.GetCursorScreenPos();
                var total=choices.Length+(showOriginal?1:0);
                if(total==0)
                {
                    using(fonts?.Small.Push())ImGui.TextColored(Muted,expressionCustomTab&&!picker.Choices.Any(c=>c.Expression.Custom is not null)
                        ?"No saved expressions yet.":expressionFavouritesOnly?"No favourite expressions match.":"No expressions match your search.");
                }
                for (var index = 0; index < total; index++)
                {
                    var choice=showOriginal&&index==0?null:choices[index-(showOriginal?1:0)];
                    var expression=choice?.Expression;
                    var position = origin + new Vector2(index % 3 * (cellWidth + gap), index / 3 * (cellSize.Y + gap));
                    ImGui.SetCursorScreenPos(position);
                    ImGui.PushID(choice?.FavouriteKey??"original");
                    var selected = expressionSelection == expression?.Id;
                    var clicked=ImGui.InvisibleButton("expression", cellSize);
                    var hovered = ImGui.IsItemHovered();
                    var star=position+new Vector2(cellWidth-12*scale,11*scale);
                    var starHovered=hovered&&choice is not null&&ImGui.IsMouseHoveringRect(star-new Vector2(10*scale),star+new Vector2(10*scale));
                    if(hovered)hoveredExpression=choice is null?(picker.StandaloneFace?"Default vanilla expression for this animation":"Restore this animation's original expression"):
                        starHovered?(favourites.Contains(choice.FavouriteKey)?"Remove from favourites":"Add to favourites"):expression!.Name+"\n"+choice.Details;
                    if(hovered&&!starHovered&&expression?.Custom is not null&&picker.Test.Animations.Any(a=>a.IsLipSync))
                        hoveredExpression+="\nOnly eyes and brows are applied while lip sync controls the mouth.";
                    draw = ImGui.GetWindowDrawList();
                    draw.AddRectFilled(position, position + cellSize, selected || hovered ? Tint(.12f,.23f,.29f) : Tint(.085f,.145f,.18f), 8 * scale);
                    draw.AddRect(position, position + cellSize, selected ? ImGui.GetColorU32(Accent) : Tint(.24f,.39f,.48f), 8 * scale);
                    if(selected)DrawGlyph(FontAwesomeIcon.CheckCircle,position+new Vector2(12,11)*scale,Accent);
                    if (expression is null) DrawGlyph(FontAwesomeIcon.UndoAlt, position + new Vector2(cellWidth / 2, 29 * scale), Accent);
                    else
                    {
                        ImGui.SetCursorScreenPos(position + new Vector2((cellWidth - 30 * scale) / 2, 13 * scale));
                        DrawIcon(new(expression.Name, expression.Icon, null, ""), 30 * scale);
                        DrawLibraryStar(star,favourites.Contains(choice!.FavouriteKey));
                    }
                    using (fonts?.Small.Push())
                    {
                        var name = expression?.Name ?? (picker.StandaloneFace ? "Vanilla default" : "Original");var textWidth=cellWidth-8*scale;
                        var text = ImGui.CalcTextSize(name,false,textWidth);
                        var textAt=SnapToPixel(position+new Vector2(Math.Max(4*scale,(cellWidth-text.X)/2),47*scale));
                        draw.PushClipRect(position,position+new Vector2(cellWidth,77*scale),true);
                        try{draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),textAt,ImGui.GetColorU32(selected?new Vector4(.92f,.96f,.99f,1):Muted),name,textWidth);}
                        finally{draw.PopClipRect();}
                        var badge=expression?.Custom is null?"Expression":"Custom";
                        var badgeColor=expression?.Custom is null?new Vector4(.57f,.69f,.77f,1):new Vector4(.75f,.68f,.9f,1);
                        var badgeWidth=ImGui.CalcTextSize(badge).X+10*scale;
                        var badgeAt=position+new Vector2((cellWidth-badgeWidth)/2,80*scale);
                        draw.AddRectFilled(badgeAt,badgeAt+new Vector2(badgeWidth,14*scale),ImGui.GetColorU32(badgeColor with{W=.12f}),6*scale);
                        draw.AddText(ImGui.GetFont(),ImGui.GetFontSize(),SnapToPixel(badgeAt+new Vector2(5,0)*scale),ImGui.GetColorU32(badgeColor),badge);
                    }
                    if(clicked)
                    {
                        if(starHovered)
                        {
                            if(!favourites.Add(choice!.FavouriteKey))favourites.Remove(choice.FavouriteKey);
                            studioFavourites["apply"]=favourites;SaveStudioFavourites();
                        }
                        else expressionSelection=expression?.Id;
                    }
                    ImGui.PopID();
                }
                ImGui.SetCursorScreenPos(origin+new Vector2(0,((total+2)/3)*(cellSize.Y+gap)));
                ImGui.Dummy(new Vector2(1, 1));
            }
        }
        finally { ImGui.EndChild(); }
        if(timingAvailable)
        {
            ImGui.SetCursorScreenPos(new Vector2(panel.X+padding,timingY));
            ImGui.BeginDisabled(expressionSelection is null);
            ImGui.Checkbox("Apply to full animation",ref expressionFullAnimation);
            ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                hoveredExpression="On: hold from the start through the full animation. Off: replace expressions only during their original start and end times.";
        }
        ImGui.SetCursorScreenPos(new Vector2(panel.X+padding+18*scale,promptY));
        using(fonts?.Small.Push())
        {
            ImGui.PushStyleColor(ImGuiCol.Text,Muted);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width-18*scale);
            ImGui.TextWrapped("Create new expressions in Expression Studio on the homepage.");
            ImGui.PopTextWrapPos();ImGui.PopStyleColor();
        }
        DrawGlyph(FontAwesomeIcon.InfoCircle,new Vector2(panel.X+padding+6*scale,promptY+6*scale),Muted);
        ImGui.SetCursorScreenPos(new Vector2(panel.X + padding, bottom));
        if (DrawReviewButton("Cancel", new Vector2(72 * scale, 32 * scale))) expressionPicker = null;
        ImGui.SetCursorScreenPos(new Vector2(panel.X + padding + 80 * scale, bottom));
        var validSelection=expressionSelection is null?showOriginal:choices.Any(c=>c.Expression.Id==expressionSelection);
        ImGui.BeginDisabled(!validSelection);
        if (Primary("Apply", new Vector2(width - 80 * scale, 32 * scale), out _))
        {
            expressionPicker = null;
            Run(() => ApplyExpression(picker with { FullAnimation=expressionFullAnimation }, expressionSelection));
        }
        ImGui.EndDisabled();
        if (hoveredExpression is not null)
        {
            var cursor = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(window + Vector2.One);
            // A later sibling child renders above the grid's own draw list.
            var tooltip = ImGui.BeginChild("expression-tooltip-layer", size - new Vector2(2), false,
                ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try { if (tooltip) DrawWindowTooltip(hoveredExpression, window, size); }
            finally
            {
                ImGui.EndChild();
                ImGui.SetCursorScreenPos(cursor);
            }
        }
    }

    private void ApplyExpression(ExpressionPicker picker, uint? selection,ExpressionLipAction? lipAction=null)
    {
        if (review is not { } current || selected is null) return;
        RequirePenumbraReady(selected);
        var optionId = picker.Test.Option.Id;
        var ids = (picker.StandaloneFace ? ExpressionConversion.StandaloneFaces(picker.Test) : picker.Test.PlaybackAnimations).Select(animation => animation.Id).ToArray();
        if(lipAction is null&&selection is not null&&picker.Test.PlaybackAnimations.All(ExpressionConversion.IsBody))
        {
            EndTest();screen=Screen.Convert;var token=OperationToken;var modKey=selected.Key;
            StartStage("Checking lip-sync connection…",.2f,
                RunDisk(()=>ExpressionConversion.InspectLipConflict(current,optionId,ids,token)),conflict=>
                {
                    screen=Screen.Review;
                    if(review!=current||selected?.Key!=modKey)return;
                    if(conflict.HasLipSync)expressionLipPrompt=new(picker,selection.Value,conflict,current,modKey);
                    else ApplyExpression(picker,selection,ExpressionLipAction.Standard);
                },Screen.Review);
            return;
        }
        var action=lipAction??ExpressionLipAction.Standard;
        var linkedFollowUp = LinkedFollowUp(picker.Test, (applied, peer, primary) =>
        {
            var targets = picker.StandaloneFace ? ExpressionConversion.StandaloneFaces(peer) : peer.PlaybackAnimations;
            if (targets.Length != peer.Animations.Length) throw new LalaTrainer.Core.UserNoticeException("The expression is unavailable for this gender.");
            return expressionConversion.ForPreparation(OperationToken).Change(applied, optionId, targets.Select(a => a.Id).ToArray(), selection,action,picker.FullAnimation);
        });
        if (!picker.StandaloneFace && selection is null && picker.Test.Animations.All(animation => animation.AttachedExpression is null))
            return;
        EndTest();
        screen = Screen.Convert;
        StartStage("Preparing facial expression…", .2f,
            RunDisk(() => expressionConversion.ForPreparation(OperationToken).Change(current, optionId, ids, selection,action,picker.FullAnimation)), conversion =>
                Apply(conversion, retry: true, afterApply: linkedFollowUp), Screen.Review);
    }

    private void DrawExpressionLipChoice(Vector2 window,Vector2 size)
    {
        if(expressionLipPrompt is not {} pending)return;
        if(review!=pending.Original||selected?.Key!=pending.ModKey){expressionLipPrompt=null;return;}
        void Cancel(){expressionLipPrompt=null;expressionPicker=pending.Picker;}
        if(ImGui.IsKeyPressed(ImGuiKey.Escape,false)){Cancel();return;}
        var scale=Scale;var width=MathF.Min(330*scale,size.X-28*scale);var inner=width-28*scale;
        const string message="This animation already has lip sync. Replacing it will disconnect the lip sync from this animation and apply your chosen expression.";
        const string detail="Other animations using that lip sync will stay unchanged. Choosing Original will restore the connection.";
        float messageHeight,detailHeight;
        using(fonts?.Body.Push())messageHeight=ImGui.CalcTextSize(message,false,inner).Y;
        using(fonts?.Small.Push())detailHeight=ImGui.CalcTextSize(detail,false,inner).Y;
        var messageY=44*scale;var detailY=messageY+messageHeight+10*scale;
        var keepY=detailY+detailHeight+14*scale;
        var buttonsY=keepY+(pending.Conflict.CanKeep?40*scale:0);
        var dimensions=new Vector2(width,buttonsY+46*scale);var p=SnapToPixel(window+(size-dimensions)/2);
        var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(window+Vector2.One,window+size-Vector2.One,Tint(.02f,.04f,.06f,.72f),14*scale);
        draw.AddRectFilled(p,p+dimensions,Tint(.065f,.115f,.15f),10*scale);
        draw.AddRect(p,p+dimensions,Tint(.3f,.47f,.57f),10*scale);
        ImGui.SetCursorScreenPos(p+new Vector2(14,14)*scale);
        using(fonts?.Subtitle.Push())ImGui.TextUnformatted("Replace lip sync?");
        void Paragraph(string text,float y,bool small)
        {
            ImGui.SetCursorScreenPos(p+new Vector2(14*scale,y));
            using((small?fonts?.Small:fonts?.Body)?.Push())
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+inner);
                ImGui.TextUnformatted(text);ImGui.PopTextWrapPos();
            }
        }
        Paragraph(message,messageY,false);Paragraph(detail,detailY,true);
        if(pending.Conflict.CanKeep)
        {
            ImGui.SetCursorScreenPos(p+new Vector2(14*scale,keepY));
            if(DrawReviewButton("Keep lip sync · Eyes and brows only",new(inner,32*scale)))
            {expressionLipPrompt=null;Run(()=>ApplyExpression(pending.Picker,pending.Selection,ExpressionLipAction.Keep));return;}
        }
        var cancelWidth=82*scale;
        ImGui.SetCursorScreenPos(p+new Vector2(14*scale,buttonsY));
        if(DrawReviewButton("Cancel##expression-lip",new(cancelWidth,32*scale))){Cancel();return;}
        ImGui.SetCursorScreenPos(p+new Vector2(14*scale+cancelWidth+8*scale,buttonsY));
        if(Primary("Replace lip sync",new(inner-cancelWidth-8*scale,32*scale),out _))
        {expressionLipPrompt=null;Run(()=>ApplyExpression(pending.Picker,pending.Selection,ExpressionLipAction.Replace));}
    }
}
