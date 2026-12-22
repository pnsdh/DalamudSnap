using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using DalamudSnap.Render;
using Lumina;
using Lumina.Data.Files;

namespace DalamudSnap.Host;

internal sealed class SnapTexture(ulong id, int width, int height) : IDalamudTextureWrap
{
    public ImTextureID Handle => new(id);
    public int Width => width;
    public int Height => height;
    public IDalamudTextureWrap CreateWrapSharingLowLevelResource() => this;

    public void Dispose()
    {
    }
}

/// <summary>Pictures for plugins: the game's icons and textures from its files, picture files, and pictures embedded in an assembly.</summary>
internal sealed class Textures(GameData? game)
{
    private readonly Dictionary<string, SnapTexture?> cache = [];
    private readonly SnapTexture empty = Wrap(new Texture(4, 4, new byte[64]));

    private static SnapTexture Wrap(Texture t) => new(t.Register(), t.Width, t.Height);

    /// <summary>A picture that is there at once, or null; a missing one is reported by its name.</summary>
    private SnapTexture? Load(string key, Func<Texture?> load)
    {
        if (cache.TryGetValue(key, out var known))
            return known;
        Texture? texture = null;
        try
        {
            texture = load();
        }
        catch (Exception ex)
        {
            SnapLog.Problem($"picture {key}: {ex.Message}");
        }
        if (texture is null)
            SnapLog.Problem($"no picture {key}");
        return cache[key] = texture is null ? null : Wrap(texture);
    }

    private static Texture FromTex(TexFile file) => Texture.FromBgra(file.Header.Width, file.Header.Height, (byte[])file.ImageData.Clone());

    private Texture? FromGame(string path) => game?.FileExists(path) == true && game.GetFile<TexFile>(path) is { } file ? FromTex(file) : null;

    private string? IconPath(GameIconLookup icon)
    {
        string folder = $"ui/icon/{icon.IconId / 1000 * 1000:000000}/", name = $"{icon.IconId:000000}";
        string[] places = icon.ItemHq ? [folder + "hq/", folder] : [folder, folder + "ko/", folder + "en/", folder + "ja/", folder + "de/", folder + "fr/", folder + "chs/"];
        foreach (string place in places)
            foreach (string end in icon.HiRes ? new[] { "_hr1.tex", ".tex" } : new[] { ".tex", "_hr1.tex" })
                if (game?.FileExists(place + name + end) == true)
                    return place + name + end;
        return null;
    }

    private ISharedImmediateTexture Shared(string key, Func<Texture?> load)
    {
        var shared = Fake.Of<ISharedImmediateTexture>();
        Fake.Behind(shared)!
            .On("GetWrapOrDefault", (a, _) => Load(key, load) ?? (a.Length > 0 ? a[0] : null))
            .On("GetWrapOrEmpty", (_, _) => Load(key, load) ?? empty)
            .On("RentAsync", (_, _) => Task.FromResult<IDalamudTextureWrap>(Load(key, load) ?? empty))
            .On("TryGetWrap", (a, _) =>
            {
                a[0] = Load(key, load);
                return a[0] is not null;
            });
        return shared;
    }

    public void Answer(Fake provider)
    {
        provider.On("GetFromGameIcon", (a, _) => Icon((GameIconLookup)a[0]!));
        provider.On("TryGetFromGameIcon", (a, _) =>
        {
            var icon = (GameIconLookup)a[0]!;
            a[1] = Icon(icon);
            return IconPath(icon) is not null;
        });
        provider.On("TryGetIconPath", (a, _) =>
        {
            a[1] = IconPath((GameIconLookup)a[0]!);
            return a[1] is not null;
        });
        provider.On("GetIconPath", (a, _) => IconPath((GameIconLookup)a[0]!) ?? throw new FileNotFoundException("no such icon"));
        provider.On("GetFromGame", (a, _) => Shared((string)a[0]!, () => FromGame((string)a[0]!)));
        provider.On("GetFromFile", (a, _) => FromFile(a[0] is FileInfo f ? f.FullName : (string)a[0]!));
        provider.On("GetFromFileAbsolute", (a, _) => FromFile((string)a[0]!));
        provider.On("GetFromManifestResource", (a, _) =>
        {
            var (assembly, name) = ((Assembly)a[0]!, (string)a[1]!);
            return Shared($"{assembly.GetName().Name}:{name}", () =>
            {
                using var stream = assembly.GetManifestResourceStream(name);
                return stream is null ? null : Texture.FromImage(stream);
            });
        });
        provider.On("CreateEmpty", (a, _) => Wrap(Blank((RawImageSpecification)a[0]!)));
        provider.On("CreateFromTexFile", (a, _) => Wrap(FromTex((TexFile)a[0]!)));
        provider.On("CreateFromTexFileAsync", (a, _) => Task.FromResult<IDalamudTextureWrap>(Wrap(FromTex((TexFile)a[0]!))));
        provider.On("CreateFromImageAsync", (a, _) =>
        {
            using var stream = a[0] is Stream s ? s : new MemoryStream(((ReadOnlyMemory<byte>)a[0]!).ToArray());
            return Task.FromResult<IDalamudTextureWrap>(Wrap(Texture.FromImage(stream)));
        });
        provider.On("CreateFromRawAsync", (a, _) =>
        {
            byte[] bytes;
            if (a[1] is Stream stream)
            {
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            else
                bytes = ((ReadOnlyMemory<byte>)a[1]!).ToArray();
            return Task.FromResult<IDalamudTextureWrap>(Wrap(FromRaw((RawImageSpecification)a[0]!, bytes)));
        });
    }

    private ISharedImmediateTexture Icon(GameIconLookup icon) => Shared($"icon {icon.IconId}{(icon.ItemHq ? " hq" : "")}", () => IconPath(icon) is { } path ? FromGame(path) : null);

    private ISharedImmediateTexture FromFile(string path) => Shared(path, () =>
    {
        if (!File.Exists(path))
            return null;
        using var stream = File.OpenRead(path);
        return Texture.FromImage(stream);
    });

    private static Texture Blank(RawImageSpecification spec) => new(spec.Width, spec.Height, new byte[spec.Width * spec.Height * 4]);

    /// <summary>Raw pixels as plugins make them: 32 bits, RGBA (DXGI 28) or BGRA (87).</summary>
    private static Texture FromRaw(RawImageSpecification spec, byte[] bytes)
    {
        var pixels = new byte[spec.Width * spec.Height * 4];
        for (int y = 0; y < spec.Height && (y + 1) * spec.Pitch <= bytes.Length; y++)
            Array.Copy(bytes, y * spec.Pitch, pixels, y * spec.Width * 4, spec.Width * 4);
        return spec.DxgiFormat is 87 or 88 or 91 ? Texture.FromBgra(spec.Width, spec.Height, pixels) : new Texture(spec.Width, spec.Height, pixels);
    }
}
