namespace FontMaker.Models;

/// <summary>Cell size and line positions (in pixel rows) shared by all glyphs.</summary>
public readonly record struct FontMetrics(int Width, int Height, int CapTop, int XHeightTop, int Baseline, int Spacing)
{
    /// <summary>Yellow helper line halfway between the x-height and the baseline.</summary>
    public int MiddleTop => (XHeightTop + Baseline) / 2;

    /// <summary>Orange line just below the cap line. Upper diacritics (such as the segol's lower dots) rest on it.</summary>
    public int UpperDiacriticTop => CapTop + 2;

    /// <summary>Purple line halfway between the baseline and the bottom of the cell. Lower diacritics hang from it.</summary>
    public int LowerDiacriticTop => (Baseline + Height) / 2;
}

