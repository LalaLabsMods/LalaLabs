using Dalamud.Interface;

namespace LalaLabs;

// Stored in the existing uint icon field. IDs are stable and outside the game-icon range.
internal sealed record ExpressionSymbolIcon(ushort Key,string Name,FontAwesomeIcon Glyph,string Keywords)
{
    private const uint Prefix=0xFFED0000u;
    internal uint Icon=>Prefix|Key;
    internal static bool IsSymbol(uint icon)=>(icon&0xFFFF0000u)==Prefix;
    internal static ExpressionSymbolIcon? Find(uint icon)=>ByIcon.GetValueOrDefault(icon);
    internal bool Matches(string search)=>search.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
        .All(word=>(Name+" "+Keywords).Contains(word,StringComparison.OrdinalIgnoreCase));
    internal static readonly ExpressionSymbolIcon[] All=
    [
        new(1,"Smile",FontAwesomeIcon.Smile,"happy gentle"),
        new(2,"Bright Smile",FontAwesomeIcon.SmileBeam,"happy closed eyes beam"),
        new(3,"Smiling Wink",FontAwesomeIcon.SmileWink,"happy playful"),
        new(4,"Big Grin",FontAwesomeIcon.Grin,"happy teeth"),
        new(5,"Beaming Grin",FontAwesomeIcon.GrinBeam,"happy closed eyes"),
        new(6,"Heart Eyes",FontAwesomeIcon.GrinHearts,"love adore happy"),
        new(7,"Star Eyes",FontAwesomeIcon.GrinStars,"excited amazed happy"),
        new(8,"Squinting Grin",FontAwesomeIcon.GrinSquint,"happy closed eyes"),
        new(9,"Laughing Tears",FontAwesomeIcon.GrinSquintTears,"happy cry"),
        new(10,"Tears of Joy",FontAwesomeIcon.GrinTears,"happy laugh cry"),
        new(11,"Tongue Out",FontAwesomeIcon.GrinTongue,"blep playful"),
        new(12,"Tongue Squint",FontAwesomeIcon.GrinTongueSquint,"blep playful closed eyes"),
        new(13,"Tongue Wink",FontAwesomeIcon.GrinTongueWink,"blep playful"),
        new(14,"Winking Grin",FontAwesomeIcon.GrinWink,"happy playful"),
        new(15,"Laugh",FontAwesomeIcon.Laugh,"happy open mouth"),
        new(16,"Happy Laugh",FontAwesomeIcon.LaughBeam,"happy closed eyes"),
        new(17,"Laughing Squint",FontAwesomeIcon.LaughSquint,"happy closed eyes"),
        new(18,"Laughing Wink",FontAwesomeIcon.LaughWink,"happy playful"),
        new(19,"Neutral",FontAwesomeIcon.Meh,"straight face"),
        new(20,"Blank Stare",FontAwesomeIcon.MehBlank,"neutral empty"),
        new(21,"Rolling Eyes",FontAwesomeIcon.MehRollingEyes,"dazed look up annoyed"),
        new(22,"Frown",FontAwesomeIcon.Frown,"sad unhappy"),
        new(23,"Open Frown",FontAwesomeIcon.FrownOpen,"sad worried open mouth"),
        new(24,"Angry",FontAwesomeIcon.Angry,"furious growl yell"),
        new(25,"Crying",FontAwesomeIcon.SadCry,"sad tears open mouth"),
        new(26,"Teary",FontAwesomeIcon.SadTear,"sad crying"),
        new(27,"Surprised",FontAwesomeIcon.Surprise,"amazed gasp open mouth"),
        new(28,"Blushing",FontAwesomeIcon.Flushed,"embarrassed shy"),
        new(29,"Dazed",FontAwesomeIcon.Dizzy,"dizzy crossed eyes"),
        new(30,"Tired",FontAwesomeIcon.Tired,"sleepy yawn"),
        new(31,"Grimace",FontAwesomeIcon.Grimace,"teeth nervous"),
        new(32,"Kiss",FontAwesomeIcon.Kiss,"love pout"),
        new(33,"Happy Kiss",FontAwesomeIcon.KissBeam,"love pout closed eyes"),
        new(34,"Kissing Wink",FontAwesomeIcon.KissWinkHeart,"love heart pout playful"),
        new(35,"Eye",FontAwesomeIcon.Eye,"look gaze"),
        new(36,"Closed Eye",FontAwesomeIcon.EyeSlash,"sleep wink"),
        new(37,"Heart",FontAwesomeIcon.Heart,"love happy"),
        new(38,"Broken Heart",FontAwesomeIcon.HeartBroken,"sad heartbreak"),
        new(39,"Star",FontAwesomeIcon.Star,"bright sparkle"),
        new(40,"Magic",FontAwesomeIcon.Magic,"sparkle fantasy"),
        new(41,"Lightning",FontAwesomeIcon.Bolt,"excited energy"),
        new(42,"Flame",FontAwesomeIcon.Fire,"angry energy"),
        new(43,"Snowflake",FontAwesomeIcon.Snowflake,"cold calm"),
        new(44,"Cloud",FontAwesomeIcon.Cloud,"dream dreamy"),
        new(45,"Moon",FontAwesomeIcon.Moon,"night sleep"),
        new(46,"Sun",FontAwesomeIcon.Sun,"happy bright"),
        new(47,"Music",FontAwesomeIcon.Music,"sing song"),
        new(48,"Microphone",FontAwesomeIcon.Microphone,"sing song yelling"),
        new(49,"Paw",FontAwesomeIcon.Paw,"animal cute"),
        new(50,"Cat",FontAwesomeIcon.Cat,"animal cute"),
        new(51,"Dragon",FontAwesomeIcon.Dragon,"animal fantasy growl"),
        new(52,"Ghost",FontAwesomeIcon.Ghost,"spooky scared"),
        new(53,"Skull",FontAwesomeIcon.Skull,"spooky dead dazed"),
        new(54,"Crown",FontAwesomeIcon.Crown,"royal proud"),
        new(55,"Theatre Masks",FontAwesomeIcon.TheaterMasks,"drama happy sad"),
        new(56,"Question",FontAwesomeIcon.QuestionCircle,"confused thoughtful"),
        new(57,"Exclamation",FontAwesomeIcon.ExclamationCircle,"surprised alert"),
    ];
    private static readonly Dictionary<uint,ExpressionSymbolIcon> ByIcon=All.ToDictionary(icon=>icon.Icon);
    internal static readonly VanillaExpression[] Choices=All.Select(icon=>new VanillaExpression(0,icon.Name,icon.Icon,"symbol_"+icon.Key)).ToArray();
}
