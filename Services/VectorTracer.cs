using System.Text;
using System.Windows;
using System.Windows.Media;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>Converts a pixel grid into exact vector outlines (boundary polygons on pixel edges).</summary>
public static class VectorTracer
{
    public static List<List<Point>> TraceOutlines(Glyph glyph) => TraceOutlines(glyph.Pixels, glyph.Width, glyph.Height);

    /// <summary>Boundary loops of every ink region. Holes come out with opposite winding.</summary>
    public static List<List<Point>> TraceOutlines(bool[] pixels, int width, int height)
    {
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && pixels[y * width + x];

        var outgoing = new Dictionary<(int X, int Y), List<(int X, int Y)>>();

        void AddEdge((int X, int Y) from, (int X, int Y) to)
        {
            if (!outgoing.TryGetValue(from, out var list))
            {
                list = new List<(int X, int Y)>();
                outgoing[from] = list;
            }

            list.Add(to);
        }

        // Edges run clockwise around filled cells, so holes come out with opposite winding.
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (!Ink(x, y))
                {
                    continue;
                }

                if (!Ink(x, y - 1)) AddEdge((x, y), (x + 1, y));
                if (!Ink(x + 1, y)) AddEdge((x + 1, y), (x + 1, y + 1));
                if (!Ink(x, y + 1)) AddEdge((x + 1, y + 1), (x, y + 1));
                if (!Ink(x - 1, y)) AddEdge((x, y + 1), (x, y));
            }
        }

        var loops = new List<List<Point>>();
        while (outgoing.Count > 0)
        {
            var start = outgoing.Keys.First();
            var points = new List<Point>();
            var current = start;
            do
            {
                points.Add(new Point(current.X, current.Y));
                var list = outgoing[current];
                var next = list[^1];
                list.RemoveAt(list.Count - 1);
                if (list.Count == 0)
                {
                    outgoing.Remove(current);
                }

                current = next;
            } while (current != start);

            loops.Add(RemoveCollinear(points));
        }

        return loops;
    }

    public static Geometry BuildGeometry(Glyph glyph)
    {
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        foreach (var loop in TraceOutlines(glyph))
        {
            if (loop.Count < 3)
            {
                continue;
            }

            var figure = new PathFigure { StartPoint = loop[0], IsClosed = true, IsFilled = true };
            for (int i = 1; i < loop.Count; i++)
            {
                figure.Segments.Add(new LineSegment(loop[i], true));
            }

            geometry.Figures.Add(figure);
        }

        geometry.Freeze();
        return geometry;
    }

    public static string BuildSvgPathData(Glyph glyph)
    {
        var sb = new StringBuilder();
        foreach (var loop in TraceOutlines(glyph))
        {
            if (loop.Count < 3)
            {
                continue;
            }

            sb.Append('M').Append((int)loop[0].X).Append(' ').Append((int)loop[0].Y);
            for (int i = 1; i < loop.Count; i++)
            {
                sb.Append('L').Append((int)loop[i].X).Append(' ').Append((int)loop[i].Y);
            }

            sb.Append('Z');
        }

        return sb.ToString();
    }

    private static List<Point> RemoveCollinear(List<Point> points)
    {
        var result = new List<Point>(points.Count);
        int n = points.Count;
        for (int i = 0; i < n; i++)
        {
            var prev = points[(i - 1 + n) % n];
            var cur = points[i];
            var next = points[(i + 1) % n];
            double cross = (cur.X - prev.X) * (next.Y - cur.Y) - (cur.Y - prev.Y) * (next.X - cur.X);
            if (Math.Abs(cross) > 1e-9)
            {
                result.Add(cur);
            }
        }

        return result;
    }
}
