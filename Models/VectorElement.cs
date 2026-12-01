using System.Windows;
using System.Windows.Media;

namespace FontMaker.Models;

public enum VectorKind
{
    /// <summary>A thick stroke (pen or shape outline) that paints ink.</summary>
    Ink,

    /// <summary>A thick stroke that removes ink.</summary>
    Erase,

    /// <summary>A filled area (even-odd rule over all contours).</summary>
    Fill
}

/// <summary>Immutable vector object of a glyph. Coordinates are in cell units (1 = one pixel).</summary>
public sealed class VectorElement
{
    private VectorElement(VectorKind kind, IReadOnlyList<Point[]> contours, double width, bool closed, bool square, bool allowOverflow)
    {
        Kind = kind;
        Contours = contours;
        Width = width;
        Closed = closed;
        Square = square;
        AllowOverflow = allowOverflow;
    }

    public VectorKind Kind { get; }

    /// <summary>Stroke kinds have one polyline. Fill has one or more closed polygons.</summary>
    public IReadOnlyList<Point[]> Contours { get; }

    /// <summary>Stroke thickness in cell units (ignored for Fill).</summary>
    public double Width { get; }

    /// <summary>Whether a stroke polyline also joins its last point to its first.</summary>
    public bool Closed { get; }

    /// <summary>Strokes with a square brush (pixel mode) instead of a round one.</summary>
    public bool Square { get; }

    /// <summary>
    /// When true, the part of this element outside the editing cell is kept in the final font.
    /// When false, only the part inside the cell is kept.
    /// </summary>
    public bool AllowOverflow { get; }

    public static VectorElement Stroke(Point[] points, double width, bool erase = false, bool closed = false, bool square = false)
    {
        // A single point would not draw a line cap, so it becomes a tiny dot.
        var pts = points.Length == 1 ? new[] { points[0], new Point(points[0].X + 0.01, points[0].Y) } : points;
        return new VectorElement(erase ? VectorKind.Erase : VectorKind.Ink, new[] { pts }, width, closed, square, false);
    }

    public static VectorElement Region(IEnumerable<Point[]> contours) =>
        new(VectorKind.Fill, contours.Where(c => c.Length >= 3).ToArray(), 0, true, false, false);

    /// <summary>Same element kind and style with new contours (used by smoothing).</summary>
    public VectorElement WithContours(IEnumerable<Point[]> contours) =>
        new(Kind, contours.Where(c => c.Length >= (Kind == VectorKind.Fill ? 3 : 2)).ToArray(), Width, Closed, Square, AllowOverflow);

    /// <summary>Same element with the overflow permission changed.</summary>
    public VectorElement WithAllowOverflow(bool allow) =>
        new(Kind, Contours, Width, Closed, Square, allow);

    /// <summary>True when the element's bounds (including stroke width) lie fully inside the cell.</summary>
    public bool IsInside(Rect cell)
    {
        const double eps = 0.01;
        var b = Bounds;
        if (b.IsEmpty)
        {
            return true;
        }

        return b.Left >= cell.Left - eps && b.Top >= cell.Top - eps
            && b.Right <= cell.Right + eps && b.Bottom <= cell.Bottom + eps;
    }

    public bool IsStroke => Kind != VectorKind.Fill;

    /// <summary>Axis-aligned bounds including half of the stroke width.</summary>
    public Rect Bounds
    {
        get
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var contour in Contours)
            {
                foreach (var p in contour)
                {
                    minX = Math.Min(minX, p.X);
                    minY = Math.Min(minY, p.Y);
                    maxX = Math.Max(maxX, p.X);
                    maxY = Math.Max(maxY, p.Y);
                }
            }

            if (minX > maxX)
            {
                return Rect.Empty;
            }

            double pad = IsStroke ? Width / 2 : 0;
            return new Rect(minX - pad, minY - pad, maxX - minX + 2 * pad, maxY - minY + 2 * pad);
        }
    }

    /// <summary>Returns a new element with every point mapped by the matrix. Stroke width is scaled by the matrix size.</summary>
    public VectorElement Transform(Matrix matrix)
    {
        var contours = Contours
            .Select(c => c.Select(p => matrix.Transform(p)).ToArray())
            .ToArray();
        double scale = Math.Sqrt(Math.Abs(matrix.Determinant));
        return new VectorElement(Kind, contours, Width * scale, Closed, Square, AllowOverflow);
    }
}
