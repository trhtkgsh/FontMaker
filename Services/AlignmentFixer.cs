using System.Windows;
using System.Windows.Media;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>Options for <see cref="AlignmentFixer"/>.</summary>
/// <param name="FitLines">Scale the ink so it fits the project lines (cap height, x-height, baseline).</param>
/// <param name="FixProportions">Match the ink's width-to-height ratio to Arial's for the same character.</param>
public sealed record AlignmentOptions(bool FitLines, bool FixProportions);

/// <summary>A project line a glyph can be snapped to.</summary>
public enum GuideLine { Cap, Middle, XHeight, Baseline, UpperDiacritic, LowerDiacritic }

/// <summary>Fixes a glyph so it sits on the project lines and is centered in its cell.
/// Uses the same rules as <see cref="AlignmentChecker"/>, so a fixed glyph passes the check.</summary>
public static class AlignmentFixer
{
    /// <summary>
    /// Transforms the glyph's vectors so the ink sits on the project lines. Returns false when nothing changed.
    /// Works on the vectors, so the glyph stays editable afterwards.
    /// </summary>
    /// <param name="reference">Font glyph used for the proportion reference (its ink width/height ratio). May be null.</param>
    public static bool Apply(Glyph glyph, FontMetrics m, AlignmentOptions options, Glyph? reference)
    {
        if (glyph.Character == ' ' || !GlyphMath.TryGetContentBounds(glyph.Elements, out _))
        {
            return false;
        }

        if (options.FitLines && AlignmentChecker.HasBand(glyph.Character))
        {
            bool stretched = StretchBetween(glyph, m, GuideLine.XHeight, GuideLine.Middle);
            bool centered = CenterHorizontally(glyph, m);
            return stretched || centered;
        }

        AlignmentChecker.GetRules(glyph.Character, m, out int? top, out bool onBaseline);
        var original = glyph.Elements.ToArray();
        var originalPixels = glyph.Pixels.ToArray();

        double refRatio = reference is not null && GlyphMath.TryGetInkBounds(reference, out int rx0, out int ry0, out int rx1, out int ry1)
            ? (double)(rx1 - rx0 + 1) / (ry1 - ry0 + 1)
            : 0;
        bool fit = options.FitLines && top is int && onBaseline;
        bool proportions = options.FixProportions && refRatio > 0;

        // Continuous bounds are mapped in one step, so the result does not depend on the cell size.
        GlyphMath.TryGetContentBounds(original, out Rect box);
        var target = FitMatrix(box.Left, box.Right, box.Top, box.Bottom, glyph.Width, m, top, onBaseline, fit, proportions, refRatio);
        glyph.SetElements(original.Select(e => e.Transform(target)).ToArray());

        if (glyph.Pixels.AsSpan().SequenceEqual(originalPixels))
        {
            glyph.SetElements(original);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Stretches the glyph vertically so its top edge sits on <paramref name="topLine"/> and its bottom edge
    /// on <paramref name="bottomLine"/>. Only the height changes. Returns false when nothing changed.
    /// </summary>
    public static bool StretchBetween(Glyph glyph, FontMetrics m, GuideLine topLine, GuideLine bottomLine)
    {
        int top = LineRow(topLine, m);
        int bottom = LineRow(bottomLine, m);
        if (bottom <= top)
        {
            return false;
        }

        var original = glyph.Elements.ToArray();
        var originalPixels = glyph.Pixels.ToArray();
        if (!GlyphMath.TryGetContentBounds(original, out Rect box))
        {
            return false;
        }

        double sy = (bottom - top) / box.Height;
        var stretch = new Matrix(1, 0, 0, sy, 0, top - sy * box.Top);
        glyph.SetElements(original.Select(e => e.Transform(stretch)).ToArray());
        if (glyph.Pixels.AsSpan().SequenceEqual(originalPixels))
        {
            glyph.SetElements(original);
            return false;
        }

        return true;
    }

    /// <summary>Moves the glyph sideways so its ink is centered horizontally in the cell. Returns false when nothing changed.</summary>
    public static bool CenterHorizontally(Glyph glyph, FontMetrics m)
    {
        if (!GlyphMath.TryGetContentBounds(glyph.Elements, out Rect box))
        {
            return false;
        }

        double dx = (m.Width - (box.Left + box.Right)) / 2.0;
        if (Math.Abs(dx) < 0.01)
        {
            return false;
        }

        var original = glyph.Elements.ToArray();
        var originalPixels = glyph.Pixels.ToArray();
        var shift = new Matrix(1, 0, 0, 1, dx, 0);
        glyph.SetElements(original.Select(e => e.Transform(shift)).ToArray());
        if (glyph.Pixels.AsSpan().SequenceEqual(originalPixels))
        {
            glyph.SetElements(original);
            return false;
        }

        return true;
    }

    /// <summary>Row of the line: the boundary between pixel rows. A top edge sits here; a bottom edge ends just above it.</summary>
    public static int LineRow(GuideLine line, FontMetrics m) => line switch
    {
        GuideLine.Cap => m.CapTop,
        GuideLine.Middle => m.MiddleTop,
        GuideLine.XHeight => m.XHeightTop,
        GuideLine.UpperDiacritic => m.UpperDiacriticTop,
        GuideLine.LowerDiacritic => m.LowerDiacriticTop,
        _ => m.Baseline,
    };

    /// <summary>Maps the continuous ink box (x0..x1, y0..y1) to the target lines and centers it horizontally.</summary>

    private static Matrix FitMatrix(double x0, double x1, double y0, double y1, int cellWidth, FontMetrics m,
        int? top, bool onBaseline, bool fit, bool proportions, double refRatio)
    {
        double hNow = y1 - y0;
        double wNow = x1 - x0;

        double sy = 1;
        double newY0, newY1;
        if (fit)
        {
            sy = (m.Baseline - top!.Value) / hNow;
            newY0 = top.Value;
            newY1 = m.Baseline;
        }
        else if (onBaseline)
        {
            newY0 = m.Baseline - hNow;
            newY1 = m.Baseline;
        }
        else if (top is int t)
        {
            newY0 = t;
            newY1 = t + hNow;
        }
        else
        {
            newY0 = y0;
            newY1 = y1;
        }

        double sx = proportions ? (newY1 - newY0) * refRatio / wNow : sy;
        double maxWidth = cellWidth - 2;
        if (wNow * sx > maxWidth)
        {
            sx = maxWidth / wNow;
        }

        double newX0 = (cellWidth - wNow * sx) / 2;
        return new Matrix(sx, 0, 0, sy, newX0 - sx * x0, newY0 - sy * y0);
    }
}

