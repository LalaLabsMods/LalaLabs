using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class QuickEmoteCategory
{
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Name {get;set;}="My Emotes";
}

internal sealed class QuickEmoteLayout
{
    public int Columns {get;set;}=4;
    public int IconSize {get;set;}=1;
    public bool ShowNames {get;set;}=true;
}

internal sealed class QuickEmoteEntry
{
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Category {get;set;}="";
    public string Name {get;set;}="";
    public uint Icon {get;set;}
    public string ModKey {get;set;}="";
    public string ModDirectory {get;set;}="";
    public string ModName {get;set;}="";
    public string OptionLabel {get;set;}="";
    public string Document {get;set;}="";
    public string[] NodePath {get;set;}=[];
    public Dictionary<string,string> Files {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,Dictionary<string,bool>> Settings {get;set;}=new(StringComparer.Ordinal);
    public bool SitDozeAnywhere {get;set;}

    internal static QuickEmoteEntry Capture(ModEntry mod,Review review,ReviewTest test,string name,uint icon,bool linked)
    {
        var animations=linked?test.Versions.Where(ReviewTest.HasPlaybackMapping).ToArray():test.PlaybackAnimations;
        if(animations.Length==0)throw new UserNoticeException("Prepare this animation before adding it to Quick Emotes.");
        var keys=animations.SelectMany(a=>a.TargetKeys).Select(ModScanner.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files=ModScanner.Files(review.Session,test.Option);
        return new(){Name=name,Icon=icon,ModKey=mod.Key,ModDirectory=mod.Directory,ModName=mod.Name,
            OptionLabel=test.Option.Label,Document=Path.GetFileName(review.Session.Documents[test.Option.Document].Path),NodePath=[..test.Option.NodePath],
            Files=keys.ToDictionary(k=>k,k=>files[k]?.GetValue<string>()??throw new UserNoticeException("This animation has no installed file to play."),StringComparer.OrdinalIgnoreCase)};
    }

    internal ReviewTest Resolve(Review review,LalafellGender gender)
    {
        // Prefer the original installed assets across option renames/reordering.
        // Never choose an arbitrary sibling when several options share a route.
        var keys=Files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates=review.Session.Options.Select(o=>(Option:o,Animations:o.Animations.Where(a=>a.TargetKeys.Count>0
            &&a.TargetKeys.All(k=>Files.ContainsKey(ModScanner.Normalize(k)))).ToArray())).Where(x=>x.Animations.Length>0
            &&keys.SetEquals(x.Animations.SelectMany(a=>a.TargetKeys))).ToArray();
        var exact=candidates.Where(x=>Files.All(p=>ModScanner.Files(review.Session,x.Option)[p.Key]?.GetValue<string>() is {} path
            &&path.Replace('\\','/').Equals(p.Value.Replace('\\','/'),StringComparison.OrdinalIgnoreCase))).ToArray();
        var named=candidates.Where(x=>x.Option.Label==OptionLabel
            &&Path.GetFileName(review.Session.Documents[x.Option.Document].Path)==Document&&x.Option.NodePath.SequenceEqual(NodePath)).ToArray();
        var matches=exact.Length==1?exact:named;
        if(matches.Length!=1)throw new UserNoticeException("This Quick Emote's animation or options changed. Open the mod and add the animation again to update the slot.");
        var match=matches[0];var playable=match.Animations.Where(a=>a.Gender==LalafellGender.Shared||a.Gender==gender).ToArray();
        if(playable.Length==0)throw new UserNoticeException("This Quick Emote was saved for the other gender. Add the matching version from Animation tools.");
        if(playable.Any(a=>!ReviewTest.HasPlaybackMapping(a)))throw new UserNoticeException("This Quick Emote is no longer prepared. Open its mod in LalaLabs first.");
        return new(match.Option,playable){Versions=match.Animations};
    }
}

internal sealed class QuickEmoteLibrary
{
    public bool Enabled {get;set;}
    public QuickEmoteLayout Layout {get;set;}=new();
    public string SelectedCategory {get;set;}="";
    public List<QuickEmoteCategory> Categories {get;set;}=[];
    public List<QuickEmoteEntry> Entries {get;set;}=[];
    internal QuickEmoteCategory Current=>Categories.FirstOrDefault(c=>c.Id==SelectedCategory)??Categories[0];
    internal void Normalize()
    {
        Categories??=[];Entries??=[];
        Layout??=new();Layout.Columns=Math.Clamp(Layout.Columns,1,12);Layout.IconSize=Math.Clamp(Layout.IconSize,0,2);
        Categories=Categories.Where(c=>c is not null).DistinctBy(c=>c.Id).ToList();
        if(Categories.Count==0)Categories.Add(new());
        foreach(var c in Categories)
        {if(string.IsNullOrWhiteSpace(c.Id))c.Id=Guid.NewGuid().ToString("N");if(string.IsNullOrWhiteSpace(c.Name))c.Name="My Emotes";}
        Entries=Entries.Where(e=>e is not null).DistinctBy(e=>e.Id).ToList();
        foreach(var e in Entries)
        {
            if(string.IsNullOrWhiteSpace(e.Id))e.Id=Guid.NewGuid().ToString("N");
            if(!Categories.Any(c=>c.Id==e.Category))e.Category=Categories[0].Id;
            e.Files=new(e.Files??[],StringComparer.OrdinalIgnoreCase);e.Settings??=[];e.NodePath??=[];
        }
        SelectedCategory=Current.Id;
    }
    internal void RemoveCategory(string id,string destination)
    {
        if(Categories.Count<=1||id==destination||!Categories.Any(c=>c.Id==destination))throw new UserNoticeException("Choose another category to keep these emotes in.");
        foreach(var entry in Entries.Where(e=>e.Category==id))entry.Category=destination;
        Categories.RemoveAll(c=>c.Id==id);if(SelectedCategory==id)SelectedCategory=destination;
    }
    internal bool MoveEntry(string id,int slot)
    {
        var entries=Entries.Where(e=>e.Category==Current.Id).ToArray();
        var source=Array.FindIndex(entries,e=>e.Id==id);slot=Math.Clamp(slot,0,entries.Length);
        if(source<0||slot==source||slot==source+1)return false;
        var item=entries[source];
        var index=slot==entries.Length?Entries.IndexOf(entries[^1])+1:Entries.IndexOf(entries[slot]);
        var previous=Entries.IndexOf(item);Entries.RemoveAt(previous);
        if(previous<index)index--;
        Entries.Insert(index,item);return true;
    }
    internal static QuickEmoteLibrary Load(string path)
    {
        if(!File.Exists(path)){var empty=new QuickEmoteLibrary();empty.Normalize();return empty;}
        var json=File.ReadAllText(path);var state=JsonSerializer.Deserialize<QuickEmoteLibrary>(json)??new();
        // Preserve the selected category's previous layout when upgrading to one shared layout.
        using var document=JsonDocument.Parse(json);
        if(document.RootElement.ValueKind==JsonValueKind.Object&&!document.RootElement.TryGetProperty("Layout",out _)
            &&document.RootElement.TryGetProperty("Categories",out var categories)&&categories.ValueKind==JsonValueKind.Array)
        {
            JsonElement? legacy=null;
            foreach(var category in categories.EnumerateArray())
            {
                if(category.ValueKind!=JsonValueKind.Object)continue;
                legacy??=category;
                if(category.TryGetProperty("Id",out var id)&&id.ValueKind==JsonValueKind.String&&id.GetString()==state.SelectedCategory)
                {legacy=category;break;}
            }
            if(legacy is {} selected)state.Layout=selected.Deserialize<QuickEmoteLayout>()??new();
        }
        state.Normalize();return state;
    }
    internal string Snapshot()=>JsonSerializer.Serialize(this);
    internal static void Save(string path,string snapshot)=>Storage.AtomicText(path,snapshot);
}

// Cheap playback lifetime tracking: allow legitimate startup/loop changes,
// but release temporary settings once playback ends or another emote replaces it.
internal sealed class QuickEmoteContinuity(ushort initial,IEnumerable<ushort> timelines,double started,bool active)
{
    private readonly HashSet<ushort> allowed=timelines.Append(initial).ToHashSet();
    private bool seenActive=active;
    private double? missingSince;
    internal bool Observe(double now,bool moved,bool isActive,ushort timeline,bool? sameEmote=null)
    {
        if(moved)return false;
        seenActive|=isActive;
        if(now-started<.8)return true;
        // EmoteController's most recent ID can also change for a facial emote.
        // Use identity as positive proof of a new body phase, not as a reason
        // to interrupt an unchanged dance when somebody smiles or speaks.
        if(sameEmote==true&&isActive)allowed.Add(timeline);
        if(allowed.Contains(timeline)&&(!seenActive||isActive))
        {missingSince=null;return true;}
        missingSince??=now;
        return now-missingSince.Value<.3;
    }
}
