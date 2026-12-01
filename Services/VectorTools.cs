using System.Windows;
using System.Windows.Media;

namespace FontMaker.Services;

public enum HandleKind
{
    None,
    Move,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
    Rotate
}

/// <summary>Builds outline points for the drawing tools, in cell units.</summary>
public static class VectorTools
{
    public static Point[] Line(Point a, Point b) => new[] { a, b };

    public static Point[] Rectangle(Point a, Point b)
    {
        double x0 = Math.Min(a.X, b.X), x1 = Math.Max(a.X, b.X);
        double y0 = Math.Min(a.Y, b.Y), y1 = Math.Max(a.Y, b.Y);
        return new[] { new Point(x0, y0), new Point(x1, y0), new Point(x1, y1), new Point(x0, y1) };
    }

    public static Point[] Ellipse(Point a, Point b)
    {
        const int steps = 48;
        double cx = (a.X + b.X) / 2, cy = (a.Y + b.Y) / 2;
        double rx = Math.Abs(b.X - a.X) / 2, ry = Math.Abs(b.Y - a.Y) / 2;
        var points = new Point[steps];
        for (int i = 0; i < steps; i++)
        {
            double t = 2 * Math.PI * i / steps;
            points[i] = new Point(cx + rx * Math.Cos(t), cy + ry * Math.Sin(t));
        }

        return points;
    }
}

/// <summary>
/// Oriented box around the selected elements. Corners are TopLeft, TopRight, BottomRight, BottomLeft in world (cell) space.
/// Every edit is an affine matrix, so the same matrix is applied to the elements and to the corners.
/// </summary>
public sealed class SelectionFrame
{
    private const double MinScale = 0.05;

    public SelectionFrame(Point[] corners)
    {
        Corners = corners;
    }

    public Point[] Corners { get; }

    public Point Center => new((Corners[0].X + Corners[2].X) / 2, (Corners[0].Y + Corners[2].Y) / 2);

    private Vector AxisX
    {
        get
        {
            var v = Corners[1] - Corners[0];
            return v.Length < 1e-9 ? new Vector(1, 0) : v / v.Length;
        }
    }

    private Vector AxisY
    {
        get
        {
            var v = Corners[3] - Corners[0];
            return v.Length < 1e-9 ? new Vector(0, 1) : v / v.Length;
        }
    }

    public static SelectionFrame FromBounds(Rect r) => new(new[]
    {
        new Point(r.Left, r.Top),
        new Point(r.Right, r.Top),
        new Point(r.Right, r.Bottom),
        new Point(r.Left, r.Bottom)
    });

    public Point GetHandle(HandleKind kind)
    {
        Point Mid(int i, int j) => new((Corners[i].X + Corners[j].X) / 2, (Corners[i].Y + Corners[j].Y) / 2);
        return kind switch
        {
            HandleKind.TopLeft => Corners[0],
            HandleKind.TopRight => Corners[1],
            HandleKind.BottomRight => Corners[2],
            HandleKind.BottomLeft => Corners[3],
            HandleKind.Top => Mid(0, 1),
            HandleKind.Right => Mid(1, 2),
            HandleKind.Bottom => Mid(2, 3),
            HandleKind.Left => Mid(3, 0),
            _ => Center
        };
    }

    /// <summary>Rotate handle sits above the top edge. The offset is in cell units.</summary>
    public Point RotateHandle(double offset)
    {
        var top = GetHandle(HandleKind.Top);
        var up = AxisY * -1;
        return top + up * offset;
    }

    /// <summary>
    /// Finds the handle under <paramref name="p"/>. <paramref name="pxToCell"/> is one screen pixel in cell units,
    /// so handles keep the same size on screen at any zoom.
    /// </summary>
    public HandleKind HitTest(Point p, double pxToCell)
    {
        double radius = 9 * pxToCell;
        if ((p - RotateHandle(24 * pxToCell)).Length <= radius)
        {
            return HandleKind.Rotate;
        }

        foreach (var kind in new[]
                 {
                     HandleKind.TopLeft, HandleKind.TopRight, HandleKind.BottomRight, HandleKind.BottomLeft,
                     HandleKind.Top, HandleKind.Right, HandleKind.Bottom, HandleKind.Left
                 })
        {
            if ((p - GetHandle(kind)).Length <= radius)
            {
                return kind;
            }
        }

        return IsInside(p) ? HandleKind.Move : HandleKind.None;
    }

    public bool IsInside(Point p)
    {
        var local = ToLocal(p);
        return local.X >= 0 && local.Y >= 0 && local.X <= Width && local.Y <= Height;
    }

    public double Width => (Corners[1] - Corners[0]).Length;

    public double Height => (Corners[3] - Corners[0]).Length;

    private Vector ToLocal(Point p)
    {
        var d = p - Corners[0];
        return new Vector(d * AxisX, d * AxisY);
    }

    public static Matrix MoveMatrix(Vector delta) => new(1, 0, 0, 1, delta.X, delta.Y);

    public Matrix RotateMatrix(double degrees)
    {
        var c = Center;
        return new RotateTransform(degrees, c.X, c.Y).Value;
    }

    /// <summary>
    /// Scales the box from the side opposite to <paramref name="handle"/>, so the dragged handle follows <paramref name="pointer"/>.
    /// Corners scale freely per axis. With <paramref name="uniform"/> (Shift) both axes use one factor.
    /// </summary>
    public Matrix ScaleMatrix(HandleKind handle, Point pointer, bool uniform)
    {
        var axisX = AxisX;
        var axisY = AxisY;
        Point anchor = handle switch
        {
            HandleKind.TopLeft => GetHandle(HandleKind.BottomRight),
            HandleKind.TopRight => GetHandle(HandleKind.BottomLeft),
            HandleKind.BottomRight => GetHandle(HandleKind.TopLeft),
            HandleKind.BottomLeft => GetHandle(HandleKind.TopRight),
            HandleKind.Top => GetHandle(HandleKind.Bottom),
            HandleKind.Bottom => GetHandle(HandleKind.Top),
            HandleKind.Left => GetHandle(HandleKind.Right),
            HandleKind.Right => GetHandle(HandleKind.Left),
            _ => Center
        };

        bool affectsX = handle is HandleKind.TopLeft or HandleKind.TopRight or HandleKind.BottomRight or HandleKind.BottomLeft
            or HandleKind.Left or HandleKind.Right;
        bool affectsY = handle is HandleKind.TopLeft or HandleKind.TopRight or HandleKind.BottomRight or HandleKind.BottomLeft
            or HandleKind.Top or HandleKind.Bottom;

        var origin = GetHandle(handle) - anchor;
        var target = pointer - anchor;
        double ox = origin * axisX, oy = origin * axisY;
        double tx = target * axisX, ty = target * axisY;

        double sx = affectsX && Math.Abs(ox) > 1e-6 ? Math.Max(MinScale, tx / ox) : 1;
        double sy = affectsY && Math.Abs(oy) > 1e-6 ? Math.Max(MinScale, ty / oy) : 1;
        if (uniform && affectsX && affectsY)
        {
            sx = sy = (sx + sy) / 2;
        }

        // Linear part L = sx * ex*ex^T + sy * ey*ey^T, applied around the anchor.
        double m11 = sx * axisX.X * axisX.X + sy * axisY.X * axisY.X;
        double m12 = sx * axisX.X * axisX.Y + sy * axisY.X * axisY.Y;
        double m22 = sx * axisX.Y * axisX.Y + sy * axisY.Y * axisY.Y;
        double offX = anchor.X - (anchor.X * m11 + anchor.Y * m12);
        double offY = anchor.Y - (anchor.X * m12 + anchor.Y * m22);
        return new Matrix(m11, m12, m12, m22, offX, offY);
    }

    public SelectionFrame Transform(Matrix matrix) =>
        new(Corners.Select(c => matrix.Transform(c)).ToArray());
}
