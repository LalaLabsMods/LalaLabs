using LalaTrainer.Core;

namespace LalaLabs;

// Build display/search data only when its inputs change, never once per frame.
internal sealed class BackupManagerPresentation(ModEntry[] installed)
{
    internal sealed record Row(Backups.ManagedBackup Backup,string Label,ModEntry? Installed)
    {
        internal string DateLabel=>Backup.CreatedUtc==DateTime.MinValue?"Backup date unavailable":(Backup.DateEstimated?"Backup file dated ":"Created ")+Backup.CreatedUtc.ToLocalTime().ToString("dd MMM yyyy, HH:mm");
        internal string Status=>Installed is null?"Disconnected backup":Backup.Archived?"Previous backup":"Current backup";
        internal string Summary=>Backup.AnimationCount>0?$"{Backup.AnimationCount} animations":$"{Backup.FileCount} settings files";
    }
    private readonly Dictionary<string,ModEntry> installedPaths=installed
        .GroupBy(m=>Path.GetFullPath(m.Directory),StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
    private Backups.ManagedBackup[]? source;
    private Row[] rows=[];
    private readonly Dictionary<string,Row> byId=new(StringComparer.Ordinal);
    private (string? Directory,bool All,string Search)? filter;
    private Row[] visible=[];
    internal void SetEntries(Backups.ManagedBackup[] entries)
    {
        if(ReferenceEquals(source,entries))return;
        source=entries;filter=null;byId.Clear();
        rows=entries.Select(e=>
        {
            var connected=e.Directory is {} path?installedPaths.GetValueOrDefault(Path.GetFullPath(path)):null;
            var label=e.Name+" · "+e.CreatedUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm")
                +(e.Archived?" · Previous":"")+(connected is null?" · Disconnected":"");
            return new Row(e,label,connected);
        }).ToArray();
        foreach(var row in rows)byId[row.Backup.Id]=row;
    }
    internal Row? Find(string? id)=>id is null?null:byId.GetValueOrDefault(id);
    internal static string FileLabel(BackupMerge.Change change)
    {
        var marker=change.Id.IndexOf("/Files/",StringComparison.Ordinal);
        if(marker<0)return change.Label;
        var path=change.Id[(marker+7)..].Replace("~1","/").Replace("~0","~");
        var face=System.Text.RegularExpressions.Regex.Match(path,@"/c(1101|1201)/animation/f(\d{4})/");
        var file=Path.GetFileName(path.Replace('\\','/'));
        return face.Success?(face.Groups[1].Value=="1101"?"Male":"Female")+" face "+int.Parse(face.Groups[2].Value)+" · "+file:file;
    }
    internal Row[] Visible(ModEntry? mod,bool all,string search)
    {
        var key=(mod?.Directory,all,search);
        if(filter==key)return visible;
        visible=FilterRows(mod,all,search);
        filter=key;return visible;
    }
    private Row[] FilterRows(ModEntry? mod,bool all,string search)
    {
        var identity=mod is null?null:ModScanner.Identity(mod.Directory);
        var directory=mod is null?null:Path.GetFullPath(mod.Directory);
        return rows.Where(row=>all||identity is not null&&(row.Backup.Id.StartsWith(identity,StringComparison.OrdinalIgnoreCase)
            ||row.Backup.Directory is {} path&&Path.GetFullPath(path).Equals(directory,StringComparison.OrdinalIgnoreCase)))
            .Where(row=>!all||row.Backup.Name.Contains(search,StringComparison.CurrentCultureIgnoreCase)).ToArray();
    }
    internal sealed class Recovery(Backups.RecoveryPlan plan)
    {
        internal readonly Backups.RecoveryPlan Plan=plan;
        internal readonly string[] Available=plan.Changes.Where(c=>c.Available).Select(c=>c.Id).ToArray();
        internal readonly int Conflicts=plan.Changes.Count(c=>!c.Available&&!c.Restored);
        internal readonly int Restored=plan.Changes.Count(c=>c.Restored);
        internal readonly bool Moved=plan.Backup.Directory is not {} prior||!Path.GetFullPath(prior).Equals(Path.GetFullPath(plan.Mod.Directory),StringComparison.OrdinalIgnoreCase);
        internal sealed record Group(string Id,string Label,BackupMerge.Change[] Changes,string Heading="Other mod changes",string Context="",string Adjustment="",DateTime? SavedUtc=null)
        {
            internal readonly string[] Available=Changes.Where(c=>c.Available).Select(c=>c.Id).ToArray();
            internal bool Conflict=>Changes.Any(c=>!c.Available&&!c.Restored);
        }
        internal Group[] Groups=[];
        internal Group[] AttentionGroups=[];
        internal readonly Dictionary<string,string> FileLabels=plan.Changes.ToDictionary(c=>c.Id,FileLabel,StringComparer.Ordinal);
        internal void GroupAnimations(Func<AnimationCase,string> name)
        {
            var used=new HashSet<string>(StringComparer.Ordinal);var groups=new List<Group>();
            var byId=Plan.Changes.ToDictionary(c=>c.Id,StringComparer.Ordinal);
            foreach(var a in Plan.Animations??[])
            {
                var changes=a.ChangeIds.Where(id=>byId.ContainsKey(id)&&used.Add(id)).Select(id=>byId[id]).ToArray();
                if(changes.Length==0)continue;
                var option=a.Option.Split(" / ").Last();
                var animationName=name(a.Animation);
                var label=(a.Animation.IsLipSync&&!animationName.StartsWith("Lip sync",StringComparison.OrdinalIgnoreCase)?"Lip sync · ":"")+animationName+" · "+option
                    +(a.Animation.Gender==LalafellGender.Shared?"":" · "+a.Animation.Gender);
                var adjustments=new List<string>();
                if(a.Animation.IsLipSync)
                    adjustments.Add((a.Animation.LipSyncConversionType==2?"Natural":"Original")+" lip sync · "+(a.Animation.LipSyncFullFace?"Full face":"Mouth only"));
                else if(a.Animation.PapTrials?.Any(t=>t.Method.Contains("LivePose",StringComparison.Ordinal))==true)adjustments.Add("LivePose adjustment");
                else adjustments.Add("Converted animation");
                if(a.Animation.BoneFilter is {} filter)adjustments.Add($"Bone filter · {filter.Bones.Count} bones");
                if(a.Animation.MutedAudio is not null)adjustments.Add("Audio muted");
                if(a.Animation.AudioAdjustment is not null)adjustments.Add("Audio adjusted");
                if(a.Animation.AddedVfx is {Active:true} effect)adjustments.Add("VFX · "+effect.Name);
                var context=a.Option+(a.Animation.Gender==LalafellGender.Shared?"":" · "+a.Animation.Gender);
                groups.Add(new(a.Id,label,changes,animationName,context,string.Join(" · ",adjustments),a.SavedUtc));
            }
            foreach(var c in Plan.Changes.Where(c=>!used.Contains(c.Id)))
            {
                var label=c.Label.Split(" / ").Where(p=>p is not ("Groups" or "Options" or "Files" or "DataContainers")).ToArray();
                if(label.Length>0)label[^1]=Path.GetFileNameWithoutExtension(label[^1].Replace('\\','/'));
                var display=string.Join(" · ",label.Skip(1));
                groups.Add(new(c.Id,string.IsNullOrWhiteSpace(display)?"Other mod changes":display,[c],"Other mod changes",display,"Settings change"));
            }
            // Several face variants can appear as identical rows. Present them as
            // one performance/option/gender while retaining every restore key.
            Groups=groups.GroupBy(g=>(g.Label,g.Context,g.Adjustment)).Select(g=>
            {
                var first=g.First();var dates=g.Select(x=>x.SavedUtc).Distinct().ToArray();
                return new Group(first.Id,first.Label,g.SelectMany(x=>x.Changes).ToArray(),first.Heading,first.Context,first.Adjustment,dates.Length==1?dates[0]:null);
            }).ToArray();
            AttentionGroups=Groups.Where(g=>g.Conflict).ToArray();
        }
    }
}
