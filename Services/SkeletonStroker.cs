using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>
/// Measures and evens out the stroke width of a glyph. The width is estimated from the thinned skeleton, and
/// <see cref="SetWidth"/> grows or shrinks the real outline, so letter shapes and junctions are kept.
/// </summary>
public static class SkeletonStroker
{
    private const int Supersample = 4;

    /// <summary>Empty samples added around the glyph so thinning never touches the border.</summary>
    private const int Pad = 2;

    private static readonly (int Dx, int Dy)[] Neighbors8 =
    {
        (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1)
    };

    /// <summary>
    /// Estimates the stroke width of a glyph in cells: ink area divided by skeleton length.
    /// Returns 0 when the glyph has no ink.
    /// </summary>
    public static double EstimateWidth(Glyph glyph)
    {
        if (!GlyphMath.TryGetInkBounds(glyph, out _, out _, out _, out _))
        {
            return 0;
        }

        bool[] ink = RasterizePadded(glyph, out int w, out int h);
        bool[] skeleton = Thin(ink, w, h);
        double length = SkeletonLength(skeleton, w, h);
        if (length <= 0)
        {
            return 0;
        }

        double area = ink.Count(v => v);
        return area / length / Supersample;
    }

    /// <summary>
    /// Moves the glyph's stroke width toward <paramref name="targetWidth"/> (in cells) by growing or shrinking its
    /// real outline by half the difference on each side. The shape, holes and junctions are kept as drawn.
    /// Returns false when the glyph has no ink or is already at the target.
    /// </summary>
    public static bool SetWidth(Glyph glyph, double targetWidth)
    {
        double current = EstimateWidth(glyph);
        if (current <= 0 || targetWidth <= 0)
        {
            return false;
        }

        int radius = (int)Math.Round((targetWidth - current) / 2 * Supersample);
        if (radius <= 0)
        {
            return false;
        }

        bool[] ink = RasterizePadded(glyph, out int w, out int h);
        bool[] adjusted = GlyphThickener.Dilate(ink, w, h, radius);

        var contours = VectorTracer.TraceOutlines(adjusted, w, h)
            .Select(c => c.Select(p => new Point((p.X - Pad * Supersample) / Supersample, (p.Y - Pad * Supersample) / Supersample)).ToArray())
            .ToList();
        if (contours.Count == 0)
        {
            return false;
        }

        glyph.SetElements(new[] { VectorSmoother.Smooth(VectorElement.Region(contours)) });
        return true;
    }

    /// <summary>
    /// Counts the holes (background areas enclosed by ink) and the short spurs (skeleton branches that end freely
    /// and are shorter than <paramref name="spurLengthCells"/>) of a glyph's drawing.
    /// </summary>
    public static (int Holes, int Spurs) Topology(Glyph glyph, double spurLengthCells)
    {
        bool[] ink = RasterizePadded(glyph, out int w, out int h);
        int holes = CountHoles(ink, w, h);
        bool[] skeleton = Thin(ink, w, h);
        int spurs = ExtractBranches(skeleton, w, h).Count(b => IsSpur(b, w, spurLengthCells * Supersample));
        return (holes, spurs);
    }

    private static bool[] RasterizePadded(Glyph glyph, out int w, out int h)
    {
        int gw = glyph.Width * Supersample;
        int gh = glyph.Height * Supersample;
        bool[] raw = VectorRasterizer.Rasterize(glyph.Elements, glyph.Width, glyph.Height, Supersample);
        w = gw + 2 * Pad;
        h = gh + 2 * Pad;
        var grid = new bool[w * h];
        for (int y = 0; y < gh; y++)
        {
            for (int x = 0; x < gw; x++)
            {
                if (raw[y * gw + x])
                {
                    grid[(y + Pad) * w + x + Pad] = true;
                }
            }
        }

        return grid;
    }

    /// <summary>Zhang-Suen thinning. Reduces every stroke to a one-sample-wide centerline.</summary>
    internal static bool[] Thin(bool[] source, int w, int h)
    {
        var img = (bool[])source.Clone();
        var toClear = new List<int>();
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int step = 0; step < 2; step++)
            {
                toClear.Clear();
                for (int y = 1; y < h - 1; y++)
                {
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        if (!img[i])
                        {
                            continue;
                        }

                        bool p2 = img[i - w], p3 = img[i - w + 1], p4 = img[i + 1], p5 = img[i + w + 1];
                        bool p6 = img[i + w], p7 = img[i + w - 1], p8 = img[i - 1], p9 = img[i - w - 1];
                        int b = Count(p2, p3, p4, p5, p6, p7, p8, p9);
                        if (b < 2 || b > 6 || Transitions(p2, p3, p4, p5, p6, p7, p8, p9) != 1)
                        {
                            continue;
                        }

                        bool removable = step == 0
                            ? !(p2 && p4 && p6) && !(p4 && p6 && p8)
                            : !(p2 && p4 && p8) && !(p2 && p6 && p8);
                        if (removable)
                        {
                            toClear.Add(i);
                        }
                    }
                }

                foreach (int i in toClear)
                {
                    img[i] = false;
                }

                changed |= toClear.Count > 0;
            }
        }

        return img;
    }

    private static int Count(params bool[] values) => values.Count(v => v);

    private static int Transitions(bool p2, bool p3, bool p4, bool p5, bool p6, bool p7, bool p8, bool p9)
    {
        bool[] seq = { p2, p3, p4, p5, p6, p7, p8, p9, p2 };
        int n = 0;
        for (int k = 0; k < 8; k++)
        {
            if (!seq[k] && seq[k + 1])
            {
                n++;
            }
        }

        return n;
    }

    private sealed class Branch
    {
        /// <summary>Sample indices from one end to the other. Junction ends are included.</summary>
        public List<int> Pixels { get; } = new();
        public bool Closed { get; set; }
        public int StartDegree { get; set; }
        public int EndDegree { get; set; }
    }

    private static int Degree(bool[] skeleton, int w, int h, int i)
    {
        int x = i % w, y = i / w, n = 0;
        foreach (var (dx, dy) in Neighbors8)
        {
            int nx = x + dx, ny = y + dy;
            if (nx >= 0 && nx < w && ny >= 0 && ny < h && skeleton[ny * w + nx])
            {
                n++;
            }
        }

        return n;
    }

    private static IEnumerable<int> SkeletonNeighbors(bool[] skeleton, int w, int h, int i)
    {
        int x = i % w, y = i / w;
        foreach (var (dx, dy) in Neighbors8)
        {
            int nx = x + dx, ny = y + dy;
            if (nx >= 0 && nx < w && ny >= 0 && ny < h && skeleton[ny * w + nx])
            {
                yield return ny * w + nx;
            }
        }
    }

    /// <summary>Splits a skeleton into branches between endpoints and junctions. Pure loops become closed branches.</summary>
    private static List<Branch> ExtractBranches(bool[] skeleton, int w, int h)
    {
        int n = w * h;
        var degree = new int[n];
        for (int i = 0; i < n; i++)
        {
            if (skeleton[i])
            {
                degree[i] = Degree(skeleton, w, h, i);
            }
        }

        var visited = new bool[n];
        var branches = new List<Branch>();

        for (int node = 0; node < n; node++)
        {
            if (!skeleton[node] || degree[node] == 2 || degree[node] == 0)
            {
                continue;
            }

            foreach (int first in SkeletonNeighbors(skeleton, w, h, node))
            {
                if (degree[first] != 2)
                {
                    // Two junctions or endpoints touching directly: keep the branch once.
                    if (node < first)
                    {
                        var direct = new Branch { StartDegree = degree[node], EndDegree = degree[first] };
                        direct.Pixels.Add(node);
                        direct.Pixels.Add(first);
                        branches.Add(direct);
                    }

                    continue;
                }

                if (visited[first])
                {
                    continue;
                }

                var branch = new Branch { StartDegree = degree[node] };
                branch.Pixels.Add(node);
                int prev = node, cur = first;
                while (true)
                {
                    if (degree[cur] != 2)
                    {
                        branch.Pixels.Add(cur);
                        branch.EndDegree = degree[cur];
                        branch.Closed = cur == node;
                        break;
                    }

                    visited[cur] = true;
                    branch.Pixels.Add(cur);
                    int next = SkeletonNeighbors(skeleton, w, h, cur).First(nb => nb != prev);
                    prev = cur;
                    cur = next;
                }

                if (branch.Closed)
                {
                    branch.Pixels.RemoveAt(branch.Pixels.Count - 1);
                }

                branches.Add(branch);
            }
        }

        for (int i = 0; i < n; i++)
        {
            if (!skeleton[i] || degree[i] != 2 || visited[i])
            {
                continue;
            }

            var loop = new Branch { Closed = true, StartDegree = 2, EndDegree = 2 };
            int cur = i, prev = -1;
            while (true)
            {
                visited[cur] = true;
                loop.Pixels.Add(cur);
                int next = SkeletonNeighbors(skeleton, w, h, cur).FirstOrDefault(nb => nb != prev && !visited[nb], -1);
                if (next < 0)
                {
                    break;
                }

                prev = cur;
                cur = next;
            }

            branches.Add(loop);
        }

        return branches;
    }

    /// <summary>A spur is a free-ending branch that starts at a junction and is shorter than the limit.</summary>
    private static bool IsSpur(Branch branch, int w, double maxLengthSamples)
    {
        if (branch.Closed)
        {
            return false;
        }

        bool freeEnd = (branch.StartDegree == 1 && branch.EndDegree >= 3) || (branch.EndDegree == 1 && branch.StartDegree >= 3);
        return freeEnd && PathLength(branch.Pixels, w) < maxLengthSamples;
    }

    private static double PathLength(IReadOnlyList<int> pixels, int w)
    {
        double length = 0;
        for (int k = 1; k < pixels.Count; k++)
        {
            int ax = pixels[k - 1] % w, ay = pixels[k - 1] / w;
            int bx = pixels[k] % w, by = pixels[k] / w;
            length += Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        }

        return length;
    }

    private static double SkeletonLength(bool[] skeleton, int w, int h)
    {
        double length = 0;
        for (int i = 0; i < skeleton.Length; i++)
        {
            if (!skeleton[i])
            {
                continue;
            }

            int x = i % w, y = i / w;
            foreach (var (dx, dy) in Neighbors8)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || nx >= w || ny < 0 || ny >= h || !skeleton[ny * w + nx])
                {
                    continue;
                }

                // Count each 8-neighbour link once.
                if (dy > 0 || (dy == 0 && dx > 0))
                {
                    length += dx == 0 || dy == 0 ? 1 : Math.Sqrt(2);
                }
            }
        }

        return length;
    }

    /// <summary>Counts background regions that cannot reach the border (4-connected).</summary>
    private static int CountHoles(bool[] ink, int w, int h)
    {
        var seen = new bool[ink.Length];
        var stack = new Stack<int>();
        int holes = 0;
        for (int start = 0; start < ink.Length; start++)
        {
            if (ink[start] || seen[start])
            {
                continue;
            }

            bool touchesBorder = false;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                int x = i % w, y = i / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
                {
                    touchesBorder = true;
                }

                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || nx >= w || ny < 0 || ny >= h)
                    {
                        continue;
                    }

                    int ni = ny * w + nx;
                    if (!ink[ni] && !seen[ni])
                    {
                        seen[ni] = true;
                        stack.Push(ni);
                    }
                }
            }

            if (!touchesBorder)
            {
                holes++;
            }
        }

        return holes;
    }
}
