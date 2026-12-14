using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly string dockLayoutPath;
    private DockPlacement dockPlacement = new(DockEdge.Right, .5f);
    private bool dockLayoutLoaded;
    private bool docked;
    private Vector2? dockPress;
    private bool dockDragging;
    private bool dockWasBusy;
    private double dockResultUntil;
    private bool dockOperationComplete;
    private float dockExpandHover;

    private void MarkDockOperationComplete()
    {
        if (docked && stage is null && !ExpressBusyCommand
            && operationCancellation?.IsCancellationRequested != true)
            dockOperationComplete = true;
    }

    private void EnsureDockLayoutLoaded()
    {
        if (!dockLayoutLoaded)
        {
            dockLayoutLoaded = true;
            try
            {
                if (File.Exists(dockLayoutPath)
                    && JsonSerializer.Deserialize<DockPlacement>(File.ReadAllText(dockLayoutPath), JsonData.Options) is { } saved
                    && Enum.IsDefined(saved.Edge) && float.IsFinite(saved.Offset))
                    dockPlacement = saved with { Offset = Math.Clamp(saved.Offset, 0, 1) };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                log.Warning(ex, "LalaLabs could not read the dock position");
            }
        }
    }

    private void MinimiseToDock()
    {
        StopQuickDockPreview();
        EnsureDockLayoutLoaded();
        dockPress = null;
        dockDragging = dockWasBusy = false;
        dockResultUntil = 0;
        dockOperationComplete = false;
        dockExpandHover = 0;
        docked = true;
    }

    private void DrawDock(bool preview=false)
    {
        // Minimised splash stages still need to advance on the same timing as the full window.
        if (stage is { Shown: 0 } current) current.Shown = Stopwatch.GetTimestamp();
        var now = ImGui.GetTime();
        var busy = stage is not null || testing is not null || quickPlaybackTask is not null || ExpressBusyCommand
            || screen == Screen.Browse && browserLoad is not null;
        if (dockWasBusy && !busy)
        {
            dockResultUntil = now + 2.5;
            ResetWelcomeIdle();
        }
        dockWasBusy = busy;

        var viewport = ImGui.GetMainViewport();
        var placement=preview?quickPreviewPlacement:dockPlacement;
        var scale = Scale;
        var showBot=playbackSettings.ShowMinimisedBot;
        var mouse = ImGui.GetMousePos();
        var tapped = false;
        if (dockPress is { } press)
        {
            var threshold = 5 * scale;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (ImGui.IsMousePosValid())
                {
                    dockDragging |= Vector2.DistanceSquared(mouse, press) >= threshold * threshold;
                    if (dockDragging)
                    {
                        placement=DockPlacement.AtPointer(mouse,viewport.Pos,viewport.Size,scale,showBot,quickEmotes.Enabled);
                        if(preview)quickPreviewPlacement=placement;else dockPlacement=placement;
                    }
                }
            }
            else
            {
                if (dockDragging) { if(!preview) SaveDockLayout(); }
                else
                {
                    tapped = true;
                    if (!busy) dockResultUntil = 0;
                }
                dockPress = null;
                dockDragging = false;
            }
        }

        var size = placement.Size(scale, viewport.Size,showBot,quickEmotes.Enabled);
        if (size.X <= 0 || size.Y <= 0) return;
        var dockPosition=placement.Position(viewport.Pos,viewport.Size,scale,showBot,quickEmotes.Enabled);
        ImGui.SetNextWindowPos(SnapToPixel(dockPosition), ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.Zero);
        var flags = ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoFocusOnAppearing;
        if(preview&&PromptOpen)flags|=ImGuiWindowFlags.NoInputs;
        var drawTab = ImGui.Begin(preview?"Dock preview###LalaLabsQuickPreviewDock":"LalaLabs###LalaLabsDock", flags);
        try
        {
            if (drawTab) DrawDockTab(size, busy, now < dockResultUntil, tapped,placement.Edge,preview);
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleVar(2);
        }
        DrawQuickEmoteBar(dockPosition,size,preview,placement.Edge);
    }

    private void DrawDockTab(Vector2 size, bool busy, bool showResult, bool tapped,DockEdge edge,bool preview)
    {
        var position = ImGui.GetWindowPos();
        var scale = Scale;
        var horizontal = edge is DockEdge.Top or DockEdge.Bottom;
        var showBot=playbackSettings.ShowMinimisedBot;
        var stripe = MathF.Min(24 * scale,(horizontal?size.Y:size.X)/(showBot?3:1));
        var stripSize = horizontal ? new Vector2(size.X, stripe) : new Vector2(stripe, size.Y);
        var stripeAtStart = edge is DockEdge.Right or DockEdge.Bottom;
        var stripeStart = stripeAtStart ? position : position + size - stripSize;
        var robotStart = stripeAtStart ? position + (horizontal ? new Vector2(0, stripe) : new Vector2(stripe, 0)) : position;
        var robotSize = size - (horizontal ? new Vector2(0, stripe) : new Vector2(stripe, 0));
        var showUpdate = showBot&&!preview&&pluginUpdates.AvailableVersion is not null;
        var updateSize = new Vector2(20 * scale);
        var updatePosition = robotStart + robotSize - updateSize - new Vector2(3 * scale);
        var overUpdate = showUpdate && ImGui.IsMouseHoveringRect(updatePosition, updatePosition + updateSize);
        var (corners, arrow) = edge switch
        {
            DockEdge.Left => (ImDrawFlags.RoundCornersRight, FontAwesomeIcon.ChevronRight),
            DockEdge.Top => (ImDrawFlags.RoundCornersBottom, FontAwesomeIcon.ChevronDown),
            DockEdge.Bottom => (ImDrawFlags.RoundCornersTop, FontAwesomeIcon.ChevronUp),
            _ => (ImDrawFlags.RoundCornersLeft, FontAwesomeIcon.ChevronLeft),
        };

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(position, position + size, false);
        try
        {
            draw.AddRectFilled(position, position + size, Tint(.075f, .122f, .145f), 13 * scale, corners);
            draw.AddRect(position + new Vector2(.5f), position + size - new Vector2(.5f), Tint(.23f, .39f, .39f), 13 * scale, corners);
            var divider = horizontal ? new Vector2(0, stripe) : new Vector2(stripe, 0);
            var split = stripeAtStart ? position + divider : stripeStart;
            var length = horizontal ? new Vector2(size.X, 0) : new Vector2(0, size.Y);
            var inset = horizontal ? new Vector2(6 * scale, 0) : new Vector2(0, 6 * scale);
            draw.AddLine(split + inset, split + length - inset, Tint(.19f, .32f, .33f));

            ImGui.SetCursorScreenPos(stripeStart);
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
            bool expand;
            var expandSize=quickEmotes.Enabled?(horizontal?new Vector2(stripSize.X/2,stripSize.Y):new Vector2(stripSize.X,stripSize.Y/2)):stripSize;
            var expandCorners=!quickEmotes.Enabled?corners:edge switch
            {
                DockEdge.Left=>ImDrawFlags.RoundCornersTopRight,
                DockEdge.Top=>ImDrawFlags.RoundCornersBottomLeft,
                DockEdge.Bottom=>ImDrawFlags.RoundCornersTopLeft,
                _=>ImDrawFlags.RoundCornersTopLeft,
            };
            try { expand = ImGui.Button("##expand-lalalabs", expandSize); }
            finally { ImGui.PopStyleColor(3); }
            if(!showBot)
            {
                if(ImGui.IsItemActivated())dockPress=ImGui.GetMousePos();
                expand&=tapped;
            }
            var expandHovered = ImGui.IsItemHovered();
            var expandFocused = ImGui.IsItemFocused();
            var expandPressed = ImGui.IsItemActive();
            var hoverTarget = expandHovered || expandFocused ? 1f : 0f;
            dockExpandHover += (hoverTarget - dockExpandHover)
                * (1 - MathF.Exp(-16 * ImGui.GetIO().DeltaTime));
            var highlight = dockOperationComplete ? new Vector4(.4f, 1, .67f, 1) : Accent;
            if (dockExpandHover > .001f)
            {
                draw.AddRectFilled(stripeStart, stripeStart + expandSize,
                    ImGui.GetColorU32(highlight with { W = dockExpandHover * (expandPressed ? .23f : .13f) }),
                    13 * scale, expandCorners);
            }
            if (expandHovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (expandHovered) DrawQuickTooltip(preview?"End layout preview":"Open LalaLabs",anchorMin:stripeStart,anchorMax:stripeStart+expandSize);
            var arrowDirection = edge switch
            {
                DockEdge.Left => new Vector2(1, 0),
                DockEdge.Top => new Vector2(0, 1),
                DockEdge.Bottom => new Vector2(0, -1),
                _ => new Vector2(-1, 0),
            };
            var arrowCenter = stripeStart + expandSize / 2 + arrowDirection * (1.5f * scale * dockExpandHover);
            var arrowColor = Vector4.Lerp(Muted, Accent, dockExpandHover);
            if (dockOperationComplete)
            {
                var pulse = .8f + .2f * MathF.Sin((float)(ImGui.GetTime() % 3) * MathF.Tau / 3);
                for (var layer = 5; layer >= 1; layer--)
                    draw.AddCircleFilled(arrowCenter, (5 + layer * 2) * scale,
                        ImGui.ColorConvertFloat4ToU32(new Vector4(.3f, .95f, .62f, .025f * pulse)), 24);
                arrowColor = new Vector4(.4f, 1, .67f, 1);
            }
            DrawGlyph(arrow, arrowCenter, arrowColor);
            if (expand)
            {
                if(preview)StopQuickDockPreview();
                else{dockOperationComplete = false;docked = false;quickBarOpen=false;}
            }

            if(quickEmotes.Enabled)
            {
                var quickAt=stripeStart+(horizontal?new Vector2(expandSize.X,0):new Vector2(0,expandSize.Y));
                ImGui.SetCursorScreenPos(quickAt);
                var click=ImGui.InvisibleButton("##dock-quick-emotes",expandSize);var hover=ImGui.IsItemHovered();
                if(!showBot)
                {
                    if(ImGui.IsItemActivated())dockPress=ImGui.GetMousePos();
                    click&=tapped;
                }
                draw.AddLine(quickAt,quickAt+(horizontal?new Vector2(0,stripSize.Y):new Vector2(stripSize.X,0)),Tint(.23f,.36f,.42f));
                var quickCorners=edge switch
                {
                    DockEdge.Left=>ImDrawFlags.RoundCornersBottomRight,
                    DockEdge.Top=>ImDrawFlags.RoundCornersBottomRight,
                    DockEdge.Bottom=>ImDrawFlags.RoundCornersTopRight,
                    _=>ImDrawFlags.RoundCornersBottomLeft,
                };
                if(hover||quickBarOpen||preview)draw.AddRectFilled(quickAt,quickAt+expandSize,ImGui.GetColorU32(Accent with{W=.15f}),13*scale,quickCorners);
                DrawGlyph(FontAwesomeIcon.ThLarge,quickAt+expandSize/2,hover||quickBarOpen||preview?Accent:Muted);
                if(hover)DrawQuickTooltip(preview?"End layout preview":quickBarOpen?"Close Quick Emotes":"Open Quick Emotes",anchorMin:quickAt,anchorMax:quickAt+expandSize);
                if(click){if(preview)StopQuickDockPreview();else quickBarOpen=!quickBarOpen;}
            }

            if(!showBot)
            {
                ImGui.SetCursorScreenPos(robotStart);
                ImGui.InvisibleButton("##compact-dock-grab",robotSize);
                if(ImGui.IsItemActivated())dockPress=ImGui.GetMousePos();
                var logoHovered=ImGui.IsItemHovered()&&!dockDragging;
                DrawCompactDockLogo(robotStart,robotSize,logoHovered);
                if(logoHovered)DrawQuickTooltip("LalaLabs","Drag to move",anchorMin:robotStart,anchorMax:robotStart+robotSize);
                return;
            }
            ImGui.SetCursorScreenPos(robotStart);
            var hovered = false;
            // A disabled overlapping item can still claim ImGui's hovered ID.
            // Leave the update button's hit area free unless a dock drag began
            // elsewhere and needs to retain its active item until release.
            if (!overUpdate || dockPress is not null)
            {
                ImGui.InvisibleButton("##dock-grab", robotSize);
                if (ImGui.IsItemActivated()) dockPress = ImGui.GetMousePos();
                hovered = ImGui.IsItemHovered() && !dockDragging && !overUpdate;
            }
            var expression = busy ? screen is Screen.Analyse or Screen.VerifyExisting ? MascotExpression.Analysing : MascotExpression.Converting
                : showResult ? notice.Length > 0 || notification?.Icon == FontAwesomeIcon.ExclamationTriangle
                    ? MascotExpression.NeedsReview : MascotExpression.ReadyToTest
                : MascotExpression.Welcome;
            var appearance = supporterMembership.Latest.Active ? botAppearance : new BotAppearance();
            var (artScale, centerY) = appearance.CompactLayout(robotSize, scale);
            var origin = robotStart + robotSize / 2 - new Vector2(0, centerY * artScale);
            draw.PushClipRect(robotStart, robotStart + robotSize, true);
            try { DrawMascotArt(expression, origin, artScale, hovered, tapped && !overUpdate, compact: true); }
            finally { draw.PopClipRect(); }
            if (showUpdate)
            {
                ImGui.BeginDisabled(dockDragging || dockPress is not null);
                try { DrawPluginUpdateButton(updatePosition, updateSize, compact: true); }
                finally { ImGui.EndDisabled(); }
            }
        }
        finally { draw.PopClipRect(); }
    }

    private void SaveDockLayout()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dockLayoutPath)!);
            Storage.AtomicText(dockLayoutPath, JsonSerializer.Serialize(dockPlacement, JsonData.Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning(ex, "LalaLabs could not save the dock position");
        }
    }

    private void DrawCompactDockLogo(Vector2 position,Vector2 size,bool hovered=false)
    {
        var scale=Scale;var logoSize=new Vector2(28*scale);
        var at=SnapToPixel(position+(size-logoSize)/2);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(at,at+logoSize,Tint(.125f,.224f,.212f),8*scale);
        if(hovered)draw.AddRectFilled(at,at+logoSize,ImGui.GetColorU32(Accent with{W=.12f}),8*scale);
        draw.AddRect(at,at+logoSize,ImGui.GetColorU32(hovered?Accent:ThemeColor(.22f,.38f,.35f)),8*scale);
        DrawGlyph(FontAwesomeIcon.Flask,at+logoSize/2,Accent);
    }
}
