using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>Makes a glyph bolder by growing its outline. The result is one fill shape that stays editable as vectors.</summary>
public static class GlyphThickener
{
    private const int Supersample = 8;

    /// <summary>
    /// Growth on each side, in cells. Kept off 0.5 so the new edge never lands exactly on a pixel center,
    /// which makes each stroke gain a full cell on each side.
    /// </summary>
    private const double GrowCells = 0.6;

    /// <summary>Thickens the glyph in place. Returns false when the glyph has no ink.</summary>
    public static bool Thicken(Glyph glyph)
    {
        if (!GlyphMath.TryGetInkBounds(glyph, out _, out _, out _, out _))
        {
            return false;
        }

        int s = Supersample;
        int w = glyph.Width * s;
        int h = glyph.Height * s;
        bool[] ink = VectorRasterizer.Rasterize(glyph.Elements, glyph.Width, glyph.Height, s);
        bool[] grown = Dilate(ink, w, h, (int)Math.Round(GrowCells * s));

        var contours = VectorTracer.TraceOutlines(grown, w, h)
            .Select(c => c.Select(p => new Point(p.X / s, p.Y / s)).ToArray())
            .ToList();
        if (contours.Count == 0)
        {
            return false;
        }

        var region = VectorElement.Region(contours);
        glyph.SetElements(new[] { VectorSmoother.Smooth(region) });
        return true;
    }

    internal static bool[] Dilate(bool[] src, int w, int h, int radius)
    {
        var offsets = new List<(int Dx, int Dy)>();
        for (int dy = -radius; dy <= radius; dy++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy <= radius * radius)
                {
                    offsets.Add((dx, dy));
                }
            }
        }

        var dst = new bool[src.Length];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!src[y * w + x])
                {
                    continue;
                }

                foreach (var (dx, dy) in offsets)
                {
                    int nx = x + dx;
                    int ny = y + dy;
                    if (nx >= 0 && nx < w && ny >= 0 && ny < h)
                    {
                        dst[ny * w + nx] = true;
                    }
                }
            }
        }

        return dst;
    }
}
