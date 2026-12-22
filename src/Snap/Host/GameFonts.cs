using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using DalamudSnap.Render;
using Lumina;
using Lumina.Data.Files;

namespace DalamudSnap.Host;

/// <summary>
/// The game's own fonts (Axis, on the Korean client with its Korean Axis, and the rest), read from the game's files and
/// placed as Dalamud places them: each glyph points into the game's font picture. Which file serves which size is asked of
/// the installed Dalamud, so a font it gains is used here too.
/// </summary>
internal sealed class GameFonts(GameData? game)
{
    private readonly Dictionary<string, FdtReader> tables = [];
    private readonly Dictionary<(string Format, int Index), ulong> pictures = [];

    public unsafe void Place(SnapToolkit toolkit, ImFontPtr font, GameFontStyle style, ushort[]? ranges, bool own)
    {
        if (game is null)
        {
            SnapLog.Problem("the game's fonts need the game's files: pass --game <folder>");
            return;
        }
        var size = style.Scale(toolkit.Scale).FamilyAndSize;
        if (Files(size) is not var (tablePath, pictureFormat, offset))
            return;
        if (!tables.TryGetValue(tablePath, out var table))
            tables[tablePath] = table = new FdtReader((game.GetFile(tablePath) ?? throw new FileNotFoundException(tablePath)).Data);

        var header = table.FontHeader;
        float ratio = style.SizePt * toolkit.Scale / header.Size;
        var atlasTextures = new Dictionary<int, int>();
        foreach (var glyph in table.Glyphs)
        {
            int c = glyph.CharInt;
            if (c is < 0x20 or > 0xFFFE || ranges is not null && !Within(ranges, c) || !own && font.FindGlyphNoFallback((ushort)c) != null)
                continue;
            if (!atlasTextures.TryGetValue(glyph.TextureIndex, out int index))
            {
                atlasTextures[glyph.TextureIndex] = index = toolkit.NewImAtlas.Textures.Size;
                toolkit.NewImAtlas.Textures.PushBack(new ImFontAtlasTexture { TexID = new ImTextureID(Picture(pictureFormat, glyph.TextureIndex)) });
            }
            float x0 = offset * ratio, y0 = glyph.CurrentOffsetY * ratio;
            font.AddGlyph(null, (ushort)c, index, x0, y0, x0 + glyph.BoundingWidth * ratio, y0 + glyph.BoundingHeight * ratio,
                (float)glyph.TextureOffsetX / header.TextureWidth, (float)glyph.TextureOffsetY / header.TextureHeight,
                (float)(glyph.TextureOffsetX + glyph.BoundingWidth) / header.TextureWidth, (float)(glyph.TextureOffsetY + glyph.BoundingHeight) / header.TextureHeight,
                glyph.AdvanceWidth * ratio);
        }
        if (own)
        {
            font.Ascent = header.Ascent * ratio;
            font.Descent = header.Descent * ratio;
            foreach (var pair in table.Distances)
                if (pair.RightOffset != 0 && pair.Left != 0 && pair.Right != 0)
                    font.AddKerningPair(pair.Left, pair.Right, pair.RightOffset * ratio);
        }
    }

    private static bool Within(ushort[] ranges, int c)
    {
        for (int i = 0; i + 1 < ranges.Length && ranges[i] != 0; i += 2)
            if (c >= ranges[i] && c <= ranges[i + 1])
                return true;
        return false;
    }

    /// <summary>The font's table, its picture files and the shift Dalamud gives it, from the attribute on its enum.</summary>
    private static (string Table, string Pictures, int Offset)? Files(GameFontFamilyAndSize size)
    {
        var attribute = typeof(GameFontFamilyAndSize).GetField(size.ToString())?.GetCustomAttributes().FirstOrDefault(a => a.GetType().Name == "GameFontFamilyAndSizeAttribute");
        if (attribute is null)
            return null;
        object? Get(string name) => attribute.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(attribute);
        return ((string)Get("Path")!, (string)Get("TexPathFormat")!, (int)Get("HorizontalOffset")!);
    }

    /// <summary>One font sheet: a picture file holds four, one in each colour channel.</summary>
    private ulong Picture(string format, int index)
    {
        if (pictures.TryGetValue((format, index), out ulong id))
            return id;
        string path = string.Format(format, index / 4 + 1);
        var file = game!.GetFile<TexFile>(path) ?? throw new FileNotFoundException(path);
        int channel = FdtReader.FontTableEntry.TextureChannelOrder[index % 4];
        var from = file.ImageData;
        var pixels = new byte[file.Header.Width * file.Header.Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = from[i + channel];
        }
        return pictures[(format, index)] = new Texture(file.Header.Width, file.Header.Height, pixels).Register();
    }
}
