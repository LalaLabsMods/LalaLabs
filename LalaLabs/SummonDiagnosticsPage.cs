using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private Vector2? summonDiagnosticMenu;
    private readonly SummonTestResult[] summonDiagnosticFeedback = new SummonTestResult[3];
    private string? summonDiagnosticReport;
    private (SummonConversion.DiagnosticTimelineChoice Choice, string Label)[] summonDiagnosticChoices = [];
    private string? summonDiagnosticSelectedCaller;
    private string summonDiagnosticSearch = "";
    private string SummonReportDirectory => Path.Combine(pi.GetPluginConfigDirectory(), "diagnostics", "summons");

    private void DrawSummonDiagnosticMenu(Vector2 window, Vector2 size)
    {
        if (summonDiagnosticMenu is not { } anchor) return;
        const float menuHeight = 84;
        var dimensions = new Vector2(Math.Min(260 * Scale, size.X - 24 * Scale), menuHeight * Scale);
        var position = Vector2.Clamp(anchor + new Vector2(-dimensions.X + 24 * Scale, 28 * Scale), window + new Vector2(12, 60) * Scale,
            window + size - dimensions - new Vector2(12 * Scale));
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsMouseHoveringRect(position, position + dimensions))
        { summonDiagnosticMenu = null; return; }
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(position, position + dimensions, Tint(.078f, .135f, .155f), 9 * Scale);
        draw.AddRect(position, position + dimensions, Tint(.25f, .41f, .40f), 9 * Scale);
        var current = review;
        var busy = testing is not null || reloadPending || stage is not null || PenumbraStatus != Readiness.Ready;
        var locked = !supporterMembership.Latest.Active;
        var rescan = Item("Rescan", "##rescan-summons", FontAwesomeIcon.SyncAlt, 0, current is not null && !busy && !locked,
            locked ? "Experimental features require Ko-Fi membership" : "Check which summon adjustments are supported.");
        var active = current?.Summons is { } state && (state.Sizing || state.Position || state.Position2);
        var revert = Item("Revert", "##revert-summons", FontAwesomeIcon.UndoAlt, 1, current is not null && !busy && active,
            "Restore original summon size and position. Other animation and VFX adjustments are kept.");
        var clicked = false;
        if (rescan || revert)
        {
            summonDiagnosticMenu = null;
            if (rescan) Run(() => ScanSummonAdjustments(current!));
            else Run(() => ChangeSummonAdjustment(current!, false, false, null, null));
        }
        else if (clicked)
        {
            summonDiagnosticMenu = null;
            EndTest(); Array.Clear(summonDiagnosticFeedback); summonDiagnosticReport = null;
            summonDiagnosticSelectedCaller = null;
            summonDiagnosticSearch = "";
            summonDiagnosticChoices = SummonConversion.DiagnosticTimelineChoices(current!).Select(choice =>
            {
                var label = choice.Kind == "AnimationPap" ? emotes.Find(new AnimationCase { TargetKeys = [choice.GamePath] }).Name
                    : Path.GetFileNameWithoutExtension(choice.GamePath);
                var race = choice.Kind == "AnimationPap" ? choice.GamePath.Split('/')[2].ToUpperInvariant() : "Timeline";
                return (choice, $"{label} · {race}");
            }).ToArray();
            screen = Screen.SummonDiagnostics;
        }

        bool Item(string label, string id, FontAwesomeIcon icon, int row, bool enabled, string tooltip)
        {
            var top = position + new Vector2(4, 4 + row * 38 + (row == 2 ? 8 : 0)) * Scale;
            var rowSize = new Vector2(dimensions.X - 8 * Scale, 38 * Scale);
            ImGui.SetCursorScreenPos(top);
            ImGui.BeginDisabled(!enabled);
            var pressed = ImGui.InvisibleButton(id, rowSize);
            var hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
            ImGui.EndDisabled();
            if (hovered && enabled) draw.AddRectFilled(top, top + rowSize, ImGui.GetColorU32(Accent with { W = .08f }), 6 * Scale);
            var colour = enabled ? Accent : Muted with { W = .45f };
            DrawGlyph(icon, top + new Vector2(17, 19) * Scale, colour);
            draw.AddText(top + new Vector2(36 * Scale, (rowSize.Y - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(colour), label);
            if (hovered) ShowTooltip(tooltip);
            return pressed;
        }
    }

    private void DrawSummonDiagnostics()
    {
        PadPlan(16);
        var start = ImGui.GetCursorScreenPos();
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##summon-report-back", new Vector2(22, 26) * Scale); }
        finally { ImGui.PopStyleColor(); }
        DrawGlyph(FontAwesomeIcon.ChevronLeft, start + new Vector2(11, 13) * Scale, Accent);
        if (back) { screen = Screen.Review; return; }
        ImGui.SameLine();
        using (fonts?.Heading.Push()) ImGui.TextUnformatted("Summons report");
        PadPlan(12);
        ImGui.TextWrapped("Help improve summon sizing and positioning, including summons that could not be adjusted.");
        PadPlan(10);
        using (fonts?.Small.Push())
        {
            ImGui.TextColored(Muted, "Includes technical structure and motion measurements.");
            ImGui.TextWrapped("No mod names, paths, filenames, bone names, original assets, source hashes or raw logs. Saved locally; nothing is sent automatically.");
            PadPlan(6);
            ImGui.TextColored(Muted, "Unusual technical structures may still be recognisable.");
        }
        PadPlan(16);
        ImGui.TextUnformatted("Which animation is this report about?");
        var selectedLabel = summonDiagnosticChoices.FirstOrDefault(c=>c.Choice.Key==summonDiagnosticSelectedCaller).Label
            ?? "All animations / not specified";
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##summon-report-animation-search","Search animations and mod options",ref summonDiagnosticSearch,200);
        if (ImGui.Selectable("All animations / not specified",summonDiagnosticSelectedCaller is null)) summonDiagnosticSelectedCaller=null;
        var choices = summonDiagnosticChoices.Where(c=>c.Choice.MatchesSearch(summonDiagnosticSearch,c.Label)).ToArray();
        var opened=BeginPageScroll("summon-report-animation-list",170*Scale);
        try
        {
            if (opened)
            {
                if (choices.Length==0) ImGui.TextColored(Muted,"No matching animations or options.");
                foreach (var choice in choices)
                {
                    var top=ImGui.GetCursorScreenPos();var width=ImGui.GetContentRegionAvail().X;
                    float detailHeight;
                    using (fonts?.Small.Push()) detailHeight=ImGui.CalcTextSize(choice.Choice.OptionLabel,false,Math.Max(1,width-12*Scale)).Y;
                    var titleHeight=ImGui.CalcTextSize(choice.Label,false,Math.Max(1,width-12*Scale)).Y;
                    var height=titleHeight+detailHeight+12*Scale;
                    var clicked=ImGui.InvisibleButton("##summon-choice-"+choice.Choice.Key,new Vector2(width,height));
                    var hovered=ImGui.IsItemHovered();
                    if (clicked) summonDiagnosticSelectedCaller=choice.Choice.Key;
                    if (hovered || summonDiagnosticSelectedCaller==choice.Choice.Key)
                        ImGui.GetWindowDrawList().AddRectFilled(top,top+new Vector2(width,height),
                            ImGui.GetColorU32(Accent with { W=summonDiagnosticSelectedCaller==choice.Choice.Key ? .16f : .08f }),5*Scale);
                    if (hovered) ShowTooltip(choice.Choice.GamePath);
                    ImGui.SetCursorScreenPos(top+new Vector2(6,4)*Scale);
                    ImGui.TextWrapped(choice.Label);
                    using (fonts?.Small.Push()) { ImGui.PushStyleColor(ImGuiCol.Text,Muted);ImGui.TextWrapped(choice.Choice.OptionLabel);ImGui.PopStyleColor(); }
                    ImGui.SetCursorScreenPos(top+new Vector2(0,height+4*Scale));
                }
            }
        }
        finally { EndPageScroll(); }
        using (fonts?.Small.Push())
        {
            ImGui.TextWrapped("Selected: "+selectedLabel);
            var selectedOption=summonDiagnosticChoices.FirstOrDefault(c=>c.Choice.Key==summonDiagnosticSelectedCaller).Choice;
            if (selectedOption is not null) ImGui.TextWrapped(selectedOption.OptionLabel);
            ImGui.TextWrapped("Animation and option names stay here; the report uses anonymous IDs.");
        }
        PadPlan(14);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("How did the adjustments look?");
        using (fonts?.Small.Push()) ImGui.TextWrapped("Leave unsupported or untested adjustments as Not tested.");
        var methods = new[] { "Adjust Size", "Adjust Position" };
        var labels = new[] { "Not tested", "Worked", "Incorrect" };
        for (var method = 0; method < methods.Length; method++)
        {
            PadPlan(9); ImGui.TextUnformatted(methods[method]);
            var width = (ImGui.GetContentRegionAvail().X - 12 * Scale) / 3;
            for (var choice = 0; choice < labels.Length; choice++)
            {
                if (choice > 0) ImGui.SameLine(0, 6 * Scale);
                if (DrawReviewButton(labels[choice] + $"##summon-result-{method}-{choice}", new(width, 28 * Scale), summonDiagnosticFeedback[method] == (SummonTestResult)choice))
                    summonDiagnosticFeedback[method] = (SummonTestResult)choice;
            }
        }
        PadPlan(18);
        if(!playbackSettings.EnableDiagnosticsCapture)
            ImGui.TextWrapped("Enable diagnostics capture in Settings to generate reports.");
        ImGui.BeginDisabled(!playbackSettings.EnableDiagnosticsCapture || review is null || !SummonConversion.HasDetected(review));
        if (Primary("Generate report", new Vector2(-1, 36 * Scale), out _)) Run(GenerateSummonReport);
        ImGui.EndDisabled();
        if (summonDiagnosticReport is not null)
        {
            PadPlan(10); ImGui.TextColored(Accent, "Report saved locally.");
            if (DrawReviewButton("Open report folder", new Vector2(-1, 30 * Scale))) Run(() =>
                Process.Start(new ProcessStartInfo(SummonReportDirectory) { UseShellExecute = true }));
        }
        PadPlan(10);
        if (DrawCenteredLink("Back to animations", FontAwesomeIcon.ChevronLeft)) screen = Screen.Review;
    }

    private void GenerateSummonReport()
    {
        RequireDiagnosticsCapture();
        if (review is not { } current || !SummonConversion.HasDetected(current)) throw new UserNoticeException("No summon was detected.");
        var feedback = summonDiagnosticFeedback.ToArray();
        var selectedCaller = summonDiagnosticSelectedCaller;
        var directory = SummonReportDirectory;
        screen = Screen.SummonReport;
        StartStage("Creating anonymous summons report…", .2f,
            RunDisk(() => SummonDiagnostics.Generate(directory, ExpressStore.Copy(current), feedback, OperationToken, DecodePredictiveSummon, selectedCaller)), report =>
            {
                summonDiagnosticReport = report; screen = Screen.SummonDiagnostics;
                Notify("Summons report saved. Nothing was uploaded.", FontAwesomeIcon.CheckCircle);
            }, Screen.SummonDiagnostics);
    }

    private byte[] DecodePredictiveSummon(byte[] bytes, byte[] skeleton, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rig = PapInspector.ReadSummonRig(skeleton);
        var info = PapInspector.InspectDiagnostic(bytes, 12_000_000, allowPredictivePadding: true);
        var frames = PapInspector.PredictiveSummonFrameCount(bytes, info, rig.Names.Length);
        LalaTrainer.Runtime.PapSampling.SampledMotion sampled;
        try { sampled = SamplePersistentRig(bytes, info, skeleton, frames, rig, token, showProgress: true); }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        { PapInspector.MarkSummonFailureStage(ex, "NativePredictiveSampling"); throw; }
        finally { Volatile.Write(ref samplingProgress, ""); Volatile.Write(ref samplingFraction, -1); }
        try { return PapInspector.WriteSampledSummonPap(bytes, info, sampled.Bones, sampled.Poses, rig, frames, token); }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        { PapInspector.MarkSummonFailureStage(ex, "DecodedPapRebuild"); throw; }
    }
}
