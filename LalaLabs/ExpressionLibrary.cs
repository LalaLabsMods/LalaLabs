using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal sealed class ExpressionLibrary
{
    private readonly string path;
    private CustomExpression[] entries=[];
    public IReadOnlyList<CustomExpression> Entries=>entries;
    public string? Error {get;private set;}
    internal ExpressionLibrary(string directory)
    {
        path=Path.Combine(directory,"custom-expressions.json");
        try
        {
            if(!File.Exists(path))return;
            var loaded=JsonSerializer.Deserialize<CustomExpression[]>(File.ReadAllText(path))??throw new InvalidDataException("Empty expression library.");
            foreach(var e in loaded)
            {
                if(e is null)throw new InvalidDataException("An expression library entry is empty.");
                e.Validate();
            }
            if(loaded.Select(e=>e.Id).Distinct().Count()!=loaded.Length)throw new InvalidDataException("Duplicate expression IDs.");
            entries=loaded;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){Error=ex.Message;}
    }
    internal CustomExpression New(string name,uint icon,string? eyes,string? mouth)
    {
        uint id;do{id=0x80000000u|BitConverter.ToUInt32(Guid.NewGuid().ToByteArray());}while(entries.Any(e=>e.Id==id));
        var result=new CustomExpression(id,name.Trim(),icon,eyes,mouth);result.Validate();return result;
    }
    internal void Save(CustomExpression expression)
    {
        expression.Validate();Commit(entries.Where(e=>e.Id!=expression.Id).Append(expression).OrderBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).ToArray());
    }
    internal void Delete(uint id)=>Commit(entries.Where(e=>e.Id!=id).ToArray());
    internal Dictionary<string,HashSet<string>> LoadFavourites()
    {
        try
        {
            var file=Path.Combine(Path.GetDirectoryName(path)!,"expression-favourites.json");
            if(!File.Exists(file))return [];
            var values=JsonSerializer.Deserialize<Dictionary<string,HashSet<string>>>(File.ReadAllText(file))??[];
            return values.Where(p=>(p.Key is "eyes" or "mouth" or "apply" or "vanilla-mod")&&p.Value is not null)
                .ToDictionary(p=>p.Key,p=>p.Value.Where(v=>!string.IsNullOrEmpty(v)&&v.Length<=60).ToHashSet(StringComparer.Ordinal));
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){return [];}
    }
    internal void SaveFavourites(Dictionary<string,HashSet<string>> snapshot)
    {
        var file=Path.Combine(Path.GetDirectoryName(path)!,"expression-favourites.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);Storage.AtomicText(file,JsonSerializer.Serialize(snapshot));
    }
    private void Commit(CustomExpression[] next)
    {
        if(Error is not null)throw new UserNoticeException("The expression library could not be read. Your saved file has been kept unchanged.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+".tmp";
        try{File.WriteAllText(temp,JsonSerializer.Serialize(next,JsonData.Options));File.Move(temp,path,true);entries=next;}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

internal static class ExpressionBuilder
{
    internal static byte[] Build(CustomExpression expression,string race,string face,Func<string,byte[]?> read,CancellationToken token=default,bool nativeIdentity=false)
    {
        expression.Validate();token.ThrowIfCancellationRequested();
        byte[] Get(string path)=>read(path)??throw new UserNoticeException("A required vanilla facial file is unavailable. Choose another expression.");
        var rig=PapInspector.ReadFaceRig(Get($"chara/human/{race}/skeleton/face/{face}/skl_{race}{face}.sklb"));
        var template=Get($"chara/human/{race}/animation/{face}/nonresident/happysmile.pap");
        byte[]? Part(string? stem)
        {
            if(stem is null)return null;
            byte[] Native(string nativeStem)=>PapInspector.ReplaceStandaloneExpression(template,
                read($"chara/human/{race}/animation/{face}/nonresident/{nativeStem}.pap")
                ??Get($"chara/human/{race}/animation/{face}/resident/face.pap"),"cfxf_"+nativeStem,rig,token);
            if(AuthoredMouthPose.Find(stem) is {} trial)
            {
                return PapInspector.AuthorMouthPose(template,Native(trial.Primary),trial.Secondary is {} secondary?Native(secondary):null,rig,trial,token);
            }
            if(AuthoredEyePose.Find(stem) is {} eyes)
                return PapInspector.AuthorEyePose(template,Native(eyes.Primary),eyes.Secondary is {} other?Native(other):null,rig,eyes,token);
            if(stem.StartsWith("trial_",StringComparison.Ordinal))
                throw new UserNoticeException("This saved facial pose is unavailable. Choose another expression.");
            var source=EmoteExpressionSource.Find(stem);
            if(stem.StartsWith("emote_",StringComparison.Ordinal)&&source is null)
                throw new UserNoticeException("This emote facial pose is unavailable. Choose another expression.");
            var bytes=source is null
                ?read($"chara/human/{race}/animation/{face}/nonresident/{stem}.pap")??Get($"chara/human/{race}/animation/{face}/resident/face.pap")
                :Get($"chara/human/{race}/animation/{face}/{source.RelativePath}");
            return PapInspector.ReplaceStandaloneExpression(template,bytes,source?.Motion??"cfxf_"+stem,rig,token);
        }
        return PapInspector.ComposeExpression(template,Part(expression.Eyes),Part(expression.Mouth),rig,
            nativeIdentity?"cfxf_happysmile":"cfxf_"+expression.Library,token);
    }
}
