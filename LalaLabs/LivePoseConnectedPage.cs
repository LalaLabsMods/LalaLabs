using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static ReviewTest? ConnectedLivePoseTest(LivePoseEdit edit, Review current)
    {
        if (edit.ApplyAllAnimations || !edit.ApplyConnected) return null;
        if (edit.ConnectionIndex < 0 || edit.ConnectionIndex >= edit.Connections.Length)
            throw new LalaTrainer.Core.UserNoticeException("Choose a connected startup or loop before previewing.");
        return LivePoseConnections.Resolve(current, edit.Test(current), edit.Connections[edit.ConnectionIndex]);
    }

    private void DrawLivePoseConnections(LivePoseEdit edit, Vector2 position, float width)
    {
        ImGui.SetCursorScreenPos(position);
        using var font = fonts?.Small.Push();
        ImGui.BeginDisabled(edit.Preview || edit.Capturing || edit.OffsetsCleared || testing is not null || stage is not null);
        try
        {
            if(edit.Connections.Length>0)
            {
                ImGui.BeginDisabled(edit.ApplyAllAnimations);
                try
                {
                    if(ImGui.Checkbox("Apply to connected startup and loop", ref edit.ApplyConnected)&&edit.ApplyConnected)edit.ApplyAllAnimations=false;
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ShowTooltip("Apply your changes to both the opening movement and its repeating animation.");
                }
                finally{ImGui.EndDisabled();}
            }
            ImGui.BeginDisabled(edit.ApplyConnected || modBatch is not null);
            try
            {
                if(ImGui.Checkbox("Apply to all compatible animations in this mod",ref edit.ApplyAllAnimations)&&edit.ApplyAllAnimations)edit.ApplyConnected=false;
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ShowTooltip(modBatch is not null ? "Open this mod on its own to apply LivePose changes across the whole mod."
                        : "Apply your changes wherever possible across this mod. Faces, lip sync and walking/running are excluded.");
            }
            finally{ImGui.EndDisabled();}
            if (edit.ApplyConnected)
            {
                ImGui.SetNextItemWidth(width);
                var label = edit.ConnectionIndex >= 0 ? edit.Connections[edit.ConnectionIndex].Label : "Choose connected startup or loop";
                if (edit.ConnectionMatched)
                {
                    ImGui.TextColored(Muted, FitSingleLine(label,width));
                }
                else if (ImGui.BeginCombo("##livepose-connected-choice", label))
                {
                    try
                    {
                        for (var i = 0; i < edit.Connections.Length; i++)
                            if (ImGui.Selectable(edit.Connections[i].Label + $"##companion-{i}", i == edit.ConnectionIndex)) edit.ConnectionIndex = i;
                    }
                    finally { ImGui.EndCombo(); }
                }
                if (ImGui.IsItemHovered()) ShowTooltip(label);
            }
        }
        finally { ImGui.EndDisabled(); }
        if(edit.ApplyAllAnimations&&edit.Preview&&edit.ModBakeResult is {} bulk)
        {
            ImGui.TextColored(Accent,FitSingleLine(bulk.Summary,width));
            if(ImGui.IsItemHovered())
                ShowTooltip(string.Join('\n',bulk.Results.Take(80).Select(r=>$"{r.Label}: "
                    +(r.Skipped is {} reason?$"Skipped — {reason}":$"{(r.Partial?"Partial":"Updated")} · {r.Applied}/{r.Requested} captured bones")))
                    +(bulk.Results.Length>80?$"\n… {bulk.Results.Length-80} more animations":""));
        }
    }

}
