using System.Text;
using Dalamud.Bindings.ImGui;

namespace DalamudSnap.Render;

/// <summary>A piece of text on the picture, on one line: what it says, where, and the part of the picture it may show in.</summary>
public sealed record TextRun(string Text, Vector2 Min, Vector2 Max, Vector4 Clip, int List)
{
    public Vector2 Centre => (Min + Max) * 0.5f;

    /// <summary>Some of it shows.</summary>
    public bool Visible => Max.X > Clip.X && Min.X < Clip.Z && Max.Y > Clip.Y && Min.Y < Clip.W;
}

/// <summary>
/// Reads the text back out of what ImGui drew: every glyph's place in its font picture is known, so a quad that shows that
/// place is that letter. It lets a shot be described, pressed and checked by its words instead of by coordinates.
/// </summary>
internal static unsafe class TextMap
{
    private readonly record struct Glyph(char Char, float X0, float Y0, float X1, float Y1, float Advance, float Line);

    private static readonly Dictionary<(ulong Texture, int U, int V), Glyph> Known = [];

    /// <summary>Notes where a built font's letters are. Icons keep a private-use code and are left out of the text.</summary>
    public static void Learn(ImFontAtlasPtr atlas, ImFontPtr font)
    {
        for (int i = 0; i < font.Glyphs.Size; i++)
        {
            var g = font.Glyphs[i];
            if (g.Codepoint is < 0x20 or > 0xFFFF || g.X1 <= g.X0 || (int)g.TextureIndex >= atlas.Textures.Size)
                continue;
            ulong texture = atlas.Textures[(int)g.TextureIndex].TexID.Handle;
            Known[(texture, Key(g.U0), Key(g.V0))] = new Glyph((char)g.Codepoint, g.X0, g.Y0, g.X1, g.Y1, g.AdvanceX, font.FontSize);
        }
    }

    private static int Key(float uv) => (int)MathF.Round(uv * 65536f);

    public static List<TextRun> Read(ImDrawDataPtr data)
    {
        var runs = new List<TextRun>();
        for (int l = 0; l < data.CmdListsCount; l++)
        {
            var list = data.CmdLists[l];
            var vertices = (ImDrawVert*)list->VtxBuffer.Data;
            var indices = (ushort*)list->IdxBuffer.Data;
            var line = new Line(l);
            for (int c = 0; c < list->CmdBuffer.Size; c++)
            {
                var command = list->CmdBuffer[c];
                if (command.UserCallback != null)
                    continue;
                for (uint i = 0; i + 5 < command.ElemCount;)
                {
                    var index = indices + command.IdxOffset + i;
                    var a = vertices[command.VtxOffset + index[0]];
                    var b = vertices[command.VtxOffset + index[2]];
                    // A glyph is a rectangle of two triangles whose first and third corners are opposite.
                    if (index[3] != index[0] || index[4] != index[2] || !Known.TryGetValue((command.TextureId.Handle, Key(a.Uv.X), Key(a.Uv.Y)), out var glyph))
                    {
                        i += 3;
                        continue;
                    }
                    i += 6;
                    if (a.Col >> 24 < 8 || b.Pos.X <= a.Pos.X)
                        continue;
                    line.Add(glyph, a.Pos, b.Pos, command.ClipRect, runs);
                }
            }
            line.End(runs);
        }
        return runs;
    }

    /// <summary>Letters gathered into a run while they follow one another on a line.</summary>
    private sealed class Line(int list)
    {
        private readonly StringBuilder text = new();
        private Vector2 min, max;
        private Vector4 clip;
        private float pen, top, size;

        public void Add(Glyph g, Vector2 a, Vector2 b, Vector4 clipRect, List<TextRun> runs)
        {
            float scale = (b.X - a.X) / (g.X1 - g.X0), height = g.Line * scale;
            float start = a.X - g.X0 * scale, upper = a.Y - g.Y0 * scale, gap = start - pen;
            bool follows = text.Length > 0 && MathF.Abs(upper - top) < 1.5f && MathF.Abs(height - size) < 1f && gap > -2f * scale - 1f && gap < height * 1.2f && clipRect == clip;
            if (!follows)
            {
                End(runs);
                min = new Vector2(start, upper);
                top = upper;
                size = height;
                clip = clipRect;
            }
            else if (gap > height * 0.12f)
                text.Append(' ');
            bool icon = g.Char is >= '\uE000' and <= '\uF8FF';
            text.Append(icon ? '\u25AA' : g.Char);
            pen = start + g.Advance * scale;
            max = new Vector2(MathF.Max(pen, b.X), upper + height);
        }

        public void End(List<TextRun> runs)
        {
            if (text.Length > 0)
                runs.Add(new TextRun(text.ToString(), min, max, clip, list));
            text.Clear();
        }
    }

    /// <summary>
    /// What looks wrong with the text: cut off at the side by the area it is in, or lying over other text of the same
    /// window. Text cut at the top or bottom is scrolling, not a fault.
    /// </summary>
    public static List<string> Problems(IReadOnlyList<TextRun> runs, Vector2 screen)
    {
        var found = new List<string>();
        var visible = runs.Where(r => r.Visible && r.Text.Trim('\u25AA', ' ').Length > 0).ToList();
        foreach (var r in visible)
        {
            float right = MathF.Min(r.Clip.Z, screen.X), left = MathF.Max(r.Clip.X, 0);
            if (r.Max.X > right + 2f)
                // ImGui leaves out the letters wholly outside, so how much is missing is not known.
                found.Add($"cut off on the right: \"{r.Text}...\" at {r.Min.X:0},{r.Min.Y:0}");
            else if (r.Min.X < left - 2f)
                found.Add($"cut off on the left: \"...{r.Text}\" at {r.Min.X:0},{r.Min.Y:0}");
        }
        for (int i = 0; i < visible.Count; i++)
            for (int j = i + 1; j < visible.Count; j++)
            {
                TextRun a = visible[i], b = visible[j];
                if (a.List != b.List || a.Text == b.Text && Vector2.Distance(a.Min, b.Min) < 4f)
                    continue;
                float w = MathF.Min(a.Max.X, b.Max.X) - MathF.Max(a.Min.X, b.Min.X), h = MathF.Min(a.Max.Y, b.Max.Y) - MathF.Max(a.Min.Y, b.Min.Y);
                float smaller = MathF.Min(a.Max.X - a.Min.X, b.Max.X - b.Min.X);
                if (w > MathF.Min(4f, smaller * 0.5f) && h > MathF.Min(a.Max.Y - a.Min.Y, b.Max.Y - b.Min.Y) * 0.45f)
                    found.Add($"overlapping: \"{a.Text}\" and \"{b.Text}\" at {b.Min.X:0},{b.Min.Y:0}");
            }
        return found;
    }
}
