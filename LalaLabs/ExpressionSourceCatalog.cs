using LalaTrainer.Core;

namespace LalaLabs;

internal sealed record ExpressionApplicationChoice(VanillaExpression Expression,string Details,string SearchText)
{
    internal string FavouriteKey=>Expression.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal bool Matches(string[] words)=>words.All(word=>SearchText.Contains(word.TrimStart('/'),StringComparison.OrdinalIgnoreCase));
    internal static ExpressionApplicationChoice[] Build(IEnumerable<VanillaExpression> choices)
    {
        var entries=choices.ToArray();var nativeNames=entries.Where(e=>e.Custom is null).ToDictionary(e=>e.Stem,e=>e.Name,StringComparer.Ordinal);
        string Part(string? key)=>key is null?"Neutral":AuthoredEyePose.Find(key)?.Name??AuthoredMouthPose.Find(key)?.Name
            ??EmoteExpressionSource.Find(key)?.Name??nativeNames.GetValueOrDefault(key)??key;
        return entries.Select(entry=>
        {
            var eyes=entry.Custom?.Eyes;var mouth=entry.Custom?.Mouth;
            var details=entry.Custom is null?"Default facial expression":$"Eyes & brows: {Part(eyes)}\nMouth & cheeks: {Part(mouth)}";
            var eyeKey=entry.Custom is null?entry.Stem:eyes;var mouthKey=entry.Custom is null?entry.Stem:mouth;
            var tags=ExpressionSourceCatalog.TagsFor(eyeKey,"eyes").Concat(ExpressionSourceCatalog.TagsFor(mouthKey,"mouth"));
            var aliases=ExpressionSearchAliases.For(eyeKey??"","eyes")+" "+ExpressionSearchAliases.For(mouthKey??"","mouth");
            return new ExpressionApplicationChoice(entry,details,$"{entry.Name} {details} {string.Join(' ',tags)} {aliases}");
        }).ToArray();
    }
}

internal static class ExpressionSourceCatalog
{
    internal static readonly string[] MoodTags=["Happy","Sad","Angry","Surprised","Worried","Thoughtful","Playful","Tired","Neutral"];
    internal static string[] AvailableTags(string kind)=>MoodTags.Concat(kind=="eyes"
        ?new[]{"Open eyes","Closed eyes","Squint","Wink","Looking left","Looking right","Looking up","Looking down","Rolled eyes","Crossed eyes","Raised brows","Dazed","Suspicious","Custom"}
        :new[]{"Open mouth","Closed mouth","Smile","Frown","Pout","Tongue out","Blep","Yelling","Growling","Custom"}).ToArray();
    // Deliberately conservative: uncertain shapes stay untagged until checked in-game.
    private static readonly Dictionary<string,(string Eyes,string Mouth)> Tags=new(StringComparer.Ordinal)
    {
        ["base"]=("Neutral","Neutral"),["smile"]=("Happy","Happy|Smile"),["smile_st"]=("Happy","Happy|Smile"),
        ["bossy"]=("Playful","Playful|Smile"),["comeon"]=("Playful","Playful"),["bow"]=("Closed eyes","Neutral"),
        ["cry"]=("Sad","Sad|Frown"),["fear"]=("Worried","Worried"),["freeze"]=("Surprised","Surprised"),
        ["ouch_st"]=("Squint","Open mouth"),["spewing"]=("Angry","Angry|Frown"),["what"]=("Surprised","Surprised"),
        ["worry"]=("Worried","Worried"),["grin"]=("Happy","Happy|Smile"),["meditate"]=("Thoughtful","Thoughtful"),
        ["doubtful"]=("Worried","Worried"),["wrysmile_cl"]=("Playful","Playful|Smile"),
        ["wink"]=("Playful|Wink","Playful|Smile"),["bad"]=("Angry","Angry"),["kiss"]=("Playful","Pout"),
        ["salute"]=("Thoughtful","Neutral"),["f_puzzled"]=("Thoughtful","Thoughtful"),
        ["smile_wk"]=("Happy","Happy|Smile"),["satisfied"]=("Happy","Happy|Smile"),["f_umm"]=("Thoughtful","Thoughtful"),
        ["wink_l"]=("Playful|Wink","Playful|Smile"),["clench"]=("Squint","Closed mouth"),
        ["bizsmile"]=("Happy","Smile"),["happysmile"]=("Happy","Happy|Smile"),
        ["angry_st"]=("Angry","Angry"),["angry"]=("Angry","Angry"),["blush"]=("Happy","Happy|Smile"),
        ["cheer"]=("Happy","Happy"),["complain"]=("Sad","Sad"),["distress"]=("Worried","Worried"),
        ["downcast_op"]=("Sad","Sad"),["downcast"]=("Sad","Neutral"),["empty"]=("Neutral","Neutral"),
        ["flash"]=("Thoughtful","Thoughtful"),["frightened"]=("Worried","Worried"),
        ["frustrated"]=("Angry","Angry"),["ho"]=("Angry|Open eyes","Angry|Open mouth"),
        ["hu"]=("Angry|Open eyes","Angry|Closed mouth|Pout|Frown"),
        ["laugh_cl"]=("Happy","Happy|Smile"),["laugh_st"]=("Happy","Happy|Smile"),["laugh"]=("Happy","Happy|Smile"),
        ["lookback_l"]=("Playful",""),["ouch"]=("Squint","Open mouth"),["pant_cl"]=("Tired","Tired"),
        ["pant"]=("Tired","Tired"),["praise_cl"]=("Happy","Happy"),["praise"]=("Surprised","Happy"),
        ["prettyplease"]=("Sad|Worried|Open eyes","Closed mouth|Happy|Thoughtful|Smile"),
        ["relieved"]=("Happy","Smile"),["shock"]=("Surprised","Surprised"),
        ["sigh"]=("Sad|Tired","Sad|Tired"),["sleep"]=("Tired|Closed eyes","Tired"),["stunned"]=("Surprised","Surprised"),
        ["sulk"]=("Sad","Sad|Pout"),["surprised_cl"]=("Surprised","Surprised"),
        ["surprised_wk"]=("Surprised|Wink","Surprised"),["surprised"]=("Surprised","Surprised|Open mouth"),
        ["think"]=("Thoughtful","Thoughtful"),["toobright_l"]=("Squint","Sad|Worried|Thoughtful|Closed mouth|Frown"),
        ["uh"]=("Surprised","Surprised"),
        ["what2"]=("Surprised","Surprised"),["wicked_grin"]=("Playful","Playful|Smile"),
        ["wrysmile"]=("Playful","Playful|Smile"),["die"]=("Tired","Tired"),
    };
    internal static string[] TagsFor(string? key,string kind)
    {
        if(key is null)return ["Neutral",kind=="eyes"?"Open eyes":"Closed mouth"];
        if(AuthoredMouthPose.Find(key) is {} trial)return kind=="mouth"?trial.Tags.Split('|'):[];
        if(AuthoredEyePose.Find(key) is {} eyes)return kind=="eyes"?eyes.Tags.Split('|'):[];
        var stem=key.StartsWith("emote_",StringComparison.Ordinal)?key[6..]:key;
        return Tags.TryGetValue(stem,out var tags)?(kind=="eyes"?tags.Eyes:tags.Mouth).Split('|',StringSplitOptions.RemoveEmptyEntries):[];
    }
    internal static bool Matches(VanillaExpression? entry,string kind,string search,string? tag=null)
    {
        var tags=TagsFor(entry?.Stem,kind);
        if(tag is not null&&!tags.Contains(tag,StringComparer.OrdinalIgnoreCase))return false;
        var aliases=entry is null?"":ExpressionSearchAliases.For(entry.Stem,kind);
        var text=$"{entry?.Name??"Neutral"} {entry?.Source?.Command} {aliases} {string.Join(' ',tags)}";
        return search.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .All(word=>text.Contains(word.TrimStart('/'),StringComparison.OrdinalIgnoreCase));
    }
    internal static VanillaExpression[] Build(IEnumerable<VanillaExpression> expressions,
        Func<string,byte[]?> read,CancellationToken token,Action<string>? unavailable=null)
    {
        var candidates=expressions.ToDictionary(e=>e.Stem,e=>e,StringComparer.Ordinal);
        var cache=new Dictionary<string,byte[]?>();
        byte[]? Cached(string path)
        {if(!cache.TryGetValue(path,out var value))cache[path]=value=read(path);return value;}
        var result=new List<VanillaExpression>();
        bool Compatible(CustomExpression recipe)
        {
            try
            {
                foreach(var race in new[]{"c1101","c1201"})foreach(var face in new[]{"f0002","f0004"})
                    ExpressionBuilder.Build(recipe,race,face,Cached,token);
                return true;
            }
            catch(Exception ex)when(ex is InvalidDataException or UserNoticeException or InvalidOperationException or ArgumentException)
            {unavailable?.Invoke($"Expression Studio skipped {recipe.Name}: {ex.Message}");return false;}
        }
        foreach(var candidate in candidates.Values)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var recipe=new CustomExpression(0xfffffffeu,candidate.Name.Length<=80?candidate.Name:candidate.Name[..80],candidate.Icon,candidate.Stem,null);
                foreach(var race in new[]{"c1101","c1201"})foreach(var face in new[]{"f0002","f0004"})
                    ExpressionBuilder.Build(recipe,race,face,Cached,token);
                result.Add(candidate);
            }
            catch(Exception ex) when(ex is InvalidDataException or UserNoticeException or InvalidOperationException or ArgumentException)
            { /* Unsupported or animated facial layouts are not offered as static poses. */ }
        }
        var icon=candidates.Values.FirstOrDefault(e=>e.Stem=="ouch_st")?.Icon??candidates.Values.FirstOrDefault()?.Icon??0;
        foreach(var source in EmoteExpressionSource.All)
        {
            token.ThrowIfCancellationRequested();
            // Validate the complete source against each supported face before exposing it.
            var recipe=new CustomExpression(0xfffffffeu,"Emote facial pose",icon,
                source.Eyes?source.Key:null,source.Mouth?source.Key:null);
            if(!Compatible(recipe))continue;
            result.Add(new VanillaExpression(0,source.Name,icon,source.Key,Source:source));
        }
        foreach(var trial in AuthoredMouthPose.All)
        {
            token.ThrowIfCancellationRequested();
            var recipe=new CustomExpression(0xfffffffeu,trial.Name,icon,null,trial.Key);
            if(!Compatible(recipe))continue;
            var iconStem=trial.Tongue>0?"comeon":trial.Primary switch{"surprised"=>"freeze","ho"=>"ouch_st","hu"=>"spewing",_=>trial.Primary};
            var trialIcon=candidates.GetValueOrDefault(iconStem)?.Icon??icon;
            result.Add(new VanillaExpression(0,trial.Name,trialIcon,trial.Key,Authored:trial));
        }
        foreach(var eyes in AuthoredEyePose.All)
        {
            token.ThrowIfCancellationRequested();
            var recipe=new CustomExpression(0xfffffffeu,eyes.Name,icon,eyes.Key,null);
            if(!Compatible(recipe))continue;
            var iconStem=eyes.Primary switch{"surprised"=>"freeze","sleep"=>"bow","think"=>"f_umm","wicked_grin"=>"salute",_=>eyes.Primary};
            result.Add(new VanillaExpression(0,eyes.Name,candidates.GetValueOrDefault(iconStem)?.Icon??icon,eyes.Key,AuthoredEye:eyes));
        }
        return result.OrderBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

// Curated offline shortlist: stable keys are saved in custom-expression recipes.
internal sealed record EmoteExpressionSource(string Key,string Name,string RelativePath,string Motion,
    bool Eyes,bool Mouth,string Command,string Timing)
{
    internal static EmoteExpressionSource? Find(string key)=>All.FirstOrDefault(e=>e.Key==key);
    internal string Tooltip=>$"From {Command}\n{Timing}\nEmote facial pose";
    internal static readonly EmoteExpressionSource[] All=
    [
        new("emote_angry_st","Furious","nonresident/angry_st.pap","cfxf_angry_st",true,true,"/furious","0.58s (clip-local; cue begins 0.33s)"),
        new("emote_blush","Blush · Blushing","nonresident/blush.pap","cfxf_blush",true,true,"/blush","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_cheer","Cheer · Cheering","nonresident/cheer.pap","cfxf_cheer",true,true,"/cheer","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_complain","Disappointed · Complaining","nonresident/complain.pap","cfxf_complain",true,true,"/disappointed","4.25s (clip-local; cue begins 4.00s)"),
        new("emote_distress","Manderville Mambo · Distressed","nonresident/distress.pap","cfxf_distress",true,true,"/mandervillemambo","11.95s (loop-local; cue begins 11.70s)"),
        new("emote_downcast_op","Gridanian Sip · Downcast open","nonresident/downcast_op.pap","cfxf_downcast_op",true,true,"/gridaniansip","6.58s (clip-local; cue begins 6.33s)"),
        new("emote_downcast","Fry Egg · Downcast","nonresident/downcast.pap","cfxf_downcast",true,false,"/fryegg","15.08s (clip-local; cue begins 14.83s)"),
        new("emote_empty","Visage Capture · Vacant","nonresident/empty.pap","cfxf_empty",false,true,"/visage","9.58s (clip-local; cue begins 9.33s)"),
        new("emote_flash","Doubt · Doubtful","nonresident/flash.pap","cfxf_flash",true,true,"/doubt","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_frightened","Panic · Frightened","nonresident/frightened.pap","cfxf_frightened",true,true,"/panic","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_frustrated","Stomp · Frustrated","nonresident/frustrated.pap","cfxf_frustrated",true,true,"/stomp","3.32s (clip-local; cue begins 3.07s)"),
        new("emote_ho","Sundrop Dance · Ho","nonresident/ho.pap","cfxf_ho",true,true,"/sundance","0.25s (loop-local; cue begins 0.00s)"),
        new("emote_hu","Power Up · Hu","nonresident/hu.pap","cfxf_hu",true,true,"/powerup","4.08s (clip-local; cue begins 3.83s)"),
        new("emote_laugh_cl","Manderville Mambo · Laugh closed","nonresident/laugh_cl.pap","cfxf_laugh_cl",false,true,"/mandervillemambo","16.78s (loop-local; cue begins 16.53s)"),
        new("emote_laugh_st","Chuckle · Laugh start","nonresident/laugh_st.pap","cfxf_laugh_st",true,true,"/chuckle","0.58s (clip-local; cue begins 0.33s)"),
        new("emote_laugh","Joy · Laugh","nonresident/laugh.pap","cfxf_laugh",true,false,"/joy","0.58s (clip-local; cue begins 0.33s)"),
        new("emote_lookback_l","Look Back · Looking back","nonresident/lookback_l.pap","cfxf_lookback_l",true,false,"/lookback","0.25s (loop-local; cue begins 0.00s)"),
        new("emote_ouch","Fume · Pained","nonresident/ouch.pap","cfxf_ouch",true,true,"/fume","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_pant_cl","Headache · Breathless closed","nonresident/pant_cl.pap","cfxf_pant_cl",false,true,"/headache","6.92s (clip-local; cue begins 6.67s)"),
        new("emote_pant","Deny · Breathless","nonresident/pant.pap","cfxf_pant",true,true,"/deny","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_praise_cl","Eat Pizza · Delighted closed","nonresident/praise_cl.pap","cfxf_praise_cl",false,true,"/eatpizza","4.18s (clip-local; cue begins 3.93s)"),
        new("emote_praise","Surprised · Delighted","nonresident/praise.pap","cfxf_praise",true,true,"/surprised","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_prettyplease","Pretty Please · Pleading","nonresident/prettyplease.pap","cfxf_prettyplease",true,true,"/prettyplease","0.52s (clip-local; cue begins 0.27s)"),
        new("emote_relieved","Comfort · Relieved","nonresident/relieved.pap","cfxf_relieved",true,true,"/comfort","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_shock","Clutch Head · Shocked","nonresident/shock.pap","cfxf_shock",true,true,"/clutchhead","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_sigh","Upset · Sigh","nonresident/sigh.pap","cfxf_sigh",true,true,"/upset","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_sleep","Doze · Sleepy","nonresident/sleep.pap","cfxf_sleep",true,true,"/doze","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_stunned","Examine Self · Stunned","nonresident/stunned.pap","cfxf_stunned",true,true,"/examineself","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_sulk","Sulk · Sulking","nonresident/sulk.pap","cfxf_sulk",true,true,"/sulk","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_surprised_cl","Pantomime · Surprised closed","nonresident/surprised_cl.pap","cfxf_surprised_cl",true,true,"/pantomime","21.08s (clip-local; cue begins 20.83s)"),
        new("emote_surprised_wk","Victory Reveal · Surprised wink","nonresident/surprised_wk.pap","cfxf_surprised_wk",true,true,"/victoryreveal","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_surprised","Doze · Surprised","nonresident/surprised.pap","cfxf_surprised",true,true,"/doze","8.75s (clip-local; cue begins 8.50s)"),
        new("emote_think","Think · Thoughtful","nonresident/think.pap","cfxf_think",true,true,"/think","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_toobright_l","Blown Away · Dazzled","nonresident/toobright_l.pap","cfxf_toobright_l",true,true,"/blownaway","7.25s (clip-local; cue begins 7.00s)"),
        new("emote_uh","Doze · Puzzled","nonresident/uh.pap","cfxf_uh",true,true,"/doze","9.52s (clip-local; cue begins 9.27s)"),
        new("emote_what2","Pantomime · Confused","nonresident/what2.pap","cfxf_what2",true,true,"/pantomime","22.92s (clip-local; cue begins 22.67s)"),
        new("emote_wicked_grin","Breaking · Wicked grin","nonresident/wicked_grin.pap","cfxf_wicked_grin",true,true,"/breakdance","0.25s (clip-local; cue begins 0.00s)"),
        new("emote_wrysmile","Charmed · Wry smile","nonresident/wrysmile.pap","cfxf_wrysmile",true,true,"/charmed","0.25s (loop-local; cue begins 0.00s)"),
        new("emote_angry","Angry","resident/face.pap","cfxf_angry",true,true,"/angry","0.42s (clip-local; cue begins 0.17s)"),
        new("emote_die","Stagger · Dazed","resident/face.pap","cfxf_die",true,true,"/stagger","0.25s (clip-local; cue begins 0.00s)"),
    ];
}

internal static class ExpressionSearchAliases
{
    internal static string For(string key,string kind)=>Aliases.GetValueOrDefault(kind+":"+key)??"";
    private static readonly Dictionary<string,string> Aliases=new(StringComparer.Ordinal)
    {
        ["eyes:emote_pant"]="/deny Deny /headache Headache /shiver Shiver /stomp Stomp",
        ["eyes:emote_laugh_st"]="/blowkiss Blow Kiss /chuckle Chuckle /dote Dote /flowershower Flower Shower /happy Happy /jumpforjoy1 Jump for Joy 1 /jumpforjoy2 Jump for Joy 2 /jumpforjoy4 Jump for Joy 4 /laugh Laugh /mandervillemambo Manderville Mambo /pose Pose /runwaywalk Runway Walk /victoryreveal Victory Reveal /wringhands Wring Hands",
        ["eyes:emote_distress"]="/mandervillemambo Manderville Mambo",
        ["eyes:emote_sigh"]="/blownaway Blown Away /clutchhead Clutch Head /disappointed Disappointed /ultima Ultima /upset Upset /winded Winded",
        ["eyes:emote_ouch"]="/fume Fume /headache Headache /stomp Stomp",
        ["eyes:emote_toobright_l"]="/blownaway Blown Away",
        ["eyes:emote_think"]="/consider Consider /facepalm Facepalm /think Think",
        ["eyes:emote_frustrated"]="/stomp Stomp",
        ["eyes:emote_angry_st"]="/frighten Frighten /furious Furious /megaflare Megaflare /powerup Power Up /ultima Ultima",
        ["eyes:emote_uh"]="/doze Doze /huh Huh",
        ["eyes:emote_laugh"]="/airquotes Air Quotes /battlestance Battle Stance /blowkiss Blow Kiss /cackle Cackle /cheerjumpgreen Cheer Jump: Green /cheerjumpindigo Cheer Jump: Indigo /cheerjumpred Cheer Jump: Red /chuckle Chuckle /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /dote Dote /flamedance Flame Dance /golddance Gold Dance /happy Happy /haurchefant Haurchefant /humbletriumph Humble Triumph /joy Joy /lalihop Lali Hop /laugh Laugh /lophop Lop Hop /magictrick Magic Trick /mandervillemambo Manderville Mambo /mogdance Moogle Dance /moonlift Moonlift Dance /reference Reference /toast Toast /twirl Twirl /victorypose Victory",
        ["eyes:emote_complain"]="/disappointed Disappointed /facepalm Facepalm /mandervillemambo Manderville Mambo /sweat Sweat",
        ["eyes:emote_wicked_grin"]="/breakdance Breaking",
        ["eyes:emote_downcast_op"]="/drinkgreentea Drink Green Tea /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /savortea Savor Tea /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip",
        ["eyes:emote_wrysmile"]="/charmed Charmed",
        ["eyes:emote_die"]="/blownaway Blown Away /clutchhead Clutch Head /dazed Dazed /facepalm Facepalm /overreact Overreact /playdead Play Dead /stagger Stagger /sweat Sweat",
        ["eyes:emote_sulk"]="/sulk Sulk",
        ["eyes:emote_relieved"]="/comfort Comfort /soothe Soothe",
        ["eyes:emote_blush"]="/blush Blush",
        ["eyes:emote_praise"]="/congratulate Congratulate /delighted Delighted /eatchicken Eat Chicken /eatpizza Eat Pizza /eureka Eureka /jumpforjoy5 Jump for Joy 5 /lookback Look Back /mandervilledance Manderville Dance /mandervillemambo Manderville Mambo /mogdance Moogle Dance /photograph Photograph /runwaywalk Runway Walk /showleft Show Left /showright Show Right /surprised Surprised /toast Toast /twirl Twirl",
        ["eyes:emote_shock"]="/blownaway Blown Away /clutchhead Clutch Head",
        ["eyes:emote_sleep"]="/doze Doze /toast Toast",
        ["eyes:emote_surprised"]="/doze Doze /overreact Overreact /pantomime Pantomime",
        ["eyes:emote_cheer"]="/allsaintscharm All Saints' Charm /beesknees Bee's Knees /breakdance Breaking /cheer Cheer /fryegg Fry Egg /gratuity Gratuity /highfive High Five /jumpforjoy3 Jump for Joy 3 /lalihop Lali Hop /pantomime Pantomime /uchiwasshoi Uchiwasshoi /visage Visage Capture",
        ["eyes:emote_surprised_cl"]="/pantomime Pantomime",
        ["eyes:emote_hu"]="/box Box /breakdance Breaking /mandervillemambo Manderville Mambo /powerup Power Up",
        ["eyes:emote_angry"]="/adventoflight Advent of Light /angry Angry /battlestance Battle Stance /breakdance Breaking /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /fistpump Fist Pump /hurray Huzzah /iceheart Diamond Dust /magitype Magitype /rangerpose1l Red Ranger Pose B /rangerpose1r Red Ranger Pose A /rangerpose2l Black Ranger Pose B /rangerpose2r Black Ranger Pose A /rangerpose3l Yellow Ranger Pose B /rangerpose3r Yellow Ranger Pose A /sundance Sundrop Dance /sundering Sundering /victorypose Victory /zantetsuken Zantetsuken",
        ["eyes:emote_what2"]="/pantomime Pantomime",
        ["eyes:emote_ho"]="/lalihop Lali Hop /mandervillemambo Manderville Mambo /sundance Sundrop Dance",
        ["eyes:emote_lookback_l"]="/lookback Look Back",
        ["eyes:emote_prettyplease"]="/prettyplease Pretty Please",
        ["eyes:emote_frightened"]="/aback Aback /blownaway Blown Away /panic Panic /tremble Tremble",
        ["eyes:emote_surprised_wk"]="/victoryreveal Victory Reveal",
        ["eyes:emote_stunned"]="/examineself Examine Self /navigate Navigate /visage Visage Capture",
        ["eyes:emote_downcast"]="/fryegg Fry Egg",
        ["eyes:emote_flash"]="/breathcontrol Breath Control /doubt Doubt /easternstretch Eastern Stretch /iceheart Diamond Dust /pantomime Pantomime",
        ["eyes:base"]="/battlestance Battle Stance /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /victorypose Victory",
        ["eyes:smile"]="/airquotes Air Quotes /balldance Ball Dance /battlestance Battle Stance /blowkiss Blow Kiss /bombdance Bomb Dance /cheerwavepink Cheer Wave: Pink /cheerwaveviolet Cheer Wave: Violet /cheerwaveyellow Cheer Wave: Yellow /clap Clap /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /dote Dote /earwiggle Ear Wiggle /easterndance Eastern Dance /eatchicken Eat Chicken /eureka Eureka /golddance Gold Dance /goodbye Goodbye /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /handover Hand Over /happy Happy /harvestdance Harvest Dance /haurchefant Haurchefant /hug Hug /hum Hum /jumpforjoy1 Jump for Joy 1 /jumpforjoy2 Jump for Joy 2 /jumpforjoy4 Jump for Joy 4 /littleladiesdance Little Ladies' Dance /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /mogdance Moogle Dance /moonlift Moonlift Dance /photograph Photograph /pose Pose /songbird Songbird /spectacles Spectacles /stepdance Step Dance /stroke Pet /thavdance Thavnairian Dance /toast Toast /twirl Twirl /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip /victorypose Victory /wave Wave /yes Yes /yoldance Yol Dance",
        ["eyes:smile_st"]="/haurchefant Haurchefant /tomescroll Tomescroll",
        ["eyes:bossy"]="/adventoflight Advent of Light /battlestance Battle Stance /beesknees Bee's Knees /breakdance Breaking /breathcontrol Breath Control /cheer Cheer /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /easternstretch Eastern Stretch /fistbump Fist Bump /fryegg Fry Egg /gratuity Gratuity /haurchefant Haurchefant /highfive High Five /humbletriumph Humble Triumph /jumpforjoy3 Jump for Joy 3 /limberup Limber Up /magictrick Magic Trick /me Me /paintblack Paint It Black /paintblue Paint It Blue /paintred Paint It Red /paintyellow Paint It Yellow /pantomime Pantomime /spirit Spirit /squats Squats /victorypose Victory",
        ["eyes:comeon"]="/beckon Beckon /limberup Limber Up /malevolence Malevolence /mandervillemambo Manderville Mambo",
        ["eyes:bow"]="/battlestance Battle Stance /blowkiss Blow Kiss /bow Bow /breakdance Breaking /cackle Cackle /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /drinkgreentea Drink Green Tea /easternbow Eastern Bow /embrace Embrace /flamedance Flame Dance /fryegg Fry Egg /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /iceheart Diamond Dust /littleladiesdance Little Ladies' Dance /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /magictrick Magic Trick /megaflare Megaflare /mogdance Moogle Dance /paintblack Paint It Black /paintblue Paint It Blue /paintred Paint It Red /paintyellow Paint It Yellow /pray Pray /prettyplease Pretty Please /runwaywalk Runway Walk /salute Salute /savortea Savor Tea /stretch Stretch /sundering Sundering /thavdance Thavnairian Dance /twirl Twirl /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip /victorypose Victory /waterfloat Water Float",
        ["eyes:cry"]="/blownaway Blown Away /cry Cry /shiver Shiver",
        ["eyes:fear"]="/doze Doze /shocked Shocked",
        ["eyes:freeze"]="/doze Doze /victoryreveal Victory Reveal",
        ["eyes:ouch_st"]="/blownaway Blown Away /clutchhead Clutch Head /pantomime Pantomime /playdead Play Dead /stomp Stomp",
        ["eyes:spewing"]="/angry Angry /flex Flex /hildibrand Most Gentlemanly /pantomime Pantomime",
        ["eyes:what"]="/shrug Shrug",
        ["eyes:worry"]="/no No /slump Slump /stagger Stagger",
        ["eyes:grin"]="/breakdance Breaking /cheer Cheer /cheeronblue Cheer On: Blue /cheeronbright Cheer On: Bright /cheeronorange Cheer On: Orange /chuckle Chuckle /dance Dance /flex Flex /golddance Gold Dance /happy Happy /haurchefant Haurchefant /hildibrand Most Gentlemanly /humbletriumph Humble Triumph /laugh Laugh /lookback Look Back /lophop Lop Hop /mandervilledance Manderville Dance /mandervillemambo Manderville Mambo /mogdance Moogle Dance /moonlift Moonlift Dance /paintblack Paint It Black /paintblue Paint It Blue /paintred Paint It Red /paintyellow Paint It Yellow /photograph Photograph /poke Poke /pose Pose /rally Rally /runwaywalk Runway Walk /slap Slap /spectacles Spectacles /throw Throw /thumbsup Thumbs Up /toast Toast /twirl Twirl /victorypose Victory /wasshoi Wasshoi /welcome Welcome",
        ["eyes:meditate"]="/adventoflight Advent of Light /battlestance Battle Stance /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /handtoheart Hand to Heart /poseoftheunbound Pose of the Unbound /pray Pray /respect Pay Respects /ritualprayer Ritual Prayer /tea Drink Tea /ultima Ultima /victorypose Victory",
        ["eyes:doubtful"]="/navigate Navigate",
        ["eyes:wrysmile_cl"]="",
        ["eyes:wink"]="/battlestance Battle Stance /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /littleladiesdance Little Ladies' Dance /lophop Lop Hop /loveheart Love Heart /songbird Songbird /victorypose Victory",
        ["eyes:bad"]="/battlestance Battle Stance /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /poseoftheunbound Pose of the Unbound /scheme Scheme /victorypose Victory",
        ["eyes:kiss"]="/dote Dote /toast Toast",
        ["eyes:salute"]="/adventoflight Advent of Light /battlestance Battle Stance /box Box /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /fistpump Fist Pump /frighten Frighten /gcsalute Flame Salute /gcsalute Serpent Salute /gcsalute Storm Salute /guard Guard /hurray Huzzah /iceheart Diamond Dust /magitype Magitype /megaflare Megaflare /navigate Navigate /overreact Overreact /poseoftheunbound Pose of the Unbound /pushups Push-ups /rangerpose1l Red Ranger Pose B /rangerpose1r Red Ranger Pose A /rangerpose2l Black Ranger Pose B /rangerpose2r Black Ranger Pose A /rangerpose3l Yellow Ranger Pose B /rangerpose3r Yellow Ranger Pose A /reprimand Reprimand /sundance Sundrop Dance /sundering Sundering /ultima Ultima /victorypose Victory /zantetsuken Zantetsuken",
        ["eyes:f_puzzled"]="/vexed Vexed",
        ["eyes:smile_wk"]="/allsaintscharm All Saints' Charm /battlestance Battle Stance /carrybook Carry Book /cheerlightblue Cheer Light: Blue /cheerlightgreen Cheer Light: Green /cheerlightyellow Cheer Light: Yellow /cheerrhythmbright Cheer Rhythm: Bright /cheerrhythmred Cheer Rhythm: Red /cheerrhythmviolet Cheer Rhythm: Violet /conduct Conduct /delighted Delighted /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /fryegg Fry Egg /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /jumpforjoy5 Jump for Joy 5 /laliho Lali-ho /lalihop Lali Hop /littleladiesdance Little Ladies' Dance /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /lookback Look Back /navigate Navigate /runwaywalk Runway Walk /shakedrink Shake Drink /tea Drink Tea /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip",
        ["eyes:satisfied"]="/boxstep Box Step /drinkgreentea Drink Green Tea /flamedance Flame Dance /flowershower Flower Shower /getfantasy Get Fantasy /goobbuedo Goobbue Do /heeltoe Heel Toe /littleladiesdance Little Ladies' Dance /lophop Lop Hop /loveheart Love Heart /magictrick Magic Trick /ohokaliy Ohokaliy /photograph Photograph /popotostep Popoto Step /savortea Savor Tea /sidestep Side Step /toast Toast /uchiwasshoi Uchiwasshoi /victorypose Victory /victoryreveal Victory Reveal /visage Visage Capture",
        ["eyes:f_umm"]="",
        ["eyes:wink_l"]="/photograph Photograph /sabotender Senor Sabotender",
        ["eyes:clench"]="/angry Angry /battlestance Battle Stance /breakdance Breaking /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /frighten Frighten /furious Furious /hurray Huzzah /magitype Magitype /moonlift Moonlift Dance /pantomime Pantomime /powerup Power Up /psych Psych /pushups Push-ups /rage Rage /sundance Sundrop Dance /ultima Ultima /victorypose Victory /zantetsuken Zantetsuken",
        ["eyes:bizsmile"]="/flamedance Flame Dance /magictrick Magic Trick /showleft Show Left /showright Show Right /uchiwasshoi Uchiwasshoi /visage Visage Capture",
        ["eyes:happysmile"]="/delighted Delighted /eatpizza Eat Pizza /photograph Photograph /runwaywalk Runway Walk",
        ["mouth:emote_laugh_st"]="/blowkiss Blow Kiss /chuckle Chuckle /dote Dote /flowershower Flower Shower /happy Happy /jumpforjoy1 Jump for Joy 1 /jumpforjoy2 Jump for Joy 2 /jumpforjoy4 Jump for Joy 4 /laugh Laugh /pose Pose /runwaywalk Runway Walk /victoryreveal Victory Reveal",
        ["mouth:emote_praise"]="/airquotes Air Quotes /battlestance Battle Stance /blowkiss Blow Kiss /cackle Cackle /cheerjumpgreen Cheer Jump: Green /cheerjumpindigo Cheer Jump: Indigo /cheerjumpred Cheer Jump: Red /chuckle Chuckle /congratulate Congratulate /delighted Delighted /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /dote Dote /eatchicken Eat Chicken /eureka Eureka /flamedance Flame Dance /golddance Gold Dance /happy Happy /haurchefant Haurchefant /humbletriumph Humble Triumph /joy Joy /jumpforjoy5 Jump for Joy 5 /lalihop Lali Hop /laugh Laugh /lookback Look Back /lophop Lop Hop /magictrick Magic Trick /mandervilledance Manderville Dance /mandervillemambo Manderville Mambo /mogdance Moogle Dance /moonlift Moonlift Dance /photograph Photograph /reference Reference /runwaywalk Runway Walk /showleft Show Left /showright Show Right /surprised Surprised /toast Toast /twirl Twirl /victorypose Victory",
        ["mouth:emote_surprised"]="/doze Doze /overreact Overreact /pantomime Pantomime",
        ["mouth:emote_shock"]="/blownaway Blown Away /clutchhead Clutch Head",
        ["mouth:emote_angry_st"]="/frighten Frighten /furious Furious /megaflare Megaflare /powerup Power Up /ultima Ultima",
        ["mouth:emote_ho"]="/lalihop Lali Hop /mandervillemambo Manderville Mambo /sundance Sundrop Dance",
        ["mouth:emote_cheer"]="/allsaintscharm All Saints' Charm /beesknees Bee's Knees /breakdance Breaking /cheer Cheer /fryegg Fry Egg /gratuity Gratuity /highfive High Five /jumpforjoy3 Jump for Joy 3 /lalihop Lali Hop /pantomime Pantomime /uchiwasshoi Uchiwasshoi /visage Visage Capture",
        ["mouth:emote_angry"]="/adventoflight Advent of Light /angry Angry /battlestance Battle Stance /breakdance Breaking /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /fistpump Fist Pump /hurray Huzzah /iceheart Diamond Dust /magitype Magitype /rangerpose1l Red Ranger Pose B /rangerpose1r Red Ranger Pose A /rangerpose2l Black Ranger Pose B /rangerpose2r Black Ranger Pose A /rangerpose3l Yellow Ranger Pose B /rangerpose3r Yellow Ranger Pose A /sundance Sundrop Dance /sundering Sundering /victorypose Victory /zantetsuken Zantetsuken",
        ["mouth:emote_wrysmile"]="/charmed Charmed",
        ["mouth:emote_pant"]="/deny Deny /headache Headache /shiver Shiver /stomp Stomp",
        ["mouth:emote_uh"]="/doze Doze /huh Huh",
        ["mouth:emote_praise_cl"]="/eatpizza Eat Pizza",
        ["mouth:emote_ouch"]="/fume Fume /headache Headache /stomp Stomp",
        ["mouth:emote_sulk"]="/sulk Sulk",
        ["mouth:emote_surprised_wk"]="/victoryreveal Victory Reveal",
        ["mouth:emote_blush"]="/blush Blush",
        ["mouth:emote_prettyplease"]="/prettyplease Pretty Please",
        ["mouth:emote_complain"]="/disappointed Disappointed /facepalm Facepalm /mandervillemambo Manderville Mambo /sweat Sweat",
        ["mouth:emote_sleep"]="/doze Doze /toast Toast",
        ["mouth:emote_sigh"]="/blownaway Blown Away /clutchhead Clutch Head /disappointed Disappointed /ultima Ultima /upset Upset /winded Winded",
        ["mouth:emote_flash"]="/breathcontrol Breath Control /doubt Doubt /easternstretch Eastern Stretch /iceheart Diamond Dust /pantomime Pantomime",
        ["mouth:emote_wicked_grin"]="/breakdance Breaking",
        ["mouth:emote_laugh_cl"]="/mandervillemambo Manderville Mambo /wringhands Wring Hands",
        ["mouth:emote_distress"]="/mandervillemambo Manderville Mambo",
        ["mouth:emote_stunned"]="/examineself Examine Self /navigate Navigate",
        ["mouth:emote_die"]="/blownaway Blown Away /clutchhead Clutch Head /dazed Dazed /facepalm Facepalm /overreact Overreact /playdead Play Dead /stagger Stagger /sweat Sweat",
        ["mouth:emote_relieved"]="/comfort Comfort /soothe Soothe",
        ["mouth:emote_frustrated"]="/stomp Stomp",
        ["mouth:emote_toobright_l"]="/blownaway Blown Away",
        ["mouth:emote_think"]="/consider Consider /facepalm Facepalm /think Think",
        ["mouth:emote_frightened"]="/aback Aback /blownaway Blown Away /panic Panic /tremble Tremble",
        ["mouth:emote_hu"]="/box Box /breakdance Breaking /mandervillemambo Manderville Mambo /powerup Power Up",
        ["mouth:emote_what2"]="/pantomime Pantomime",
        ["mouth:emote_pant_cl"]="/headache Headache /stomp Stomp",
        ["mouth:emote_surprised_cl"]="/pantomime Pantomime",
        ["mouth:emote_downcast_op"]="/drinkgreentea Drink Green Tea /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /savortea Savor Tea /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip",
        ["mouth:emote_empty"]="/visage Visage Capture",
        ["mouth:base"]="/battlestance Battle Stance /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /victorypose Victory",
        ["mouth:smile"]="/airquotes Air Quotes /balldance Ball Dance /battlestance Battle Stance /blowkiss Blow Kiss /bombdance Bomb Dance /cheerwavepink Cheer Wave: Pink /cheerwaveviolet Cheer Wave: Violet /cheerwaveyellow Cheer Wave: Yellow /clap Clap /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /dote Dote /earwiggle Ear Wiggle /easterndance Eastern Dance /eatchicken Eat Chicken /eureka Eureka /golddance Gold Dance /goodbye Goodbye /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /handover Hand Over /happy Happy /harvestdance Harvest Dance /haurchefant Haurchefant /hug Hug /hum Hum /jumpforjoy1 Jump for Joy 1 /jumpforjoy2 Jump for Joy 2 /jumpforjoy4 Jump for Joy 4 /littleladiesdance Little Ladies' Dance /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /mogdance Moogle Dance /moonlift Moonlift Dance /photograph Photograph /pose Pose /songbird Songbird /spectacles Spectacles /stepdance Step Dance /stroke Pet /thavdance Thavnairian Dance /toast Toast /twirl Twirl /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip /victorypose Victory /wave Wave /yes Yes /yoldance Yol Dance",
        ["mouth:smile_st"]="/haurchefant Haurchefant /tomescroll Tomescroll",
        ["mouth:bossy"]="/adventoflight Advent of Light /battlestance Battle Stance /beesknees Bee's Knees /breakdance Breaking /breathcontrol Breath Control /cheer Cheer /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /easternstretch Eastern Stretch /fistbump Fist Bump /fryegg Fry Egg /gratuity Gratuity /haurchefant Haurchefant /highfive High Five /humbletriumph Humble Triumph /jumpforjoy3 Jump for Joy 3 /limberup Limber Up /magictrick Magic Trick /me Me /paintblack Paint It Black /paintblue Paint It Blue /paintred Paint It Red /paintyellow Paint It Yellow /pantomime Pantomime /spirit Spirit /squats Squats /victorypose Victory",
        ["mouth:comeon"]="/beckon Beckon /limberup Limber Up /malevolence Malevolence /mandervillemambo Manderville Mambo",
        ["mouth:bow"]="/battlestance Battle Stance /blowkiss Blow Kiss /bow Bow /breakdance Breaking /cackle Cackle /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /drinkgreentea Drink Green Tea /easternbow Eastern Bow /embrace Embrace /flamedance Flame Dance /fryegg Fry Egg /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /iceheart Diamond Dust /littleladiesdance Little Ladies' Dance /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /magictrick Magic Trick /megaflare Megaflare /mogdance Moogle Dance /paintblack Paint It Black /paintblue Paint It Blue /paintred Paint It Red /paintyellow Paint It Yellow /pray Pray /prettyplease Pretty Please /runwaywalk Runway Walk /salute Salute /savortea Savor Tea /stretch Stretch /sundering Sundering /thavdance Thavnairian Dance /twirl Twirl /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip /victorypose Victory /waterfloat Water Float",
        ["mouth:cry"]="/blownaway Blown Away /cry Cry /shiver Shiver",
        ["mouth:fear"]="/doze Doze /shocked Shocked",
        ["mouth:freeze"]="/doze Doze /victoryreveal Victory Reveal",
        ["mouth:ouch_st"]="/blownaway Blown Away /clutchhead Clutch Head /pantomime Pantomime /playdead Play Dead /stomp Stomp",
        ["mouth:spewing"]="/angry Angry /flex Flex /hildibrand Most Gentlemanly /pantomime Pantomime",
        ["mouth:what"]="/shrug Shrug",
        ["mouth:worry"]="/no No /slump Slump /stagger Stagger",
        ["mouth:grin"]="/breakdance Breaking /cheer Cheer /cheeronblue Cheer On: Blue /cheeronbright Cheer On: Bright /cheeronorange Cheer On: Orange /chuckle Chuckle /dance Dance /flex Flex /golddance Gold Dance /happy Happy /haurchefant Haurchefant /hildibrand Most Gentlemanly /humbletriumph Humble Triumph /laugh Laugh /lookback Look Back /lophop Lop Hop /mandervilledance Manderville Dance /mandervillemambo Manderville Mambo /mogdance Moogle Dance /moonlift Moonlift Dance /paintblack Paint It Black /paintblue Paint It Blue /paintred Paint It Red /paintyellow Paint It Yellow /photograph Photograph /poke Poke /pose Pose /rally Rally /runwaywalk Runway Walk /slap Slap /spectacles Spectacles /throw Throw /thumbsup Thumbs Up /toast Toast /twirl Twirl /victorypose Victory /wasshoi Wasshoi /welcome Welcome",
        ["mouth:meditate"]="/adventoflight Advent of Light /battlestance Battle Stance /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /handtoheart Hand to Heart /poseoftheunbound Pose of the Unbound /pray Pray /respect Pay Respects /ritualprayer Ritual Prayer /tea Drink Tea /ultima Ultima /victorypose Victory",
        ["mouth:doubtful"]="/navigate Navigate",
        ["mouth:wrysmile_cl"]="",
        ["mouth:wink"]="/battlestance Battle Stance /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /littleladiesdance Little Ladies' Dance /lophop Lop Hop /loveheart Love Heart /songbird Songbird /victorypose Victory",
        ["mouth:bad"]="/battlestance Battle Stance /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /poseoftheunbound Pose of the Unbound /scheme Scheme /victorypose Victory",
        ["mouth:kiss"]="/dote Dote /toast Toast",
        ["mouth:salute"]="/adventoflight Advent of Light /battlestance Battle Stance /box Box /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /fistpump Fist Pump /frighten Frighten /gcsalute Flame Salute /gcsalute Serpent Salute /gcsalute Storm Salute /guard Guard /hurray Huzzah /iceheart Diamond Dust /magitype Magitype /megaflare Megaflare /navigate Navigate /overreact Overreact /poseoftheunbound Pose of the Unbound /pushups Push-ups /rangerpose1l Red Ranger Pose B /rangerpose1r Red Ranger Pose A /rangerpose2l Black Ranger Pose B /rangerpose2r Black Ranger Pose A /rangerpose3l Yellow Ranger Pose B /rangerpose3r Yellow Ranger Pose A /reprimand Reprimand /sundance Sundrop Dance /sundering Sundering /ultima Ultima /victorypose Victory /zantetsuken Zantetsuken",
        ["mouth:f_puzzled"]="/vexed Vexed",
        ["mouth:smile_wk"]="/allsaintscharm All Saints' Charm /battlestance Battle Stance /carrybook Carry Book /cheerlightblue Cheer Light: Blue /cheerlightgreen Cheer Light: Green /cheerlightyellow Cheer Light: Yellow /cheerrhythmbright Cheer Rhythm: Bright /cheerrhythmred Cheer Rhythm: Red /cheerrhythmviolet Cheer Rhythm: Violet /conduct Conduct /delighted Delighted /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /fryegg Fry Egg /gridaniangulp Gridanian Gulp /gridaniansip Gridanian Sip /jumpforjoy5 Jump for Joy 5 /laliho Lali-ho /lalihop Lali Hop /littleladiesdance Little Ladies' Dance /lominsangulp Lominsan Gulp /lominsansip Lominsan Sip /lookback Look Back /navigate Navigate /runwaywalk Runway Walk /shakedrink Shake Drink /tea Drink Tea /uldahngulp Ul'dahn Gulp /uldahnsip Ul'dahn Sip",
        ["mouth:satisfied"]="/boxstep Box Step /drinkgreentea Drink Green Tea /flamedance Flame Dance /flowershower Flower Shower /getfantasy Get Fantasy /goobbuedo Goobbue Do /heeltoe Heel Toe /littleladiesdance Little Ladies' Dance /lophop Lop Hop /loveheart Love Heart /magictrick Magic Trick /ohokaliy Ohokaliy /photograph Photograph /popotostep Popoto Step /savortea Savor Tea /sidestep Side Step /toast Toast /uchiwasshoi Uchiwasshoi /victorypose Victory /victoryreveal Victory Reveal /visage Visage Capture",
        ["mouth:f_umm"]="",
        ["mouth:wink_l"]="/photograph Photograph /sabotender Senor Sabotender",
        ["mouth:clench"]="/angry Angry /battlestance Battle Stance /breakdance Breaking /crimsonlotus Crimson Lotus /divinearm Divine Arm /divinedisk Divine Disk /divinetiara Divine Tiara /frighten Frighten /furious Furious /hurray Huzzah /magitype Magitype /moonlift Moonlift Dance /pantomime Pantomime /powerup Power Up /psych Psych /pushups Push-ups /rage Rage /sundance Sundrop Dance /ultima Ultima /victorypose Victory /zantetsuken Zantetsuken",
        ["mouth:bizsmile"]="/flamedance Flame Dance /magictrick Magic Trick /showleft Show Left /showright Show Right /uchiwasshoi Uchiwasshoi /visage Visage Capture",
        ["mouth:happysmile"]="/delighted Delighted /eatpizza Eat Pizza /photograph Photograph /runwaywalk Runway Walk",
    };
}
