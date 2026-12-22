using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using DalamudSnap.Render;

namespace DalamudSnap.Host;

/// <summary>The font the user picked for Dalamud: an asset, a game font or a font file, and its size.</summary>
internal sealed record DefaultFont(DalamudAsset Asset, GameFontFamily Game, string? File, int FontNo, float SizePx)
{
    public static readonly DefaultFont Fallback = new(DalamudAsset.NotoSansCjkRegular, GameFontFamily.Undefined, null, 0, 16f);
}

/// <summary>A font atlas as Dalamud gives to plugins, built on ImGui's own: the same delegates, the same fonts, ready before the next frame.</summary>
internal sealed unsafe class SnapFontAtlas : IFontAtlas
{
    private readonly FontSources sources;
    private readonly List<SnapFontHandle> handles = [];
    private bool dirty;

    public SnapFontAtlas(FontSources sources, string name, bool globalScaled)
    {
        this.sources = sources;
        Name = name;
        IsGlobalScaled = globalScaled;
        sources.Atlases.Add(this);
        ImAtlas = ImGui.ImFontAtlas();
    }

    public event FontAtlasBuildStepDelegate? BuildStepChange;
    public event Action? RebuildRecommend { add { } remove { } }

    public string Name { get; }
    public FontAtlasAutoRebuildMode AutoRebuildMode => FontAtlasAutoRebuildMode.OnNewFrame;
    public ImFontAtlasPtr ImAtlas { get; private set; }
    public Task BuildTask => Task.CompletedTask;
    public bool HasBuiltAtlas { get; private set; }
    public bool IsGlobalScaled { get; }

    public IDisposable SuppressAutoRebuild() => new Nothing();
    public IFontHandle NewGameFontHandle(GameFontStyle style) => NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.Font = tk.AddGameGlyphs(style, null, default)));

    public IFontHandle NewDelegateFontHandle(FontAtlasBuildStepDelegate buildStepDelegate)
    {
        var handle = new SnapFontHandle(this, buildStepDelegate);
        handles.Add(handle);
        dirty = true;
        return handle;
    }

    public void Remove(SnapFontHandle handle) => handles.Remove(handle);
    public void BuildFontsOnNextFrame() => dirty = true;
    public void BuildFontsImmediately() => dirty = true;

    public Task BuildFontsAsync()
    {
        dirty = true;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }

    /// <summary>Builds what was asked for since the last frame; true when fonts changed.</summary>
    public bool BuildIfNeeded()
    {
        if (!dirty)
            return false;
        dirty = false;
        // The old atlas stays: a font from it may still be held somewhere this frame.
        ImAtlas = ImGui.ImFontAtlas();
        ImAtlas.TexDesiredWidth = 4096;
        var toolkit = new SnapToolkit(sources, ImAtlas, IsGlobalScaled ? sources.GlobalScale : 1f);
        foreach (var handle in handles)
        {
            toolkit.Font = default;
            handle.Error = null;
            try
            {
                handle.Build(toolkit);
            }
            catch (Exception ex)
            {
                handle.Error = ex;
                SnapLog.Problem($"font in {Name}: {ex.Message}");
            }
            handle.Font = toolkit.Font;
        }
        BuildStepChange?.Invoke(toolkit);
        toolkit.Finish(() =>
        {
            foreach (var handle in handles.Where(h => !h.Font.IsNull))
            {
                toolkit.Font = handle.Font;
                handle.Build(toolkit);
                handle.Font = toolkit.Font;
            }
            BuildStepChange?.Invoke(toolkit);
        });
        HasBuiltAtlas = true;
        foreach (var handle in handles)
            handle.Changed();
        return true;
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

internal sealed class SnapFontHandle(SnapFontAtlas atlas, FontAtlasBuildStepDelegate build) : IFontHandle
{
    public event IFontHandle.ImFontChangedDelegate? ImFontChanged;

    public ImFontPtr Font { get; set; }
    public Exception? Error { get; set; }
    public Exception? LoadException => Error;
    public bool Available => !Font.IsNull;

    public void Build(IFontAtlasBuildToolkit toolkit) => build(toolkit);
    public void Changed() => ImFontChanged?.Invoke(this, new Locked(Font));

    public ILockedImFont Lock() => new Locked(Font.IsNull ? ImGui.GetIO().FontDefault : Font);

    public ILockedImFont? TryLock(out string? errorMessage)
    {
        errorMessage = Available ? null : Error?.Message ?? "the font is not built yet";
        return Available ? new Locked(Font) : null;
    }

    public IDisposable Push()
    {
        ImGui.PushFont(Font.IsNull ? ImGui.GetIO().FontDefault : Font);
        return new Pushed();
    }

    public void Pop() => ImGui.PopFont();
    public Task<IFontHandle> WaitAsync() => Task.FromResult<IFontHandle>(this);
    public Task<IFontHandle> WaitAsync(CancellationToken cancellationToken) => WaitAsync();
    public void Dispose() => atlas.Remove(this);

    private sealed class Locked(ImFontPtr font) : ILockedImFont
    {
        public ImFontPtr ImFont => font;
        public ILockedImFont NewRef() => new Locked(font);

        public void Dispose()
        {
        }
    }

    private sealed class Pushed : IDisposable
    {
        private bool popped;

        public void Dispose()
        {
            if (!popped)
                ImGui.PopFont();
            popped = true;
        }
    }
}

/// <summary>Where fonts come from: the launcher's assets, the user's choice, and the game's own font files.</summary>
internal sealed class FontSources(string assetDir, DefaultFont font, float globalScale, GameFonts game, bool korean)
{
    public List<SnapFontAtlas> Atlases { get; } = [];
    public DefaultFont Default { get; } = font;
    public float GlobalScale { get; } = globalScale;
    public GameFonts Game { get; } = game;

    /// <summary>Whether Hangul is added to every default font, as Dalamud does in Korean.</summary>
    public bool Korean { get; } = korean;

    private readonly Dictionary<string, (nint Data, int Size)> files = [];

    /// <summary>The text sizes and faces of a font file stay in memory: an atlas points into them while it lives.</summary>
    public (nint Data, int Size) Load(string path)
    {
        if (files.TryGetValue(path, out var known))
            return known;
        var bytes = File.ReadAllBytes(path);
        nint data = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, data, bytes.Length);
        return files[path] = (data, bytes.Length);
    }

    public string PathOf(DalamudAsset asset)
    {
        // The asset's own file name, from its attribute; the folder is the newest one downloaded.
        var attributes = typeof(DalamudAsset).GetField(asset.ToString())!.GetCustomAttributes().ToList();
        string? file = null;
        foreach (var attribute in attributes)
            foreach (var property in attribute.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(p => p.PropertyType == typeof(string)))
                if (property.GetValue(attribute) is string { Length: > 0 } value && value.Contains('.'))
                    file ??= value;
        file ??= asset switch
        {
            DalamudAsset.NotoSansCjkMedium => "UIRes/NotoSansCJK-Medium.ttc",
            DalamudAsset.NotoSansCjkRegular => "UIRes/NotoSansCJK-Regular.ttc",
            DalamudAsset.InconsolataRegular => "UIRes/Inconsolata-Regular.ttf",
            DalamudAsset.FontAwesomeFreeSolid => "UIRes/FontAwesomeFreeSolid.otf",
            _ => throw new NotSupportedException($"asset {asset}"),
        };
        string path = Path.Combine(assetDir, file.Replace('\\', '/').TrimStart('/'));
        return File.Exists(path) ? path : Path.Combine(assetDir, "UIRes", Path.GetFileName(file));
    }
}

/// <summary>The build steps plugins see, on one atlas: pre-build adds fonts, then the atlas is made, then post-build may touch the glyphs.</summary>
internal sealed unsafe class SnapToolkit(FontSources sources, ImFontAtlasPtr atlas, float scale) : IFontAtlasBuildToolkitPreBuild, IFontAtlasBuildToolkitPostBuild
{
    private static readonly char[] FallbackChars = ['\u3013', '\uFFFD', '?', '-'];
    private static readonly char[] EllipsisChars = ['\u2026', '\u0085'];

    private readonly Dictionary<nint, FontScaleMode> modes = [];
    private readonly List<(ImFontPtr Font, GameFontStyle Style, ushort[]? Ranges, bool Own)> gameGlyphs = [];
    private readonly List<ImFontPtr> fonts = [];
    private readonly List<Action> afterBuild = [];
    private readonly List<GCHandle> pinned = [];

    public ImFontPtr Font { get; set; }
    public float Scale => scale;
    public bool IsAsyncBuildOperation => false;
    public FontAtlasBuildStep BuildStep { get; private set; } = FontAtlasBuildStep.PreBuild;
    public ImFontAtlasPtr NewImAtlas => atlas;
    public ImVectorWrapper<ImFontPtr> Fonts => throw new NotSupportedException("snap: the raw font list is not available");

    public T DisposeWithAtlas<T>(T disposable) where T : IDisposable => disposable;
    public GCHandle DisposeWithAtlas(GCHandle gcHandle) => gcHandle;
    public void DisposeWithAtlas(Action action)
    {
    }

    public T DisposeAfterBuild<T>(T disposable) where T : IDisposable
    {
        afterBuild.Add(disposable.Dispose);
        return disposable;
    }

    public GCHandle DisposeAfterBuild(GCHandle gcHandle)
    {
        afterBuild.Add(gcHandle.Free);
        return gcHandle;
    }

    public void DisposeAfterBuild(Action action) => afterBuild.Add(action);
    public ImFontPtr GetFont(IFontHandle fontHandle) => fontHandle is SnapFontHandle h ? h.Font : default;

    public ImFontPtr SetFontScaleMode(ImFontPtr fontPtr, FontScaleMode mode)
    {
        modes[(nint)fontPtr.Handle] = mode;
        return fontPtr;
    }

    public FontScaleMode GetFontScaleMode(ImFontPtr fontPtr) => modes.GetValueOrDefault((nint)fontPtr.Handle, FontScaleMode.Default);

    private readonly List<Action> postBuild = [];
    public void RegisterPostBuild(Action action) => postBuild.Add(action);

    // ── Fonts from files ────────────────────────────────────────────────────

    private ImFontPtr Add(nint data, int size, in SafeFontConfig given)
    {
        var config = new SafeFontConfig(given.Raw)
        {
            MergeFont = given.MergeFont,
        };
        var raw = config.Raw;
        float px = given.SizePx > 0 ? given.SizePx : sources.Default.SizePx;
        raw.SizePixels = px * scale;
        raw.GlyphMinAdvanceX *= scale;
        if (raw.GlyphMaxAdvanceX < float.MaxValue / 2)
            raw.GlyphMaxAdvanceX *= scale;
        raw.GlyphOffset *= scale;
        raw.FontDataOwnedByAtlas = false;
        ushort[] ranges = given.GlyphRanges is { Length: > 0 } own ? own : DefaultRanges();
        if (ranges[^1] != 0)
            ranges = [.. ranges, 0];
        var pin = GCHandle.Alloc(ranges, GCHandleType.Pinned);
        pinned.Add(pin);
        var font = atlas.AddFontFromMemoryTTF(new ReadOnlySpan<byte>((void*)data, size), px * scale, raw, (ushort*)pin.AddrOfPinnedObject());
        Track(font);
        return font;
    }

    private static ushort[]? defaultRanges;

    /// <summary>What a font covers when it is not told: Latin, punctuation, arrows, shapes and Dalamud's own symbols.</summary>
    private static ushort[] DefaultRanges() => defaultRanges ??= Safe(() => default(FluentGlyphRangeBuilder)
            .With('\u0020', '\u03FF').With('\u1E00', '\u1EFF').With('\u2000', '\u27BF').With('\u3000', '\u30FF').With('\uFF00', '\uFFEF').With('\uFFFD').Build())
        ?? [0x20, 0x3FF, 0x2000, 0x27BF, 0x3000, 0x30FF, 0xFF00, 0xFFEF, 0];

    private static ushort[]? Safe(Func<ushort[]> make)
    {
        try
        {
            return make();
        }
        catch
        {
            return null;
        }
    }

    private void Track(ImFontPtr font)
    {
        if (!fonts.Any(f => f.Handle == font.Handle))
            fonts.Add(font);
        if (Font.IsNull)
            Font = font;
    }

    public ImFontPtr AddFontFromImGuiHeapAllocatedMemory(nint dataPointer, int dataSize, in SafeFontConfig fontConfig, bool freeOnException, string debugTag)
        => Add(dataPointer, dataSize, fontConfig);

    public ImFontPtr AddFontFromImGuiHeapAllocatedMemory(void* dataPointer, int dataSize, in SafeFontConfig fontConfig, bool freeOnException, string debugTag)
        => Add((nint)dataPointer, dataSize, fontConfig);

    public ImFontPtr AddFontFromFile(string path, in SafeFontConfig fontConfig)
    {
        var (data, size) = sources.Load(path);
        return Add(data, size, fontConfig);
    }

    public ImFontPtr AddFontFromStream(Stream stream, in SafeFontConfig fontConfig, bool leaveOpen, string debugTag)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        if (!leaveOpen)
            stream.Dispose();
        return AddFontFromMemory(memory.ToArray(), fontConfig, debugTag);
    }

    public ImFontPtr AddFontFromMemory(ReadOnlySpan<byte> span, in SafeFontConfig fontConfig, string debugTag)
    {
        nint data = Marshal.AllocHGlobal(span.Length);
        span.CopyTo(new Span<byte>((void*)data, span.Length));
        return Add(data, span.Length, fontConfig);
    }

    public ImFontPtr AddDalamudDefaultFont(float sizePx, ushort[]? glyphRanges = null)
    {
        var chosen = sources.Default;
        if (sizePx < 0)
            sizePx = -sizePx * chosen.SizePx;
        ImFontPtr font;
        if (chosen.Game != GameFontFamily.Undefined)
            font = AddGameGlyphs(new GameFontStyle(chosen.Game, sizePx), glyphRanges, default);
        else
        {
            var config = new SafeFontConfig { SizePx = sizePx, FontNo = chosen.FontNo, GlyphRanges = glyphRanges };
            font = chosen.File is { } file ? AddFontFromFile(file, config) : AddDalamudAssetFont(chosen.Asset, config);
            AddGameSymbol(new SafeFontConfig { SizePx = sizePx, MergeFont = font });
        }
        AttachExtraGlyphsForDalamudLanguage(new SafeFontConfig { SizePx = sizePx, MergeFont = font });
        if (Font.IsNull)
            Font = font;
        return font;
    }

    public ImFontPtr AddDalamudAssetFont(DalamudAsset asset, in SafeFontConfig fontConfig)
        => asset == DalamudAsset.LodestoneGameSymbol
            ? AddGameGlyphs(new GameFontStyle(GameFontFamily.Axis, fontConfig.SizePx), fontConfig.GlyphRanges, fontConfig.MergeFont)
            : AddFontFromFile(sources.PathOf(asset), fontConfig);

    public ImFontPtr AddFontAwesomeIconFont(in SafeFontConfig fontConfig)
        => AddDalamudAssetFont(DalamudAsset.FontAwesomeFreeSolid, fontConfig with { GlyphRanges = [0xE000, 0xF8FF, 0] });

    public ImFontPtr AddGameSymbol(in SafeFontConfig fontConfig)
        => AddDalamudAssetFont(DalamudAsset.LodestoneGameSymbol, fontConfig with { GlyphRanges = [0xE020, 0xE0DB, 0] });

    public ImFontPtr AddGameGlyphs(GameFontStyle gameFontStyle, ushort[]? glyphRanges, ImFontPtr mergeFont)
    {
        bool own = mergeFont.IsNull;
        if (own)
            // An ImGui font to hang the glyphs on: a space of the right size.
            mergeFont = AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium, new SafeFontConfig { SizePx = gameFontStyle.SizePx, GlyphRanges = [' ', ' ', 0] });
        gameGlyphs.Add((mergeFont, gameFontStyle, glyphRanges, own));
        return mergeFont;
    }

    public void AttachWindowsDefaultFont(System.Globalization.CultureInfo cultureInfo, in SafeFontConfig fontConfig, int weight = 400, int stretch = 5, int style = 0)
        => AttachExtraGlyphsForDalamudLanguage(fontConfig);

    private static ushort[]? hangul;

    public void AttachExtraGlyphsForDalamudLanguage(in SafeFontConfig fontConfig)
    {
        var target = fontConfig.MergeFont.IsNull ? Font : fontConfig.MergeFont;
        if (!sources.Korean || target.IsNull)
            return;
        hangul ??= Safe(() => default(FluentGlyphRangeBuilder).WithLanguage("ko-kr").BuildExact()) ?? [0x3131, 0x3163, 0xAC00, 0xD7A3, 0];
        AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, fontConfig with { FontNo = 3, MergeFont = target, GlyphRanges = hangul });
    }

    // ── After the atlas is made ─────────────────────────────────────────────

    public int StoreTexture(IDalamudTextureWrap textureWrap, bool disposeOnError)
    {
        atlas.Textures.PushBack(new ImFontAtlasTexture { TexID = textureWrap.Handle });
        return atlas.Textures.Size - 1;
    }

    public void FitRatio(ImFontPtr font, bool rebuildLookupTable = true)
    {
        float width = font.FontSize, height = font.FontSize;
        foreach (ref var glyph in Glyphs(font))
        {
            float ratio = 1f;
            if (glyph.X1 - glyph.X0 > width)
                ratio = Math.Max(ratio, (glyph.X1 - glyph.X0) / width);
            if (glyph.Y1 - glyph.Y0 > height)
                ratio = Math.Max(ratio, (glyph.Y1 - glyph.Y0) / height);
            float w = MathF.Round((glyph.X1 - glyph.X0) / ratio), h = MathF.Round((glyph.Y1 - glyph.Y0) / ratio);
            glyph.X0 = MathF.Round((width - w) / 2);
            glyph.Y0 = MathF.Round((height - h) / 2);
            glyph.X1 = glyph.X0 + w;
            glyph.Y1 = glyph.Y0 + h;
            glyph.AdvanceX = width;
        }
        if (rebuildLookupTable)
            BuildLookupTable(font);
    }

    private static Span<ImFontGlyph> Glyphs(ImFontPtr font) => new(font.Glyphs.Data, font.Glyphs.Size);

    public void CopyGlyphsAcrossFonts(ImFontPtr source, ImFontPtr target, bool missingOnly, bool rebuildLookupTable = true, char rangeLow = ' ', char rangeHigh = '\uFFFE')
        => ImGuiHelpers.CopyGlyphsAcrossFonts(source, target, missingOnly, rebuildLookupTable, rangeLow, rangeHigh);

    public void BuildLookupTable(ImFontPtr font) => font.BuildLookupTable();

    /// <summary>Makes the atlas, places the game's glyphs, runs the post-build steps, and hands the pictures to the renderer.</summary>
    public void Finish(Action postBuildSteps)
    {
        if (fonts.Count == 0)
            AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = 1, GlyphRanges = [' ', ' ', 0] });
        if (!atlas.Build())
            throw new InvalidOperationException("ImGui could not build the font atlas");
        for (int i = 0; i < atlas.Textures.Size; i++)
        {
            byte* pixels = null;
            int width = 0, height = 0, bytes = 0;
            atlas.GetTexDataAsRGBA32(i, &pixels, &width, &height, &bytes);
            var copy = new byte[width * height * 4];
            Marshal.Copy((nint)pixels, copy, 0, copy.Length);
            atlas.SetTexID(i, new ImTextureID(new Texture(width, height, copy).Register()));
        }
        foreach (var (font, style, ranges, own) in gameGlyphs)
            sources.Game.Place(this, font, style, ranges, own);
        BuildStep = FontAtlasBuildStep.PostBuild;
        foreach (var font in fonts)
        {
            if (scale != 1f && GetFontScaleMode(font) != FontScaleMode.SkipHandling)
                font.AdjustGlyphMetrics(1 / scale, 1 / scale);
            font.BuildLookupTable();
            if (FallbackChars.FirstOrDefault(c => font.FindGlyphNoFallback(c) != null) is var fallback and not '\0')
                font.FallbackChar = fallback;
            if (EllipsisChars.FirstOrDefault(c => font.FindGlyphNoFallback(c) != null) is var ellipsis and not '\0')
                font.EllipsisChar = ellipsis;
        }
        postBuildSteps();
        foreach (var action in postBuild)
            action();
        foreach (var font in fonts)
        {
            font.BuildLookupTable();
            TextMap.Learn(atlas, font);
        }
        foreach (var action in afterBuild)
            action();
        foreach (var pin in pinned)
            pin.Free();
    }
}
