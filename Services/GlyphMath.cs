using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

public static class GlyphMath
{
    /// <summary>
    /// Bounds of the vector ink in cell units. Unlike <see cref="TryGetInkBounds"/>, this is not clipped to the cell,
    /// so ink that runs past the edge still counts when fitting it to the lines.
    /// </summary>
    public static bool TryGetContentBounds(IEnumerable<VectorElement> elements, out Rect bounds)
    {
        bounds = Rect.Empty;
        bool any = false;
        foreach (var element in elements)
        {
            if (element.Kind == VectorKind.Erase || element.Bounds.IsEmpty)
            {
                continue;
            }

            bounds = any ? Rect.Union(bounds, element.Bounds) : element.Bounds;
            any = true;
        }

        return any;
    }

    public static bool TryGetInkBounds(Glyph glyph, out int minX, out int minY, out int maxX, out int maxY)
    {
        minX = minY = int.MaxValue;
        maxX = maxY = -1;
        for (int y = 0; y < glyph.Height; y++)
        {
            for (int x = 0; x < glyph.Width; x++)
            {
                if (!glyph.IsInk(x, y))
                {
                    continue;
                }

                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return maxX >= 0;
    }

    /// <summary>Horizontal advance: the ink width plus spacing, so a glyph takes only the space of its ink. Empty glyphs advance by half a cell.</summary>
    public static int Advance(Glyph glyph, int spacing) =>
        TryGetInkBounds(glyph, out int minX, out _, out int maxX, out _) ? maxX - minX + 1 + spacing : Math.Max(1, glyph.Width / 2);

    /// <summary>Column of the ink's left edge. Glyphs are drawn shifted by this amount so no left margin is left.</summary>
    public static int InkLeft(Glyph glyph) =>
        TryGetInkBounds(glyph, out int minX, out _, out _, out _) ? minX : 0;
}
