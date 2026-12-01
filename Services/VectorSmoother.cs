using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>
/// Smooths strokes without making straight lines wavy. Points are first simplified (Douglas-Peucker), which removes
/// mouse jitter and leaves a straight line as just its two ends. Then only gentle bends are rounded; sharp corners stay sharp.
/// </summary>
public static class VectorSmoother
{
    private const double SimplifyTolerance = 0.35;
    private const double CornerDegrees = 45;
    private const int RoundingPasses = 2;

    /// <summary>Returns a copy of the element with smoothed contours. Keeps its kind, width and brush shape.</summary>
    public static VectorElement Smooth(VectorElement element) => Smooth(element, RoundingPasses, SimplifyTolerance);

    /// <summary>
    /// Smoothing for outlines that are already accurate (traced photos): <paramref name="tolerance"/> is how far, in the
    /// element's units, a simplified line may move away from the original points. Each rounding pass rounds every gentle bend once more.
    /// </summary>
    public static VectorElement Smooth(VectorElement element, int roundingPasses, double tolerance) =>
        element.WithContours(element.Contours.Select(c => Smooth(c, element.Closed, roundingPasses, tolerance)));

    private static Point[] Smooth(Point[] points, bool closed, int roundingPasses, double tolerance)
    {
        if (points.Length < 3)
        {
            return points;
        }

        var simple = Simplify(points, closed, tolerance);
        if (closed && simple.Length < 3)
        {
            return points;
        }

        for (int i = 0; i < roundingPasses; i++)
        {
            simple = Round(simple, closed);
        }

        return simple;
    }

    private static Point[] Simplify(Point[] points, bool closed, double tolerance)
    {
        if (!closed)
        {
            var mask = new bool[points.Length];
            mask[0] = mask[^1] = true;
            Mark(points, 0, points.Length - 1, mask, tolerance);
            return Pick(points, mask);
        }

        // A closed loop is split at the point farthest from the first one, so each half has fixed ends.
        int n = points.Length;
        var ring = new Point[n + 1];
        Array.Copy(points, ring, n);
        ring[n] = points[0];

        int far = 1;
        double farthest = -1;
        for (int i = 1; i < n; i++)
        {
            double d = (points[i] - points[0]).LengthSquared;
            if (d > farthest)
            {
                farthest = d;
                far = i;
            }
        }

        var ringMask = new bool[n + 1];
        ringMask[0] = ringMask[far] = ringMask[n] = true;
        Mark(ring, 0, far, ringMask, tolerance);
        Mark(ring, far, n, ringMask, tolerance);
        return Pick(points, ringMask[..n]);
    }

    private static void Mark(Point[] p, int first, int last, bool[] keep, double tolerance)
    {
        if (last - first < 2)
        {
            return;
        }

        double worst = -1;
        int at = -1;
        for (int i = first + 1; i < last; i++)
        {
            double d = DistanceToSegment(p[i], p[first], p[last]);
            if (d > worst)
            {
                worst = d;
                at = i;
            }
        }

        if (worst > tolerance)
        {
            keep[at] = true;
            Mark(p, first, at, keep, tolerance);
            Mark(p, at, last, keep, tolerance);
        }
    }

    private static Point[] Round(Point[] p, bool closed)
    {
        int n = p.Length;
        var result = new List<Point>(n * 2);
        for (int i = 0; i < n; i++)
        {
            bool isEnd = !closed && (i == 0 || i == n - 1);
            if (isEnd)
            {
                result.Add(p[i]);
                continue;
            }

            Point prev = p[(i - 1 + n) % n];
            Point next = p[(i + 1) % n];
            Vector inDir = p[i] - prev;
            Vector outDir = next - p[i];
            bool sharp = inDir.LengthSquared == 0 || outDir.LengthSquared == 0
                || Math.Abs(Vector.AngleBetween(inDir, outDir)) > CornerDegrees;
            if (sharp)
            {
                result.Add(p[i]);
                continue;
            }

            result.Add(Lerp(p[i], prev, 0.25));
            result.Add(Lerp(p[i], next, 0.25));
        }

        return result.ToArray();
    }

    private static Point[] Pick(Point[] points, bool[] mask)
    {
        var result = new List<Point>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            if (mask[i])
            {
                result.Add(points[i]);
            }
        }

        return result.ToArray();
    }

    private static Point Lerp(Point a, Point b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        Vector ab = b - a;
        double len2 = ab.LengthSquared;
        if (len2 == 0)
        {
            return (p - a).Length;
        }

        double t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1);
        return (p - new Point(a.X + ab.X * t, a.Y + ab.Y * t)).Length;
    }
}

