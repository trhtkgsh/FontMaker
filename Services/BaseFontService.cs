using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>Rasterizes characters from a base font (TTF/OTF) into glyph cells aligned to the project metrics.</summary>
public static class BaseFontService
{
    private const int Supersample = 4;

    public static GlyphTypeface LoadTypeface(string path) => new(new Uri(path, UriKind.Absolute));

    /// <summary>Loads a font that is installed on this computer, or returns null if it has no usable glyph data.</summary>
    public static GlyphTypeface? LoadInstalled(string familyName)
    {
        var typeface = new Typeface(new FontFamily(familyName), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return typeface.TryGetGlyphTypeface(out var glyphs) ? glyphs : null;
    }

    public static Glyph? Rasterize(GlyphTypeface typeface, char character, FontMetrics m)
    {
        if (!typeface.CharacterToGlyphMap.TryGetValue(character, out ushort index))
        {
            return null;
        }

        double capsHeight = typeface.CapsHeight > 0 ? typeface.CapsHeight : 0.7;
        double emSize = (m.Baseline - m.CapTop) / capsHeight * Supersample;
        double advance = typeface.AdvanceWidths[index] * emSize;
        int w = m.Width * Supersample, h = m.Height * Supersample;

        var outline = typeface.GetGlyphOutline(index, emSize, emSize);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.PushTransform(new TranslateTransform((w - advance) / 2.0, m.Baseline * Supersample));
            dc.DrawGeometry(Brushes.Black, null, outline);
            dc.Pop();
        }

        var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();

        var ink = ImageProcessor.Binarize(ImageProcessor.Scan(target), 128, false);
        return ImageProcessor.ToGlyph(character, ink, m.Width, m.Height, false);
    }

    /// <summary>
    /// The character's real outline from the font, placed on the glyph cell the same way <see cref="Rasterize"/> places it.
    /// Returns null when the font has no such character, and an empty array for a blank character.
    /// </summary>
    public static VectorElement[]? Vectorize(GlyphTypeface typeface, char character, FontMetrics m)
    {
        if (!typeface.CharacterToGlyphMap.TryGetValue(character, out ushort index))
        {
            return null;
        }

        double emSize = EmPixels(typeface, m);
        var source = SourceMetricsOf(typeface, character, m)!;
        double advance = source.Advance;
        var flat = typeface.GetGlyphOutline(index, emSize, emSize).GetFlattenedPathGeometry(0.05, ToleranceType.Absolute);

        var contours = new List<Point[]>();
        foreach (var figure in flat.Figures)
        {
            var points = new List<Point> { figure.StartPoint };
            foreach (var segment in figure.Segments)
            {
                if (segment is PolyLineSegment poly)
                {
                    points.AddRange(poly.Points);
                }
                else if (segment is LineSegment line)
                {
                    points.Add(line.Point);
                }
            }

            contours.Add(points.Select(p => new Point(source.OriginX + p.X, m.Baseline + p.Y)).ToArray());
        }

        // The font's outline is exact data, so it may extend past the cell (tall nikud and cantillation marks).
        var region = VectorElement.Region(contours).WithAllowOverflow(true);
        return region.Contours.Count == 0 ? [] : [region];
    }

    /// <summary>The character's origin and advance on the canvas, or null when the font lacks it.</summary>
    public static SourceMetrics? SourceMetricsOf(GlyphTypeface typeface, char character, FontMetrics m)
    {
        if (!typeface.CharacterToGlyphMap.TryGetValue(character, out ushort index))
        {
            return null;
        }

        double advance = typeface.AdvanceWidths[index] * EmPixels(typeface, m);
        return new SourceMetrics((m.Width - advance) / 2.0, advance);
    }

    /// <summary>Canvas pixels per em, so the base font's cap height lands on the canvas cap line.</summary>
    public static double EmPixels(GlyphTypeface typeface, FontMetrics m)
    {
        double capsHeight = typeface.CapsHeight > 0 ? typeface.CapsHeight : 0.7;
        return (m.Baseline - m.CapTop) / capsHeight;
    }
}
