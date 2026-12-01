using FontMaker.Services;

namespace FontMaker.Models;

/// <summary>Where an imported font's glyph origin and advance sit on the canvas, in pixels.</summary>
public sealed record SourceMetrics(double OriginX, double Advance);

/// <summary>
/// A character drawn as vector elements. <see cref="Pixels"/> is always the rasterized result of the elements
/// and is used for alignment checks, previews, and export.
/// </summary>
public sealed class Glyph
{
    private readonly List<VectorElement> _elements = new();

    public Glyph(char character, int width, int height)
    {
        Character = character;
        Width = width;
        Height = height;
        Pixels = new bool[width * height];
    }

    public char Character { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Rasterized result of <see cref="Elements"/>, row-major (y * Width + x).</summary>
    public bool[] Pixels { get; private set; }

    public IReadOnlyList<VectorElement> Elements => _elements;

    /// <summary>Set for characters imported from a font, so export keeps the font's own origin and advance. Null for drawn or sheet glyphs.</summary>
    public SourceMetrics? Source { get; set; }

    public bool IsEmpty => !Array.Exists(Pixels, p => p);

    public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    public bool IsInk(int x, int y) => InBounds(x, y) && Pixels[y * Width + x];

    public void SetElements(IEnumerable<VectorElement> elements)
    {
        _elements.Clear();
        _elements.AddRange(elements);
        Rasterize();
    }

    /// <summary>Replaces the glyph with the outline of a pixel bitmap, stored as filled regions.</summary>
    public void SetPixels(bool[] source)
    {
        var contours = MaskOutliner.Trace(source, Width, Height, 8, 4);
        _elements.Clear();
        if (contours.Count > 0)
        {
            _elements.Add(VectorElement.Region(contours));
        }

        Rasterize();
    }

    public void Rasterize()
    {
        Pixels = VectorRasterizer.Rasterize(_elements, Width, Height);
    }

    public void Resize(int width, int height)
    {
        Width = width;
        Height = height;
        Rasterize();
    }
}
