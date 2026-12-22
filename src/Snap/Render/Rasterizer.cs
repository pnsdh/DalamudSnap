using Dalamud.Bindings.ImGui;

namespace DalamudSnap.Render;

/// <summary>
/// Draws ImGui's triangles in software, as the game's renderer does: bilinear textures, straight alpha, top-left fill rule,
/// clip rectangles. No window and no graphics card, so it runs anywhere and the same input gives the same picture.
/// </summary>
internal static unsafe class Rasterizer
{
    public static Texture Draw(ImDrawDataPtr data, int width, int height, Vector3 background)
    {
        var target = new Vector3[width * height];
        Array.Fill(target, background);
        // In bands, each drawing every triangle's part of it in order: the order is what the picture depends on.
        int bands = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), rows = (height + bands - 1) / bands;
        nint pointer = (nint)data.Handle;
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = bands },
            band => Band(new ImDrawDataPtr((ImDrawData*)pointer), target, width, band * rows, Math.Min(height, (band + 1) * rows)));
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < target.Length; i++)
        {
            pixels[i * 4] = Byte(target[i].X);
            pixels[i * 4 + 1] = Byte(target[i].Y);
            pixels[i * 4 + 2] = Byte(target[i].Z);
            pixels[i * 4 + 3] = 255;
        }
        return new Texture(width, height, pixels);

        static byte Byte(float v) => (byte)Math.Clamp(v * 255f + 0.5f, 0f, 255f);
    }

    private static void Band(ImDrawDataPtr data, Vector3[] target, int width, int top, int bottom)
    {
        for (int l = 0; l < data.CmdListsCount; l++)
        {
            var list = data.CmdLists[l];
            var vertices = (ImDrawVert*)list->VtxBuffer.Data;
            var indices = (ushort*)list->IdxBuffer.Data;
            for (int c = 0; c < list->CmdBuffer.Size; c++)
            {
                var command = list->CmdBuffer[c];
                if (command.ElemCount == 0 || command.UserCallback != null)
                    continue;
                int x0 = Math.Max(0, (int)command.ClipRect.X), x1 = Math.Min(width, (int)command.ClipRect.Z);
                int y0 = Math.Max(top, (int)command.ClipRect.Y), y1 = Math.Min(bottom, (int)command.ClipRect.W);
                if (x0 >= x1 || y0 >= y1)
                    continue;
                var texture = Texture.Find(command.TextureId.Handle);
                for (uint i = 0; i + 2 < command.ElemCount; i += 3)
                {
                    var index = indices + command.IdxOffset + i;
                    Triangle(target, width, texture, vertices[command.VtxOffset + index[0]], vertices[command.VtxOffset + index[1]],
                        vertices[command.VtxOffset + index[2]], x0, y0, x1, y1);
                }
            }
        }
    }

    private static Vector4 Colour(uint c) => new((c & 255) / 255f, (c >> 8 & 255) / 255f, (c >> 16 & 255) / 255f, (c >> 24) / 255f);

    private static void Triangle(Vector3[] target, int width, Texture? texture, in ImDrawVert a, in ImDrawVert v1, in ImDrawVert v2, int clipX0, int clipY0, int clipX1, int clipY1)
    {
        ImDrawVert b = v1, c = v2;
        float area = (b.Pos.X - a.Pos.X) * (c.Pos.Y - a.Pos.Y) - (b.Pos.Y - a.Pos.Y) * (c.Pos.X - a.Pos.X);
        if (area == 0 || float.IsNaN(area))
            return;
        if (area < 0)
        {
            (b, c) = (c, b);
            area = -area;
        }
        int x0 = Math.Max(clipX0, (int)MathF.Floor(MathF.Min(a.Pos.X, MathF.Min(b.Pos.X, c.Pos.X))));
        int x1 = Math.Min(clipX1 - 1, (int)MathF.Ceiling(MathF.Max(a.Pos.X, MathF.Max(b.Pos.X, c.Pos.X))));
        int y0 = Math.Max(clipY0, (int)MathF.Floor(MathF.Min(a.Pos.Y, MathF.Min(b.Pos.Y, c.Pos.Y))));
        int y1 = Math.Min(clipY1 - 1, (int)MathF.Ceiling(MathF.Max(a.Pos.Y, MathF.Max(b.Pos.Y, c.Pos.Y))));
        if (x0 > x1 || y0 > y1)
            return;
        Vector4 ca = Colour(a.Col), cb = Colour(b.Col), cc = Colour(c.Col);
        bool flat = a.Col == b.Col && b.Col == c.Col;
        if (flat && ca.W == 0)
            return;
        // A solid fill reads the atlas' white pixel at every corner: no need to look it up again for each pixel.
        bool solid = texture is null || a.Uv == b.Uv && b.Uv == c.Uv;
        if (solid && texture is not null)
        {
            var white = Sample(texture, a.Uv);
            (ca, cb, cc) = (ca * white, cb * white, cc * white);
        }
        bool edgeA = TopLeft(b.Pos, c.Pos), edgeB = TopLeft(c.Pos, a.Pos), edgeC = TopLeft(a.Pos, b.Pos);
        float inverse = 1 / area;
        for (int y = y0; y <= y1; y++)
        {
            float py = y + 0.5f;
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f;
                float wa = (c.Pos.X - b.Pos.X) * (py - b.Pos.Y) - (c.Pos.Y - b.Pos.Y) * (px - b.Pos.X);
                float wb = (a.Pos.X - c.Pos.X) * (py - c.Pos.Y) - (a.Pos.Y - c.Pos.Y) * (px - c.Pos.X);
                float wc = (b.Pos.X - a.Pos.X) * (py - a.Pos.Y) - (b.Pos.Y - a.Pos.Y) * (px - a.Pos.X);
                if (wa < 0 || wb < 0 || wc < 0 || wa == 0 && !edgeA || wb == 0 && !edgeB || wc == 0 && !edgeC)
                    continue;
                wa *= inverse;
                wb *= inverse;
                wc *= inverse;
                var colour = flat ? ca : ca * wa + cb * wb + cc * wc;
                if (!solid)
                    colour *= Sample(texture!, a.Uv * wa + b.Uv * wb + c.Uv * wc);
                if (colour.W <= 0)
                    continue;
                ref var pixel = ref target[y * width + x];
                pixel = Vector3.Lerp(pixel, new Vector3(colour.X, colour.Y, colour.Z), MathF.Min(1f, colour.W));
            }
        }

        static bool TopLeft(Vector2 from, Vector2 to) => to.Y < from.Y || to.Y == from.Y && to.X > from.X;
    }

    private static Vector4 Sample(Texture texture, Vector2 uv)
    {
        float x = uv.X * texture.Width - 0.5f, y = uv.Y * texture.Height - 0.5f;
        int left = (int)MathF.Floor(x), up = (int)MathF.Floor(y);
        float fx = x - left, fy = y - up;
        return Vector4.Lerp(Vector4.Lerp(At(left, up), At(left + 1, up), fx), Vector4.Lerp(At(left, up + 1), At(left + 1, up + 1), fx), fy);

        Vector4 At(int px, int py)
        {
            int o = (Math.Clamp(py, 0, texture.Height - 1) * texture.Width + Math.Clamp(px, 0, texture.Width - 1)) * 4;
            var p = texture.Rgba;
            return new Vector4(p[o], p[o + 1], p[o + 2], p[o + 3]) * (1f / 255f);
        }
    }
}
