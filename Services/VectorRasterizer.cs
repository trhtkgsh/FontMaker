using System.Windows;
using System.Windows.Media;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>Turns vector elements into a pixel grid. A pixel is ink when its center is covered.</summary>
public static class VectorRasterizer
{
    private const double EraseMargin = 0.3;

    /// <param name="supersample">Samples per cell. The result is (width*s) x (height*s).</param>
    public static bool[] Rasterize(IEnumerable<VectorElement> elements, int width, int height, int supersample = 1)
    {
        var cell = new Rect(0, 0, width, height);
        return Rasterize(elements, cell, cell, supersample);
    }

    /// <summary>
    /// Rasterizes over an area that may extend past the cell. Elements that do not allow overflow are clipped to the cell.
    /// The result is (area.Width*s) x (area.Height*s), and the area's top-left corner is at index 0.
    /// </summary>
    public static bool[] Rasterize(IEnumerable<VectorElement> elements, Rect area, Rect cell, int supersample = 1)
    {
        int s = supersample;
        int w = (int)area.Width * s;
        int h = (int)area.Height * s;
        var ink = new bool[w * h];
        bool[]? cellMask = null;

        foreach (var source in elements)
        {
            var element = area.Left == 0 && area.Top == 0
                ? source
                : source.Transform(new Matrix(1, 0, 0, 1, -area.Left, -area.Top));

            bool[]? clip = null;
            if (!source.AllowOverflow)
            {
                cellMask ??= CellMask(area, cell, w, h, s);
                clip = cellMask;
            }

            if (element.Kind == VectorKind.Fill)
            {
                FillRegion(element, ink, w, h, s, clip);
            }
            else
            {
                PaintStroke(element, ink, w, h, s, element.Kind != VectorKind.Erase, clip);
            }
        }

        return ink;
    }

    /// <summary>Pixels whose centers lie inside the cell. Used to clip elements that do not allow overflow.</summary>
    private static bool[] CellMask(Rect area, Rect cell, int w, int h, int s)
    {
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            double cy = area.Top + (y + 0.5) / s;
            if (cy < cell.Top || cy > cell.Bottom)
            {
                continue;
            }

            for (int x = 0; x < w; x++)
            {
                double cx = area.Left + (x + 0.5) / s;
                mask[y * w + x] = cx >= cell.Left && cx <= cell.Right;
            }
        }

        return mask;
    }


    /// <summary>Point-in-shape test in cell units. Used for selecting elements with the mouse.</summary>
    public static bool HitTest(VectorElement element, Point p, double tolerance)
    {
        if (element.Kind == VectorKind.Fill)
        {
            return ContainsEvenOdd(element.Contours, p);
        }

        double limit = element.Width / 2 + tolerance;
        foreach (var contour in element.Contours)
        {
            int segments = element.Closed ? contour.Length : contour.Length - 1;
            for (int i = 0; i < Math.Max(segments, 1); i++)
            {
                var a = contour[i];
                var b = contour[(i + 1) % contour.Length];
                if (DistanceSquared(p.X, p.Y, a, b) <= limit * limit)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void FillRegion(VectorElement element, bool[] ink, int w, int h, int s, bool[]? clip)
    {
        var xs = new List<double>();
        double top = element.Contours.SelectMany(c => c).Min(p => p.Y);
        double bottom = element.Contours.SelectMany(c => c).Max(p => p.Y);
        int rowStart = Math.Max(0, (int)Math.Floor(top * s - 0.5));
        int rowEnd = Math.Min(h - 1, (int)Math.Ceiling(bottom * s - 0.5));

        for (int j = rowStart; j <= rowEnd; j++)
        {
            double yc = (j + 0.5) / s;
            xs.Clear();
            foreach (var contour in element.Contours)
            {
                int n = contour.Length;
                for (int i = 0; i < n; i++)
                {
                    var a = contour[i];
                    var b = contour[(i + 1) % n];
                    if ((a.Y <= yc && yc < b.Y) || (b.Y <= yc && yc < a.Y))
                    {
                        xs.Add(a.X + (yc - a.Y) * (b.X - a.X) / (b.Y - a.Y));
                    }
                }
            }

            xs.Sort();
            for (int k = 0; k + 1 < xs.Count; k += 2)
            {
                int i0 = Math.Max(0, (int)Math.Ceiling(xs[k] * s - 0.5));
                int i1 = Math.Min(w - 1, (int)Math.Ceiling(xs[k + 1] * s - 0.5) - 1);
                for (int i = i0; i <= i1; i++)
                {
                    if (clip == null || clip[j * w + i])
                    {
                        ink[j * w + i] = true;
                    }
                }
            }
        }
    }

    private static void PaintStroke(VectorElement element, bool[] ink, int w, int h, int s, bool value, bool[]? clip)
    {
        // Erasing gets a small margin so boundary pixels of traced ink are not left behind as white specks.
        double r = element.Width / 2 + (value ? 0 : EraseMargin);
        foreach (var contour in element.Contours)
        {
            int segments = element.Closed ? contour.Length : contour.Length - 1;
            for (int i = 0; i < Math.Max(segments, 1); i++)
            {
                var a = contour[i];
                var b = contour[(i + 1) % contour.Length];
                int x0 = Math.Max(0, (int)Math.Floor((Math.Min(a.X, b.X) - r) * s - 0.5));
                int x1 = Math.Min(w - 1, (int)Math.Ceiling((Math.Max(a.X, b.X) + r) * s - 0.5));
                int y0 = Math.Max(0, (int)Math.Floor((Math.Min(a.Y, b.Y) - r) * s - 0.5));
                int y1 = Math.Min(h - 1, (int)Math.Ceiling((Math.Max(a.Y, b.Y) + r) * s - 0.5));
                double limit = r * r;
                for (int y = y0; y <= y1; y++)
                {
                    double cy = (y + 0.5) / s;
                    for (int x = x0; x <= x1; x++)
                    {
                        double cx = (x + 0.5) / s;
                        if (element.Square
                                ? SegmentTouchesBox(a, b, cx, cy, r)
                                : DistanceSquared(cx, cy, a, b) <= limit)
                        {
                            if (clip == null || clip[y * w + x])
                            {
                                ink[y * w + x] = value;
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>True when the segment touches the axis-aligned square centered at (cx, cy) with half-size r (Liang-Barsky clipping).</summary>
    private static bool SegmentTouchesBox(Point a, Point b, double cx, double cy, double r)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double t0 = 0, t1 = 1;
        return ClipT(-dx, a.X - (cx - r), ref t0, ref t1)
            && ClipT(dx, cx + r - a.X, ref t0, ref t1)
            && ClipT(-dy, a.Y - (cy - r), ref t0, ref t1)
            && ClipT(dy, cy + r - a.Y, ref t0, ref t1);
    }

    private static bool ClipT(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0)
        {
            return q >= 0;
        }

        double t = q / p;
        if (p < 0)
        {
            if (t > t1) return false;
            t0 = Math.Max(t0, t);
        }
        else
        {
            if (t < t0) return false;
            t1 = Math.Min(t1, t);
        }

        return true;
    }

    private static bool ContainsEvenOdd(IReadOnlyList<Point[]> contours, Point p)
    {
        bool inside = false;
        foreach (var contour in contours)
        {
            int n = contour.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                var a = contour[i];
                var b = contour[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) &&
                    p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                {
                    inside = !inside;
                }
            }
        }

        return inside;
    }

    private static double DistanceSquared(double px, double py, Point a, Point b)
    {
        double vx = b.X - a.X;
        double vy = b.Y - a.Y;
        double len2 = vx * vx + vy * vy;
        double t = len2 <= 0 ? 0 : Math.Clamp(((px - a.X) * vx + (py - a.Y) * vy) / len2, 0, 1);
        double dx = a.X + t * vx - px;
        double dy = a.Y + t * vy - py;
        return dx * dx + dy * dy;
    }
}
