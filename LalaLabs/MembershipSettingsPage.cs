using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace LalaLabs;

public sealed partial class Plugin
{
    private readonly SupporterMembership supporterMembership;
    private Task? membershipWork;
    private string membershipIdentifier = "";
    private bool membershipEditing;

    private void DrawMembershipSettings()
    {
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Ko-Fi membership");
        PadPlan(6);
        var current = supporterMembership.Latest;
        var busy = membershipWork is { IsCompleted: false };
        if (membershipWork is { IsCompleted: true } completed)
        {
            // Consume cancellation/faults without logging identifiers or credentials.
            try { completed.GetAwaiter().GetResult(); } catch { }
            membershipWork = null;
        }
        var status = busy ? "Checking membership…" : current.Active ? "Membership active"
            : current.Linked ? "Membership expired" : current.Pending ? "Awaiting for verification" : "Not connected";
        ImGui.TextColored(current.Active ? Accent : Muted, status);
        if (current.Pending && ImGui.IsItemHovered()) ShowTooltip("Usually completes within a few minutes but in rare cases may take longer");
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos();
            try
            {
                if (current.CheckedUtc is { } checkedUtc)
                    ImGui.TextColored(Muted, $"Last checked {Math.Max(0, (int)(DateTimeOffset.UtcNow - checkedUtc).TotalMinutes)} minutes ago");
                if (current.Error is { } error) ImGui.TextColored(Amber, error);
            }
            finally { ImGui.PopTextWrapPos(); }
        }
        PadPlan(7);
        ImGui.BeginDisabled(busy);
        try
        {
            if (!current.Linked && (!current.Pending || membershipEditing))
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##membership-identifier", "Full email address or transaction ID", ref membershipIdentifier, 320,
                    ImGuiInputTextFlags.Password);
                using (fonts?.Small.Push())
                {
                    ImGui.PushTextWrapPos();
                    try
                    {
                        MembershipExample("Email", "example@example.com", "The email of your Ko-Fi account");
                        MembershipExample("Transaction ID", "12345678-abcd-4321-abcd-123456789abc",
                            "Your transaction ID is shown in the URL of\nthe Ko-Fi membership transaction view.\nLook for the part after 'txid=' in the url bar.");
                    }
                    finally { ImGui.PopTextWrapPos(); }
                }
                PadPlan(5);
                ImGui.BeginDisabled(string.IsNullOrWhiteSpace(membershipIdentifier));
                try
                {
                    if (DrawReviewButton("Verify Ko-Fi Membership", new Vector2(-1, 32 * Scale)))
                    {
                        var identifier = membershipIdentifier;
                        membershipIdentifier = "";
                        membershipEditing = false;
                        membershipWork = backgroundWork.Start(() => Task.Run(() => supporterMembership.Claim(identifier, lifetime.Token), lifetime.Token));
                    }
                }
                finally { ImGui.EndDisabled(); }
            }
            else
            {
                var width = (ImGui.GetContentRegionAvail().X - 8 * Scale) / 2;
                if (DrawReviewButton("Refresh", new Vector2(width, 30 * Scale)))
                    membershipWork = backgroundWork.Start(() => Task.Run(() => supporterMembership.Refresh(lifetime.Token), lifetime.Token));
                ImGui.SameLine(0, 8 * Scale);
                if (DrawReviewButton(current.Pending ? "Edit entry" : "Release link", new Vector2(width, 30 * Scale)))
                {
                    if (current.Pending) membershipEditing = true;
                    else membershipWork = backgroundWork.Start(() => Task.Run(() => supporterMembership.Release(lifetime.Token), lifetime.Token));
                }
                if (!current.Pending && ImGui.IsItemHovered()) ShowTooltip("Release this installation's membership link so you can verify it on another installation.");
            }
        }
        finally { ImGui.EndDisabled(); }
    }

    private void MembershipExample(string label,string example,string tooltip)
    {
        ImGui.TextColored(Muted,label+":");
        ImGui.SameLine(0,4*Scale);
        var top=ImGui.GetCursorScreenPos();
        var size=new Vector2(13*Scale,ImGui.GetTextLineHeight());
        ImGui.InvisibleButton("##membership-info-"+label,size);
        var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        DrawGlyph(FontAwesomeIcon.InfoCircle,top+size/2,hovered?Accent:Muted);
        if(hovered) ShowTooltip(tooltip);
        ImGui.SameLine(0,4*Scale);
        ImGui.TextColored(Muted,example);
    }
}
