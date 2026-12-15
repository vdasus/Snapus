using System.Runtime.InteropServices;

namespace Snapus;

internal readonly record struct Pt(float X, float Y);

/// <summary>Pixel rectangle, right and bottom exclusive.</summary>
internal readonly record struct Rc(int L, int T, int R, int B)
{
    public int W => R - L;
    public int H => B - T;

    /// <summary>Normalised rectangle spanning two corner points.</summary>
    public static Rc Span(int x0, int y0, int x1, int y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));

    public bool Contains(int x, int y) => x >= L && x < R && y >= T && y < B;

    public (int X, int Y) ClampPt(int x, int y) => (Math.Clamp(x, L, R), Math.Clamp(y, T, B));
}

/// <summary>Geometry and pixel operations. Pure logic, no Win32 calls.</summary>
internal static class Geom
{
    /// <summary>The two back corners of an arrow head at <paramref name="to"/>; null when the line has no length.</summary>
    public static (Pt A, Pt B)? ArrowHead(Pt from, Pt to, float width)
    {
        var (dx, dy) = (to.X - from.X, to.Y - from.Y);
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1f)
            return null;
        var size = Math.Min(Math.Max(width * 4f, 12f), len);
        var (ux, uy) = (dx / len, dy / len);
        var (bx, by) = (to.X - ux * size, to.Y - uy * size);
        var (px, py) = (-uy * size * 0.5f, ux * size * 0.5f);
        return (new Pt(bx + px, by + py), new Pt(bx - px, by - py));
    }

    /// <summary>Pixelation block: at least 12 px, larger for larger areas so text cannot be recovered.</summary>
    public static int BlockSize(int w, int h) => Math.Max(Math.Min(w, h) / 4, 12);

    /// <summary>Size of the exported image with a border of <paramref name="border"/> px on each side.</summary>
    public static (int W, int H) WithBorder(int w, int h, int border) => (w + 2 * border, h + 2 * border);

    /// <summary>BGRA pieces stacked top to bottom and left-aligned, gaps white, with a border of <paramref name="border"/> px in <paramref name="borderColor"/> (0xRRGGBB) around the whole.</summary>
    public static (int W, int H, byte[] Px) Stack(IReadOnlyList<(int W, int H, byte[] Px)> pieces, int border, uint borderColor)
    {
        var (w, h) = WithBorder(pieces.Max(p => p.W), pieces.Sum(p => p.H), border);
        var px = new byte[w * h * 4];
        var all = MemoryMarshal.Cast<byte, uint>(px.AsSpan());
        all.Fill(0xFF000000 | borderColor);
        var y = border;
        foreach (var (pw, ph, ppx) in pieces)
            for (var row = 0; row < ph; row++, y++)
            {
                var line = all.Slice(y * w + border, w - 2 * border);
                line.Fill(0xFFFFFFFF);
                MemoryMarshal.Cast<byte, uint>(ppx.AsSpan(row * pw * 4, pw * 4)).CopyTo(line);
            }
        return (w, h, px);
    }

    /// <summary>Pixelate a whole BGRA buffer of w x h in place: block averages plus per-block noise.</summary>
    public static void Pixelate(Span<byte> px, int w, int h, uint seed)
    {
        var bs = BlockSize(w, h);
        var rng = seed | 1;
        uint Next()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return rng;
        }
        Span<ulong> sum = stackalloc ulong[3];
        Span<byte> avg = stackalloc byte[3];
        for (var by = 0; by < h; by += bs)
        {
            for (var bx = 0; bx < w; bx += bs)
            {
                var (ex, ey) = (Math.Min(bx + bs, w), Math.Min(by + bs, h));
                sum.Clear();
                for (var y = by; y < ey; y++)
                    for (var x = bx; x < ex; x++)
                    {
                        var i = (y * w + x) * 4;
                        for (var c = 0; c < 3; c++)
                            sum[c] += px[i + c];
                    }
                var n = (ulong)((ex - bx) * (ey - by));
                for (var c = 0; c < 3; c++)
                {
                    var noise = (long)(Next() % 33) - 16;
                    avg[c] = (byte)Math.Clamp((long)(sum[c] / n) + noise, 0, 255);
                }
                for (var y = by; y < ey; y++)
                    for (var x = bx; x < ex; x++)
                    {
                        var i = (y * w + x) * 4;
                        avg.CopyTo(px[i..]);
                        px[i + 3] = 255;
                    }
            }
        }
    }
}
