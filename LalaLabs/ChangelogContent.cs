using System.Text.Json;

namespace LalaLabs;

internal static class ChangelogContent
{
    internal sealed record Section(string Title, string[] Items);
    internal sealed record Entry(string Id,string Version,DateOnly Date,bool Sample,Section[] Sections);
    // Stable entry IDs keep development rebuilds from repeatedly showing NEW.
    internal static readonly Entry[] Entries =
    [
        new("release-0.3.9.0","0.3.9.0",new(2026,12,11),false,
        [
            new("Added",
            [
                "Tail Rotation: raise or lower your tail’s angle without moving its attachment point.",
                "Save your current Tail Movement settings as defaults using the new save icon.",
                "“Apply to full animation” when replacing expressions, with the option to keep the original expression timing."
            ]),
            new("Improved",
            [
                "Expression Studio previews continue when the plugin window is minimised or hidden."
            ]),
            new("Fixed",
            [
                "A compatibility error that prevented LivePose editing with newer Dalamud versions."
            ])
        ]),
        new("release-0.3.8.0","0.3.8.0",new(2026,12,10),false,
        [
            new("Added",
            [
                "Christmas hats and accessories for your bot.",
                "A festive homepage with falling snow, Christmas lights, settled snow and a candy cane platform.",
                "Create a mod with up to three different animations, each with its own race, gender and supported pose choices."
            ]),
            new("Fixed",
            [
                "Layout and alignment of the race and gender selection popup.",
                "An issue that prevented vanilla Air Quotes from being properly adjusted for Lalafell proportions."
            ])
        ]),
        new("release-0.3.4.0","0.3.4.0",new(2026,12,3),false,
        [
            new("Added",
            [
                "Choose which race and gender to copy an emote from in Create a mod. Expressions remain Lalafell-only.",
                "Choose between default and alternate ground sit, chair sit, sleep and standing poses."
            ]),
            new("Improved",
            [
                "Copied emotes from other races are adjusted for Lalafell proportions before testing.",
                "Facial expressions are excluded from other-race copies, allowing you to add your own using Animation tools."
            ]),
            new("Fixed",
            [
                "Missing required pose files could allow an incomplete mod to be created.",
                "Improved cleanup after animation preparation finishes or is cancelled."
            ])
        ]),
        new("release-0.2.9.0","0.2.9.0",new(2026,12,1),false,
        [
            new("Added",
            [
                "Quick Emotes: save animations from Animation tools and play them from a compact panel beside the minimised controls.",
                "Organise Quick Emotes into categories, drag to reorder entries, and customise columns, icon size and name visibility.",
                "Save playback options for each Quick Emote, including music and other supported mod settings.",
                "Live preview of your Quick Emotes panel.",
                "An option to replace the minimised robot with a small flask icon."
            ]),
            new("Improved",
            [
                "Grouped Expression Studio, Create a mod and Quick Emotes into a compact homepage tools menu."
            ]),
            new("Fixed",
            [
                "Applying expressions to some idle animations incorrectly showing a lip-sync error."
            ])
        ]),
        new("release-0.2.8.0","0.2.8.0",new(2026,12,1),false,
        [
            new("Added",
            [
                "Create a mod from a supported vanilla emote or expression, then customise it using the animation tools. Accessible through the new + button on the homepage.",
                "Manual placement and deletion modes in Create Lip Sync. Add vocal markers directly on the timeline while playback is running or stopped.",
                "More choice when applying expressions to animations with lip sync: replace the lip sync, or keep it and adjust only the eyes and brows where supported."
            ]),
            new("Improved",
            [
                "Expanded lip-sync creation support for dances with separate startup and loop animations.",
                "Expanded LivePose and Bone Filter compatibility with more animations."
            ]),
            new("Fixed",
            [
                "Dragging the plugin window while expression selection panels are open."
            ])
        ]),
        new("release-0.2.7.0","0.2.7.0",new(2026,11,30),false,
        [
            new("Added",
            [
                "Expression Studio: mix eyes and brows with mouth and cheeks, preview on your character, and save expressions to use on animations.",
                "Facial choices from vanilla expressions, selected emotes and new custom poses, with search, tags and favourites.",
                "Choose emote icons or symbol icons for your saved expressions.",
                "An option to also copy the attached lip sync when duplicating an animation."
            ]),
            new("Improved",
            [
                "Redesigned the expression picker with a searchable grid, favourites and access to your saved expressions.",
                "Expanded VFX adjustment support for more mods.",
                "Clearer guidance when a lip sync requires “Continue after speaking in chat” to be disabled."
            ]),
            new("Fixed",
            [
                "Applying expressions to supported lip syncs with chat recovery enabled.",
                "Conflicting animation entries that could prevent expressions being applied to generated lip syncs.",
                "Improved handling of shared male and female lip syncs."
            ])
        ]),
        new("release-0.2.6.0","0.2.6.0",new(2026,11,29),false,
        [
            new("Added",
            [
                "Attach VFX: browse 108 included effects, search, filter and save favourites. Preview effects before keeping them.",
                "Save effects from other mods to your own VFX library for reuse. Included and imported effects are silent, leaving your animation’s music unchanged.",
                "Adjust Audio: change the sound channel, volume and distance fading of supported animation sounds, or mute and restore them."
            ]),
            new("Improved",
            [
                "Redesigned the Animation tools panel with clearer tool buttons, quick actions and easier access to Bone Filter presets.",
                "Continuing lip-sync editing now plays your latest generated preview and remembers your previous generation settings.",
                "Added colour choices for vocal markers in Create Lip Sync.",
                "Expanded conversion and lip-sync creation support for more animation types."
            ]),
            new("Fixed",
            [
                "The plugin now retains its rounded corners when moved to another monitor.",
                "The robot’s water cup no longer appears through other plugin windows."
            ])
        ]),
        new("release-0.2.5.0","0.2.5.0",new(2026,11,28),false,
        [
            new("Added",
            [
                "Create Lip Sync: tap or hold to mark vocals, adjust markers on a timeline, then generate and test mouth movements. Includes mouth-opening, timing-offset and chat-recovery options. Requires Ko-Fi membership.",
                "Tail Movement: add sways, wags and other tail movements, with adjustable strength, speed and Flexible or Whole tail motion. Preview changes before keeping them, or restore the original tail.",
                "Gentle sway, Wag and Slow swish are available to everyone, with additional movements for Ko-Fi members."
            ]),
            new("Improved",
            [
                "Expanded LivePose and Bone Filter support for more animation types.",
                "Reduced processing and memory usage when scanning the Penumbra mod list.",
                "Reduced unnecessary processing when starting animation tests."
            ])
        ]),
        new("release-0.2.3.0","0.2.3.0",new(2026,11,28),false,
        [
            new("Added",
            [
                "A Manage backups panel to view current and previous backups, restore individual animations, and find full mod backups.",
                "The ability to reconnect backups after moving a mod’s folder.",
                "Added support for more animation mod types."
            ]),
            new("Improved",
            [
                "Renaming mods or options no longer resets compatible saved conversions.",
                "Restore available LalaLabs changes while keeping your other mod edits.",
                "Clearer backup dates, animation details and explanations when something cannot be restored.",
                "Faster, smoother browsing of backups."
            ]),
            new("Fixed",
            [
                "More reliable recovery when a restore is interrupted."
            ])
        ]),
        new("release-0.2.2.0","0.2.2.0",new(2026,11,27),false,
        [
            new("Added",
            [
                "A restore button in the mod list, allowing you to restore a mod without opening it."
            ]),
            new("Improved",
            [
                "Blocked animations are now automatically rechecked only after a plugin update, avoiding repeated preparation attempts.",
                "Expanded support for more animation types and lip-sync conversions.",
                "Increased maximum lip-sync mouth opening from 100% to 120% for both Original and Natural styles."
            ]),
            new("Fixed",
            [
                "Fixed a warning that suggested unlinking male and female versions when they were already unlinked."
            ])
        ]),
        new("release-0.2.000","0.2.000",new(2026,11,26),false,
        [
            new("Added",
            [
                "A “What’s new” section to keep you informed about updates.",
                "A compact Animation tools panel for easier access to adjustments.",
                "Mute audio and restore audio options for supported animation sounds and songs.",
                "Linked male and female conversions, allowing compatible conversions and adjustments to apply to both versions.",
                "A Natural lip-sync conversion style for smoother mouth movements.",
                "An optional setting to resume lip sync after speaking in chat.",
                "Bone Filter presets, with options to save, rename, update and delete them.",
                "Quick preset application from the Animation tools panel.",
                "A default “Remove Ears” preset that you can customise or delete.",
                "Separate storage folder settings for animation restore backups and full mod backups. Existing backups move automatically when changing folders."
            ]),
            new("Improved",
            [
                "Refreshed the interface and improved layouts, spacing and readability.",
                "Expanded conversion support for more animation types.",
                "Expanded LivePose support for more animations, including animations with multiple parts.",
                "Added the option to apply LivePose changes to connected startup and loop animations.",
                "Added the option to apply LivePose changes across compatible animations in a single mod.",
                "Added a button to restart the selected animation during LivePose’s Reset Pose step.",
                "Redesigned lip-sync settings into a compact, collapsible panel.",
                "Change multiple lip-sync settings and apply them together in one conversion, with options to discard unapplied changes.",
                "Clearer Bone Filters layout, with more room for the bone list."
            ]),
            new("Fixed",
            [
                "Various layout, alignment and text-clipping issues throughout the plugin.",
                "Improved converted lip-sync playback when using facial expressions."
            ])
        ]),
        new("release-0.1.111","0.1.111",new(2026,11,26),false,
        [
            new("Added",["A setting to turn diagnostics capture on or off. Diagnostics capture is now off by default."]),
            new("Improved",["Diagnostics capture is less demanding, improving performance during animation testing when diagnostics are enabled."])
        ])
    ];
}

internal sealed class ChangelogReadState
{
    private readonly HashSet<string> read;
    private ChangelogReadState(IEnumerable<string> ids) => read = new(ids,StringComparer.Ordinal);
    internal static ChangelogReadState Load(string path)
    {
        try { return new(JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) ?? []); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { return new([]); }
    }
    internal bool IsUnread(string id) => !read.Contains(id);
    internal string? MarkRead(string id) => read.Add(id) ? JsonSerializer.Serialize(read.Order(StringComparer.Ordinal)) : null;
}
