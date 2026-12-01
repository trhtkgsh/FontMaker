using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>
/// Turns a pixel mask into smooth outlines. The mask is upscaled, blurred and thresholded so the pixel staircase
/// is rounded off, then the boundary is traced and smoothed. Returned points are in mask pixel units.
/// </summary>
public static class MaskOutliner
{
    public static IReadOnlyList<Point[]> Trace(bool[] mask, int width, int height, int scale, int blurRadius)
    {
        int bw = width * scale, bh = height * scale;
        var big = new float[bw * bh];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (!mask[y * width + x])
                {
                    continue;
                }

                for (int dy = 0; dy < scale; dy++)
                {
                    for (int dx = 0; dx < scale; dx++)
                    {
                        big[(y * scale + dy) * bw + x * scale + dx] = 1f;
                    }
                }
            }
        }

        var smooth = BoxBlur(big, bw, bh, blurRadius);
        var fine = new bool[bw * bh];
        for (int i = 0; i < fine.Length; i++)
        {
            fine[i] = smooth[i] >= 0.5f;
        }

        var loops = VectorTracer.TraceOutlines(fine, bw, bh).Select(l => l.ToArray());
        var smoothed = VectorSmoother.Smooth(VectorElement.Region(loops)).Contours;
        return smoothed
            .Select(c => c.Select(p => new Point(p.X / scale, p.Y / scale)).ToArray())
            .ToArray();
    }

    /// <summary>
    /// Traces the 50% iso-line of a coverage field (0 = paper, 1 = ink). The field is interpolated onto a finer grid and
    /// marching squares finds the boundary, so the outline follows the gray levels instead of a yes/no pixel mask.
    /// Returned points are in field pixel units; pixel i spans [i, i + 1).
    /// </summary>
    public static IReadOnlyList<Point[]> TraceCoverage(float[] coverage, int width, int height, int scale)
    {
        int bw = width * scale, bh = height * scale;

        // One source pixel of blur removes paper grain on the stroke edges without moving straight edges.
        return TraceField(Blur(Upsample(coverage, width, height, scale), bw, bh, scale, 1), bw, bh, scale);
    }

    /// <summary>Interpolates a coverage field onto a grid <paramref name="scale"/> times finer. Fine point i sits at field coordinate (i + 0.5) / scale.</summary>
    public static float[] Upsample(float[] coverage, int width, int height, int scale)
    {
        int bw = width * scale, bh = height * scale;
        var fine = new float[bw * bh];
        for (int y = 0; y < bh; y++)
        {
            for (int x = 0; x < bw; x++)
            {
                // Pixel centres are at i + 0.5.
                fine[y * bw + x] = SampleBilinear(coverage, width, height, (x + 0.5) / scale - 0.5, (y + 0.5) / scale - 0.5);
            }
        }

        return fine;
    }

    /// <summary>Traces the 50% iso-line of a fine coverage grid made by <see cref="Upsample"/>. Returned points are in source pixel units.</summary>
    public static IReadOnlyList<Point[]> TraceField(float[] fine, int bw, int bh, int scale)
    {
        const float iso = 0.5f;

        // Each grid edge is identified by an id: horizontal edges are even, vertical edges odd.
        var links = new Dictionary<int, List<int>>();
        void Link(int a, int b)
        {
            if (!links.TryGetValue(a, out var la)) links[a] = la = [];
            if (!links.TryGetValue(b, out var lb)) links[b] = lb = [];
            la.Add(b);
            lb.Add(a);
        }

        for (int y = 0; y < bh - 1; y++)
        {
            for (int x = 0; x < bw - 1; x++)
            {
                float tl = fine[y * bw + x], tr = fine[y * bw + x + 1];
                float br = fine[(y + 1) * bw + x + 1], bl = fine[(y + 1) * bw + x];
                int code = (tl >= iso ? 1 : 0) | (tr >= iso ? 2 : 0) | (br >= iso ? 4 : 0) | (bl >= iso ? 8 : 0);
                if (code is 0 or 15)
                {
                    continue;
                }

                int top = 2 * (y * bw + x), bottom = 2 * ((y + 1) * bw + x);
                int left = 2 * (y * bw + x) + 1, right = 2 * (y * bw + x + 1) + 1;
                bool centreInk = (tl + tr + br + bl) / 4 >= iso;
                switch (code)
                {
                    case 1: case 14: Link(top, left); break;
                    case 2: case 13: Link(top, right); break;
                    case 4: case 11: Link(right, bottom); break;
                    case 8: case 7: Link(bottom, left); break;
                    case 3: case 12: Link(left, right); break;
                    case 6: case 9: Link(top, bottom); break;
                    // Diagonal corners: the centre decides whether the two ink corners join.
                    case 5:
                        if (centreInk) { Link(top, right); Link(bottom, left); }
                        else { Link(top, left); Link(right, bottom); }
                        break;
                    case 10:
                        if (centreInk) { Link(top, left); Link(right, bottom); }
                        else { Link(top, right); Link(bottom, left); }
                        break;
                }
            }
        }

        var visited = new HashSet<int>();
        var loops = new List<Point[]>();
        foreach (int start in links.Keys)
        {
            if (visited.Contains(start))
            {
                continue;
            }

            var loop = new List<Point>();
            int prev = -1, current = start;
            while (visited.Add(current))
            {
                loop.Add(EdgeCrossing(fine, bw, current, iso));
                var next = links[current];
                if (next.Count < 2)
                {
                    break;
                }

                int following = next[0] == prev ? next[1] : next[0];
                prev = current;
                current = following;
            }

            if (loop.Count >= 3)
            {
                loops.Add(loop.ToArray());
            }
        }

        // Ink is kept on the same side of every loop, so a counter winds opposite to its outer contour and stays empty under the nonzero fill.
        for (int i = 0; i < loops.Count; i++)
        {
            if (!InkOnProbeSide(loops[i], fine, bw, bh, iso))
            {
                Array.Reverse(loops[i]);
            }
        }

        var smoothed = VectorSmoother.Smooth(VectorElement.Region(loops)).Contours;
        return smoothed
            .Select(c => c.Select(p => new Point((p.X + 0.5) / scale, (p.Y + 0.5) / scale)).ToArray())
            .ToArray();
    }

    /// <summary>True when the ink lies on the fixed probe side (a right-hand normal of the first segment) of the loop.</summary>
    private static bool InkOnProbeSide(Point[] loop, float[] fine, int bw, int bh, float iso)
    {
        var d = loop[1] - loop[0];
        double len = d.Length;
        if (len == 0)
        {
            return true;
        }

        var mid = loop[0] + d / 2;
        var normal = new Vector(d.Y, -d.X) / len;
        var probe = mid + normal;
        return SampleBilinear(fine, bw, bh, probe.X + 0.5, probe.Y + 0.5) >= iso;
    }

    /// <summary>Point where the iso-line crosses a grid edge, in fine-grid units.</summary>
    private static Point EdgeCrossing(float[] fine, int bw, int edge, float iso)
    {
        int cell = edge >> 1;
        int x = cell % bw, y = cell / bw;
        if ((edge & 1) == 0)
        {
            float v0 = fine[cell], v1 = fine[cell + 1];
            return new Point(x + (iso - v0) / (v1 - v0), y);
        }

        float a = fine[cell], b = fine[cell + bw];
        return new Point(x, y + (iso - a) / (b - a));
    }

    /// <summary>Bilinear sample of a field at continuous coordinates where pixel centres are at i + 0.5. Outside the field is paper.</summary>
    private static float SampleBilinear(float[] field, int width, int height, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        double top = At(field, width, height, x0, y0) * (1 - fx) + At(field, width, height, x0 + 1, y0) * fx;
        double bottom = At(field, width, height, x0, y0 + 1) * (1 - fx) + At(field, width, height, x0 + 1, y0 + 1) * fx;
        return (float)(top * (1 - fy) + bottom * fy);
    }

    private static float At(float[] field, int width, int height, int x, int y)
    {
        return x < 0 || y < 0 || x >= width || y >= height ? 0f : field[y * width + x];
    }


    /// <summary>
    /// Averages each point over a square window of +/- <paramref name="radius"/> points, <paramref name="passes"/> times.
    /// Three passes are close to a Gaussian blur, which rounds off edge noise evenly in every direction. Outside the field is paper.
    /// </summary>
    public static float[] Blur(float[] source, int width, int height, int radius, int passes)
    {
        var current = source;
        var line = new float[Math.Max(width, height)];
        for (int pass = 0; pass < passes; pass++)
        {
            var result = new float[current.Length];
            for (int y = 0; y < height; y++)
            {
                Array.Copy(current, y * width, line, 0, width);
                BlurLine(line, width, radius, result, y * width, 1);
            }

            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    line[y] = result[y * width + x];
                }

                BlurLine(line, height, radius, result, x, width);
            }

            current = result;
        }

        return current;
    }

    /// <summary>Running-sum box filter of one row or column, written to <paramref name="target"/> starting at <paramref name="offset"/> in steps of <paramref name="step"/>.</summary>
    private static void BlurLine(float[] line, int length, int radius, float[] target, int offset, int step)
    {
        float window = 2 * radius + 1;
        double sum = 0;
        for (int i = 0; i < Math.Min(radius, length); i++)
        {
            sum += line[i];
        }

        for (int i = 0; i < length; i++)
        {
            if (i + radius < length)
            {
                sum += line[i + radius];
            }

            if (i - radius - 1 >= 0)
            {
                sum -= line[i - radius - 1];
            }

            target[offset + i * step] = (float)(sum / window);
        }
    }

    /// <summary>Averages each pixel over a square window of +/- <paramref name="radius"/> pixels.</summary>
    private static float[] BoxBlur(float[] source, int width, int height, int radius)
    {
        var result = new float[source.Length];
        float area = (2 * radius + 1) * (2 * radius + 1);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float sum = 0;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= height)
                    {
                        continue;
                    }

                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int nx = x + dx;
                        if (nx >= 0 && nx < width)
                        {
                            sum += source[ny * width + nx];
                        }
                    }
                }

                result[y * width + x] = sum / area;
            }
        }

        return result;
    }
}
