using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LalaTrainer.Core;

namespace LalaLabs;

public sealed partial class Plugin
{
    private static readonly (string Name, Vector4 Color)[] Themes =
    [
        ("Mint", new(.54f, .92f, .79f, 1)),
        ("Glacier", new(.58f, .82f, .98f, 1)),
        ("Lilac", new(.79f, .72f, .98f, 1)),
        ("Rose", new(.96f, .70f, .80f, 1)),
    ];

    private readonly string themePath;
    private readonly string playbackSettingsPath;
    private PlaybackSettings playbackSettings = new();
    private int themeIndex = 1;
    private Vector4 Accent => Themes[themeIndex].Color;
    private bool settingsOpen;
    private bool clearBackupsPromptOpen;
    private Task<Backups.Entry[]>? backupInventory;
    private Backups.Entry[]? backupEntries;
    private Task? settingsWrite;
    private bool clearingBackups;
    private string? backupError;

    private Vector4 ThemeColor(float r, float g, float b, float a = 1)
    {
        if (renderingBotScreenColour is null && r <= g && Math.Max(g, b) < .7f)
            return InterfaceSurface(r, g, b, a);
        // Scale the tint by the original teal saturation so dark surfaces stay subdued.
        var strength = Math.Clamp((g - r) / .38f, 0, 1);
        var rgb = new Vector4(r, g, b, a) + (Accent - Themes[0].Color) * strength;
        return Vector4.Clamp(rgb, Vector4.Zero, Vector4.One);
    }

    private void LoadTheme()
    {
        try
        {
            if (!File.Exists(themePath)) return;
            var name = JsonSerializer.Deserialize<string>(File.ReadAllText(themePath));
            var index = Array.FindIndex(Themes, theme => theme.Name == name);
            if (index >= 0) themeIndex = index;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log.Warning(ex, "LalaLabs could not read the saved colour scheme");
        }
    }

    private void ToggleSettings()
    {
        changelogOpen = false;
        settingsOpen = helpOpen || !settingsOpen;
        helpOpen = false;
        if (settingsOpen) RefreshBackupInventory();
    }

    private void LoadPlaybackSettings()
    {
        try
        {
            if (File.Exists(playbackSettingsPath))
                playbackSettings = JsonSerializer.Deserialize<PlaybackSettings>(File.ReadAllText(playbackSettingsPath)) ?? new();
            playbackSettings.FavouriteBones ??= new(StringComparer.Ordinal);
            playbackSettings.BoneFilterPresets = BoneFilterPreset.Normalize(playbackSettings.BoneFilterPresets);
            playbackSettings.LalafellConversion ??= new();
            playbackSettings.LalafellConversion.Validate();
            if (BoneFilterPreset.AddStarterPresets(playbackSettings.BoneFilterPresets, playbackSettings.StarterBonePresetsInitialized))
            {
                playbackSettings.StarterBonePresetsInitialized = true;
                SavePlaybackSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { log.Warning(ex, "LalaLabs could not read playback settings"); }
    }

    private void SavePlaybackSettings()
    {
        var json = JsonSerializer.Serialize(playbackSettings);
        settingsWrite = RunDisk(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(playbackSettingsPath)!);
            Storage.AtomicText(playbackSettingsPath, json);
            return true;
        }, writes: true);
    }

    private void RefreshBackupInventory()
    {
        if (backups.StorageLocations.Error is { } storageError) { backupEntries = null; backupError = storageError; return; }
        if (backupInventory is not null) return;
        backupEntries = null;
        backupError = null;
        var token = lifetime.Token;
        backupInventory = backgroundWork.Start(() => Task.Run(() => backups.Inventory(token), token));
    }

    private void FinishSettingsWork()
    {
        if (backupInventory is { IsCompleted: true } inventory)
        {
            backupInventory = null;
            try { backupEntries = inventory.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                backupError = "Could not read the mod backups.";
                log.Warning(ex, "LalaLabs could not count mod backups");
            }
        }

        if (settingsWrite is not { IsCompleted: true } write) return;
        settingsWrite = null;
        try
        {
            write.GetAwaiter().GetResult();
            if (backupFolderMove is { } move) Notify(move.GetAwaiter().GetResult(), backups.StorageLocations.Error is null ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.ExclamationTriangle);
            if (clearingBackups) Notify("Animation restore backups cleared.", FontAwesomeIcon.CheckCircle);
        }
        catch (Exception ex)
        {
            Notify(backupFolderMove is not null ? "Backup folder could not be changed: " + ex.GetBaseException().Message : clearingBackups ? "Some backups could not be cleared. Check the updated count."
                : "Could not save settings.", FontAwesomeIcon.ExclamationTriangle);
            if (backupFolderMove is not null) log.Debug(ex, "Backup folder move did not complete");
            else log.Warning(ex, "LalaLabs could not save the settings change");
        }
        finally
        {
            if (backupFolderMove is not null) { backupFolderMove = null; RefreshBackupInventory(); }
            if (clearingBackups)
            {
                if (selected is { } mod && screen == Screen.Review
                    && backupEntries?.Any(entry => entry.Id == ModScanner.Identity(mod.Directory)) == true
                    && !backups.HasBackup(mod))
                {
                    selected = null;
                    plan = null;
                    review = null;
                    planSummary = null;
                    reviewSummary = null;
                    screen = Screen.Welcome;
                    notice = "";
                }
                clearingBackups = false;
                RefreshBackupInventory();
            }
        }
    }

    private void ClearBackups()
    {
        var entries = backupEntries?.Where(entry => !entry.RestorePending).ToArray();
        if (entries is not { Length: > 0 } || settingsWrite is not null) return;
        clearingBackups = true;
        settingsWrite = RunDisk(() =>
        {
            backups.Clear(entries);
            return true;
        }, writes: true);
    }

    private void DrawSettings()
    {
        if (membershipSettingsRequested)
        {
            ImGui.SetScrollY(0);
            membershipSettingsRequested = false;
        }
        var scale = Scale;
        PadPlan(16);
        var headingStart = ImGui.GetCursorScreenPos();
        var backSize = new Vector2(22, 26) * scale;
        ImGui.BeginDisabled(settingsWrite is not null);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        bool back;
        try { back = ImGui.Button("##back-settings", backSize); }
        finally { ImGui.PopStyleColor(); }
        var backHovered = ImGui.IsItemHovered();
        DrawGlyph(FontAwesomeIcon.ChevronLeft, headingStart + backSize / 2,
            backHovered || ImGui.IsItemFocused() ? Accent : BrowserIcon);
        if (backHovered) ShowTooltip("Back");
        ImGui.EndDisabled();
        if (back) { settingsOpen = false; return; }
        using (fonts?.Heading.Push())
        {
            ImGui.SetCursorScreenPos(headingStart + new Vector2(27 * scale, (backSize.Y - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextUnformatted("Settings");
        }
        ImGui.SetCursorScreenPos(headingStart + new Vector2(0, backSize.Y));
        PadPlan(18);
        DrawMembershipSettings();
        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Appearance");
        PadPlan(6);

        var width = (ImGui.GetContentRegionAvail().X - 21 * scale) / Themes.Length;
        for (var index = 0; index < Themes.Length; index++)
        {
            if (index > 0) ImGui.SameLine(0, 7 * scale);
            if (!DrawThemeChoice(index, new Vector2(width, 58 * scale)) || index == themeIndex) continue;
            themeIndex = index;
            var name = Themes[index].Name;
            settingsWrite = RunDisk(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(themePath)!);
                Storage.AtomicText(themePath, JsonSerializer.Serialize(name));
                return true;
            }, writes: true);
        }

        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Startup");
        PadPlan(8);
        var startupStart = ImGui.GetCursorScreenPos();
        var startupWidth = ImGui.GetContentRegionAvail().X;
        var previewSize = new Vector2(110, 76) * scale;
        ImGui.BeginDisabled(settingsWrite is not null);
        try
        {
            var minimised = playbackSettings.StartMinimised;
            if (ImGui.Checkbox("Start minimised", ref minimised))
            {
                playbackSettings.StartMinimised = minimised;
                SavePlaybackSettings();
            }
            var showBot=playbackSettings.ShowMinimisedBot;
            using(fonts?.Small.Push())
            {
                if(ImGui.Checkbox("Show bot when minimised",ref showBot))
                {playbackSettings.ShowMinimisedBot=showBot;SavePlaybackSettings();}
                if(ImGui.IsItemHovered())ShowTooltip("Show the bot beside the minimised controls. When off, show a small flask icon instead.");
            }
        }
        finally { ImGui.EndDisabled(); }
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Max(1, startupWidth - previewSize.X - 12 * scale));
            try { ImGui.TextColored(Muted, "Start at the last saved dock position."); }
            finally { ImGui.PopTextWrapPos(); }
        }
        var startupBottom = Math.Max(ImGui.GetCursorScreenPos().Y, startupStart.Y + previewSize.Y);
        DrawStartupDockPreview(startupStart + new Vector2(startupWidth - previewSize.X, 0), previewSize);
        ImGui.SetCursorScreenPos(new(startupStart.X, startupBottom));
        PadPlan(10);
        ImGui.BeginDisabled(settingsWrite is not null || introductionWrite is not null);
        bool replayIntroduction;
        try { replayIntroduction = DrawReviewButton("Replay introduction", new Vector2(-1, 32 * scale)); }
        finally { ImGui.EndDisabled(); }
        if (replayIntroduction) { StartIntroduction(); return; }
        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
        DrawGenderSettings();
        DrawSafetySettings();
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Playback testing");
        PadPlan(6);
        ImGui.BeginDisabled(settingsWrite is not null || testing is not null);
        try
        {
            var anywhere = playbackSettings.SitDozeAnywhere;
            if (ImGui.Checkbox("Sit / Doze anywhere", ref anywhere))
            {
                playbackSettings.SitDozeAnywhere = anywhere;
                SavePlaybackSettings();
            }
        }
        finally { ImGui.EndDisabled(); }
        using (fonts?.Small.Push())
        {
            ImGui.PushTextWrapPos();
            try { ImGui.TextColored(Muted, "Automatically enter chair-sit and doze poses for tests without furniture. Turn off to trigger these emotes manually."); }
            finally { ImGui.PopTextWrapPos(); }
        }
        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Diagnostics");
        PadPlan(6);
        ImGui.BeginDisabled(settingsWrite is not null || testing is not null || stage is not null || diagnosticGenerating);
        try
        {
            var capture = playbackSettings.EnableDiagnosticsCapture;
            if (ImGui.Checkbox("Enable diagnostics capture", ref capture))
            {
                playbackSettings.EnableDiagnosticsCapture = capture;
                playback.CancelDiagnosticCapture();
                testPlaybackCaptures.Clear();testPlaybackCaptureWork=null;testPlaybackBaseline=null;
                testPlaybackReadyAt=0;testPlaybackLastPoll=0;testPlaybackSchedule=new();
                SavePlaybackSettings();
            }
        }
        finally { ImGui.EndDisabled(); }
        using (fonts?.Small.Push()) ImGui.TextWrapped("Off by default. Enable before reproducing a problem to collect information for support reports. Reports cannot be generated while this is off.");
        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Full mod backups (.pmp)");
        DrawBackupRecovery();
        PadPlan(6);
        ImGui.BeginDisabled(settingsWrite is not null || stage is not null || expressCommand is not null);
        try
        {
            var pmp = playbackSettings.BackupModsAsPmp;
            if (ImGui.Checkbox("Automatically back up full mods", ref pmp))
            {
                playbackSettings.BackupModsAsPmp = pmp;
                SavePlaybackSettings();
            }
        }
        finally { ImGui.EndDisabled(); }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        try
        {
            using var font = fonts?.Small.Push();
            ImGui.TextColored(Muted, "Saves the complete original mod, including all options, as a .pmp before editing. Re-import this file in Penumbra to recover the unaltered mod.\n\nMulti and Express Convert only create these backups for runs of 10 mods or fewer.");
        }
        finally { ImGui.PopTextWrapPos(); }
        PadPlan(6);
        ImGui.BeginDisabled(backupFolderMove is not null || backups.StorageLocations.Error is not null);
        if (DrawReviewButton("Open PMP backup folder", new Vector2(190, 30) * scale)) Run(() =>
        {
            Directory.CreateDirectory(backups.PmpDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(backups.PmpDirectory) { UseShellExecute = true });
        });
        ImGui.EndDisabled();
        DrawBackupFolderSetting(pmp: true);
        PadPlan(20);
        ImGui.Separator();
        PadPlan(14);
        using (fonts?.Action.Push()) ImGui.TextUnformatted("Animation restore backups");
        PadPlan(6);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        try
        {
            using var font = fonts?.Small.Push();
            ImGui.TextColored(Muted, "Individual original files saved automatically so LalaLabs can restore altered animations.\n\nClearing these removes that restore ability. Your full mod (.pmp) backups are kept.");
        }
        finally { ImGui.PopTextWrapPos(); }
        PadPlan(6);
        var count = backupEntries?.Select(entry => entry.Id[..64]).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
        var files = backupEntries?.Sum(entry => entry.FileCount) ?? 0;
        ImGui.TextColored(Muted, clearingBackups ? "Clearing restore backups…" : backupInventory is not null
            ? "Checking restore backups…" : backupError ?? (count == 0 ? "No animation restore backups"
                : $"{files} {(files == 1 ? "file" : "files")} saved across {count} {(count == 1 ? "mod" : "mods")}"));
        if (backupEntries?.Any(entry => entry.RestorePending) == true)
            ImGui.TextColored(Amber, "Pending restores will be kept.");
        PadPlan(8);
        ImGui.BeginDisabled(settingsWrite is not null || backupEntries?.Any(entry => !entry.RestorePending) != true);
        try
        {
            if (DrawReviewButton("Clear restore backups", new Vector2(180, 30) * scale))
                clearBackupsPromptOpen = true;
        }
        finally { ImGui.EndDisabled(); }

        DrawBackupFolderSetting(pmp: false);
        PadPlan(8);
        if(DrawReviewButton("Manage backups",new Vector2(-1,30*Scale)))Run(()=>OpenBackupManager());
        PadPlan(8);
        ImGui.BeginDisabled(settingsWrite is not null);
        try
        {
            if (DrawCenteredLink("Back", FontAwesomeIcon.ChevronLeft)) settingsOpen = false;
        }
        finally { ImGui.EndDisabled(); }
        ImGui.Dummy(new Vector2(0, 8 * scale));
    }

    private void DrawStartupDockPreview(Vector2 position, Vector2 size)
    {
        var scale = Scale;
        var draw = ImGui.GetWindowDrawList();
        var stripe = 24 * scale;
        var showBot=playbackSettings.ShowMinimisedBot;
        if(!showBot)
        {
            var compactSize=new Vector2(60,(quickEmotes.Enabled?76:38))*scale;
            position+=new Vector2(size.X-compactSize.X,(size.Y-compactSize.Y)/2);
            size=compactSize;
        }
        draw.AddRectFilled(position, position + size, Tint(.075f, .122f, .145f), 13 * scale, ImDrawFlags.RoundCornersLeft);
        draw.AddRect(position + new Vector2(.5f), position + size - new Vector2(.5f),
            Tint(.23f, .39f, .39f), 13 * scale, ImDrawFlags.RoundCornersLeft);
        draw.AddLine(position + new Vector2(stripe, 6 * scale), position + new Vector2(stripe, size.Y - 6 * scale), Tint(.19f, .32f, .33f));
        DrawGlyph(FontAwesomeIcon.ChevronLeft, position + new Vector2(stripe / 2, size.Y / (quickEmotes.Enabled?4:2)), Muted);
        if(quickEmotes.Enabled)
        {
            draw.AddLine(position+new Vector2(0,size.Y/2),position+new Vector2(stripe,size.Y/2),Tint(.19f,.32f,.33f));
            DrawGlyph(FontAwesomeIcon.ThLarge,position+new Vector2(stripe/2,size.Y*.75f),Accent);
        }
        var robotStart = position + new Vector2(stripe, 0);
        var robotSize = size - new Vector2(stripe, 0);
        if(!showBot){DrawCompactDockLogo(robotStart,robotSize);return;}
        var appearance = supporterMembership.Latest.Active ? botAppearance : new BotAppearance();
        var (artScale, centerY) = appearance.CompactLayout(robotSize, scale);
        var origin = robotStart + robotSize / 2 - new Vector2(0, centerY * artScale);
        draw.PushClipRect(robotStart, robotStart + robotSize, true);
        try { DrawMascotArt(MascotExpression.ReadyToTest, origin, artScale, false, false, compact: true); }
        finally { draw.PopClipRect(); }
    }

    private bool DrawThemeChoice(int index, Vector2 size)
    {
        var (name, color) = Themes[index];
        var scale = Scale;
        var start = ImGui.GetCursorScreenPos();
        var chosen = index == themeIndex;
        ImGui.BeginDisabled(settingsWrite is not null);
        bool clicked;
        try { clicked = ImGui.InvisibleButton(name + "##theme", size); }
        finally { ImGui.EndDisabled(); }
        var highlighted = ImGui.IsItemHovered() || ImGui.IsItemFocused();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, highlighted ? Tint(.125f, .224f, .212f) : Tint(.078f, .137f, .157f), 7 * scale);
        draw.AddRect(start, start + size, chosen || highlighted ? ImGui.GetColorU32(color) : Tint(.22f, .34f, .37f), 7 * scale);
        var swatch = start + new Vector2(size.X / 2, 19 * scale);
        draw.AddCircleFilled(swatch, 9 * scale, ImGui.GetColorU32(color));
        if (chosen) DrawGlyph(FontAwesomeIcon.Check, swatch, Ink);
        using var font = fonts?.Small.Push();
        var textSize = ImGui.CalcTextSize(name);
        var text = start + new Vector2((size.X - textSize.X) / 2, 35 * scale);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), SnapToPixel(text), ImGui.GetColorU32(chosen ? color : Muted), name);
        return clicked;
    }
}
