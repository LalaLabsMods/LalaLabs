using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface;
using Dalamud.Plugin;
using Dalamud;

namespace LalaLabs;

internal sealed class UiFonts : IDisposable
{
    private readonly IFontAtlas atlas;
    private readonly List<IFontHandle> handles = [];
    private readonly Dictionary<int, IFontHandle> sizedIcons = [];
    private readonly Dictionary<float, IFontHandle> cjkFonts = [];
    private float attemptedScale;

    // Pan-CJK coverage: simplified/traditional Han, kana, Hangul (including
    // decomposed Jamo), regional punctuation and full/half-width forms.
    private static readonly ushort[] CjkRanges =
    [
        0x1100, 0x11FF, 0x2E80, 0x33FF, 0x3400, 0x4DBF, 0x4E00, 0x9FFF,
        0xA960, 0xA97F, 0xAC00, 0xD7FF, 0xF900, 0xFAFF,
        0xFE10, 0xFE1F, 0xFE30, 0xFE6F, 0xFF00, 0xFFEF, 0,
    ];

    public IFontHandle Body { get; }
    public IFontHandle Small { get; }
    public IFontHandle Header { get; }
    public IFontHandle Action { get; }
    public IFontHandle Subtitle { get; }
    public IFontHandle Heading { get; }
    public IFontHandle Wordmark { get; }
    public IFontHandle StudioTitle { get; }
    public IFontHandle StudioFeature { get; }
    public IFontHandle Icon { get; }

    public UiFonts(IDalamudPluginInterface plugin)
    {
        atlas = plugin.UiBuilder.CreateFontAtlas(FontAtlasAutoRebuildMode.Disable, true, "LalaLabs UI");
        try
        {
            var regular = ReadFace("Inter-Regular.ttf");
            var semibold = ReadFace("Inter-SemiBold.ttf");
            var bold = ReadFace("Inter-Bold.ttf");
            foreach (var size in new[] { 12f, 14f, 15f }) cjkFonts.Add(size, RegisterCjk(size));
            Body = Register("Inter Body", regular, 14);
            Small = Register("Inter Small", regular, 12);
            Header = Register("Inter Header", semibold, 15);
            Action = Register("Inter Action", bold, 15);
            Subtitle = Register("Inter Subtitle", semibold, 14);
            Heading = Register("Inter Heading", semibold, 23);
            Wordmark = Register("Inter Wordmark", bold, 42);
            StudioTitle = Register("Inter Studio Title", bold, 24);
            StudioFeature = Register("Inter Studio Feature", bold, 18);
            Icon = atlas.NewDelegateFontHandle(toolkit => toolkit.OnPreBuild(build =>
                build.Font = build.AddFontAwesomeIconFont(FontConfig(14, build.Scale))));
            handles.Add(Icon);
            // Bake the introduction's larger glyphs at their displayed sizes. Enlarging
            // the normal 14px atlas produces soft, visibly pixelated feature icons.
            var introGlyphs = new[] { FontAwesomeIcon.Film, FontAwesomeIcon.Bone, FontAwesomeIcon.Smile,
                FontAwesomeIcon.Microphone, FontAwesomeIcon.Magic, FontAwesomeIcon.ChevronRight,
                FontAwesomeIcon.Snowflake, FontAwesomeIcon.Mars, FontAwesomeIcon.Venus,
                FontAwesomeIcon.Music, FontAwesomeIcon.ThLarge, FontAwesomeIcon.ChevronLeft,
                FontAwesomeIcon.RedoAlt, FontAwesomeIcon.UndoAlt,
                FontAwesomeIcon.Search, FontAwesomeIcon.Folder, FontAwesomeIcon.ArrowRight,
                FontAwesomeIcon.Check, FontAwesomeIcon.Play, FontAwesomeIcon.Pause,
                FontAwesomeIcon.Star, FontAwesomeIcon.Fire, FontAwesomeIcon.Dragon,
                FontAwesomeIcon.CircleNotch, FontAwesomeIcon.Circle, FontAwesomeIcon.Cloud,
                FontAwesomeIcon.Water, FontAwesomeIcon.Paw, FontAwesomeIcon.Eye,
                FontAwesomeIcon.Shapes, FontAwesomeIcon.Bolt, FontAwesomeIcon.Heart, FontAwesomeIcon.ShieldAlt, FontAwesomeIcon.Clock };
            foreach (var size in new[] { 13, 16, 22, 28, 41, 56 })
            {
                var glyphs=size is 16 or 22 or 28?introGlyphs.Concat(ExpressionSymbolIcon.All.Select(icon=>icon.Glyph)):introGlyphs;
                var ranges=glyphs.Distinct().SelectMany(icon=>new ushort[]{icon.ToIconString()[0],icon.ToIconString()[0]}).Append((ushort)0).ToArray();
                var handle = atlas.NewDelegateFontHandle(toolkit => toolkit.OnPreBuild(build =>
                {
                    var config = FontConfig(size, build.Scale);
                    config.GlyphRanges = ranges;
                    build.Font = build.AddFontAwesomeIconFont(config);
                }));
                sizedIcons.Add(size, handle);
                handles.Add(handle);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public IFontHandle IconAt(int size) => sizedIcons.GetValueOrDefault(size) ?? Icon;
    public IFontHandle IntroductionIconAt(int size)
    {
        // Splash scaling rarely lands on an exact atlas size. Downsample the
        // next larger baked font instead of silently falling back to 14px.
        foreach (var pixels in new[] { 13, 16, 22, 28, 41, 56 })
            if (pixels >= size && sizedIcons.TryGetValue(pixels, out var face)) return face;
        return sizedIcons.GetValueOrDefault(56) ?? Icon;
    }

    private IFontHandle Register(string name, byte[] data, float size)
    {
        // Share CJK texture glyphs between weights of the same text size. The
        // large English headings/wordmark reuse the 15px fallback with scaled
        // metrics, rather than baking two huge, normally unused CJK atlases.
        var fallback = cjkFonts[Math.Min(size, 15)];
        // Dalamud uses the same toolkit instance for both stages. OnPreBuild checks the stage explicitly.
        var handle = atlas.NewDelegateFontHandle(toolkit =>
        {
            toolkit.OnPreBuild(build =>
            {
                var config = FontConfig(size, build.Scale);
                config.GlyphRanges = [0x20, 0x24F, 0x370, 0x52F, 0x2000, 0x206F, 0x2122, 0x2122, 0x2713, 0x2713, 0];
                build.Font = build.AddFontFromMemory(data, config, name);
            });
            toolkit.OnPostBuild(build =>
            {
                var source = build.GetFont(fallback);
                if (source.IsNull) throw new InvalidOperationException("The CJK fallback font could not be built.");
                for (var range = 0; range < CjkRanges.Length - 1; range += 2)
                    build.CopyGlyphsAcrossFonts(source, build.Font, missingOnly: true, rebuildLookupTable: false,
                        rangeLow: (char)CjkRanges[range], rangeHigh: (char)CjkRanges[range + 1]);
                build.BuildLookupTable(build.Font);
            });
        });
        handles.Add(handle);
        return handle;
    }

    private IFontHandle RegisterCjk(float size)
    {
        var handle = atlas.NewDelegateFontHandle(toolkit => toolkit.OnPreBuild(build =>
        {
            var config = FontConfig(size, build.Scale);
            config.GlyphRanges = CjkRanges;
            config.OversampleH = 1;
            // Dalamud supplies the same pan-CJK asset on every installation;
            // support must not depend on Windows language packs or UI language.
            build.Font = build.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, config);
        }));
        handles.Add(handle);
        return handle;
    }

    private static SafeFontConfig FontConfig(float size, float scale)
    {
        if (!float.IsFinite(scale) || scale <= 0) scale = 1;
        return new SafeFontConfig
        {
            SizePx = MathF.Round(size * scale) / scale,
            OversampleH = 2,
            OversampleV = 1,
            PixelSnapH = true,
        };
    }

    private static byte[] ReadFace(string name)
    {
        using var resource = typeof(UiFonts).Assembly.GetManifestResourceStream("LalaLabs.Fonts." + name)
            ?? throw new InvalidDataException($"Missing embedded font: {name}");
        using var data = new MemoryStream();
        resource.CopyTo(data);
        return data.ToArray();
    }

    // Called before pushing any handles, from Draw under the same gate used by plugin shutdown.
    public void BuildIfNeeded(float scale)
    {
        if (scale == attemptedScale) return;
        atlas.BuildFontsImmediately();
        var failed = handles.FirstOrDefault(handle => !handle.Available);
        if (failed is not null)
            throw new InvalidOperationException("A LalaLabs font could not be built.", failed.LoadException);
        attemptedScale = scale;
    }

    public void Dispose()
    {
        try
        {
            foreach (var handle in handles) handle.Dispose();
            handles.Clear();
        }
        finally { atlas.Dispose(); }
    }
}
