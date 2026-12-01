using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FontMaker.Models;
using FontMaker.Services;

namespace FontMaker.Controls;

/// <summary>Pointer input in glyph cell units. <see cref="PxToCell"/> is one screen pixel in cell units.</summary>
public readonly record struct CanvasPointer(Point Cell, double PxToCell, bool Erase, bool Shift);

/// <summary>Vector editing surface. Draws the glyph's elements, guides, and the selection box.</summary>
public sealed class GlyphCanvas : FrameworkElement
{
    private const double Pad = 40;
    private const double OverflowMarginCells = 6;
    private const double HandleHalf = 4;
    private const double KnobRadius = 5;
    private const double RotateOffsetPx = 24;

    private static readonly Brush PaperBrush = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Brush OutsideBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xEC)));
    private static readonly Brush InkBrush = Frozen(new SolidColorBrush(Colors.Black));
    private static readonly Brush IncludedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x3E)));
    private static readonly Brush ExcludedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD9, 0x53, 0x4F)));
    private static readonly Brush SelectionBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xB0)));
    private static readonly Brush RotateBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)));
    private static readonly Brush HandleFill = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Pen PaperBorderPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99))), 1));
    private static readonly Pen GridPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE4))), 1));
    private static readonly Pen CapPen = GuidePen(Color.FromRgb(0x2B, 0x6C, 0xB0));
    private static readonly Pen XHeightPen = GuidePen(Color.FromRgb(0x2E, 0x8B, 0x57));
    private static readonly Pen MiddlePen = GuidePen(Color.FromRgb(0xE0, 0xB0, 0x00));
    private static readonly Pen BaselinePen = GuidePen(Color.FromRgb(0xC0, 0x39, 0x2B));
    private static readonly Pen UpperDiacriticPen = GuidePen(Color.FromRgb(0xF5, 0x7C, 0x00));
    private static readonly Pen LowerDiacriticPen = GuidePen(Color.FromRgb(0x8E, 0x44, 0xAD));
    private static readonly Pen SelectionPen = Frozen(new Pen(SelectionBrush, 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) });
    private static readonly Pen SelectionSolidPen = Frozen(new Pen(SelectionBrush, 1));
    private static readonly Pen HandlePen = Frozen(new Pen(SelectionBrush, 1));

    private bool _dragging;
    private bool _erase;

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(Models.Glyph), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RevisionProperty = DependencyProperty.Register(
        nameof(Revision), typeof(int), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapTopProperty = DependencyProperty.Register(
        nameof(CapTop), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty XHeightTopProperty = DependencyProperty.Register(
        nameof(XHeightTop), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MiddleTopProperty = DependencyProperty.Register(
        nameof(MiddleTop), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(19.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineProperty = DependencyProperty.Register(
        nameof(Baseline), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(26.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UpperDiacriticTopProperty = DependencyProperty.Register(
        nameof(UpperDiacriticTop), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LowerDiacriticTopProperty = DependencyProperty.Register(
        nameof(LowerDiacriticTop), typeof(double), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(29.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(
        nameof(Selection), typeof(SelectionFrame), typeof(GlyphCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Fires when a mouse button goes down on the glyph.</summary>
    public event Action<CanvasPointer>? PointerPressed;

    /// <summary>Fires while the pointer moves with a button held.</summary>
    public event Action<CanvasPointer>? PointerMoved;

    /// <summary>Fires when the held button is released or capture is lost.</summary>
    public event Action? PointerReleased;

    public Models.Glyph? Glyph
    {
        get => (Models.Glyph?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public double Zoom
    {
        get => (double)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    public int Revision
    {
        get => (int)GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public double CapTop
    {
        get => (double)GetValue(CapTopProperty);
        set => SetValue(CapTopProperty, value);
    }

    public double XHeightTop
    {
        get => (double)GetValue(XHeightTopProperty);
        set => SetValue(XHeightTopProperty, value);
    }

    public double MiddleTop
    {
        get => (double)GetValue(MiddleTopProperty);
        set => SetValue(MiddleTopProperty, value);
    }

    public double Baseline
    {
        get => (double)GetValue(BaselineProperty);
        set => SetValue(BaselineProperty, value);
    }

    public double UpperDiacriticTop
    {
        get => (double)GetValue(UpperDiacriticTopProperty);
        set => SetValue(UpperDiacriticTopProperty, value);
    }

    public double LowerDiacriticTop
    {
        get => (double)GetValue(LowerDiacriticTopProperty);
        set => SetValue(LowerDiacriticTopProperty, value);
    }

    public SelectionFrame? Selection
    {
        get => (SelectionFrame?)GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Glyph is null)
        {
            return new Size(2 * Pad, 2 * Pad);
        }

        var view = ViewRect(Glyph);
        return new Size(view.Width * Zoom + 2 * Pad, view.Height * Zoom + 2 * Pad);
    }

    protected override void OnRender(DrawingContext dc)
    {
        // A transparent fill makes the whole control hit-testable, including the padding around the glyph.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        var glyph = Glyph;
        if (glyph is null)
        {
            return;
        }

        var view = ViewRect(glyph);
        dc.DrawRectangle(OutsideBrush, null, new Rect(ToScreen(view.TopLeft), ToScreen(view.BottomRight)));

        var paper = new Rect(ToScreen(new Point(0, 0)), ToScreen(new Point(glyph.Width, glyph.Height)));
        dc.DrawRectangle(PaperBrush, PaperBorderPen, paper);

        if (Zoom >= 8)
        {
            for (int x = 1; x < glyph.Width; x++)
            {
                dc.DrawLine(GridPen, ToScreen(new Point(x, 0)), ToScreen(new Point(x, glyph.Height)));
            }

            for (int y = 1; y < glyph.Height; y++)
            {
                dc.DrawLine(GridPen, ToScreen(new Point(0, y)), ToScreen(new Point(glyph.Width, y)));
            }
        }

        var cellClip = new RectangleGeometry(new Rect(0, 0, glyph.Width, glyph.Height));
        var outsideClip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(view), cellClip);
        cellClip.Freeze();
        outsideClip.Freeze();

        dc.PushTransform(new MatrixTransform(Zoom, 0, 0, Zoom, Pad - view.X * Zoom, Pad - view.Y * Zoom));
        dc.PushClip(new RectangleGeometry(view));
        foreach (var element in glyph.Elements)
        {
            DrawElementWithState(dc, element, cellClip, outsideClip);
        }

        dc.Pop();
        dc.Pop();

        DrawGuide(dc, CapTop, CapPen, view);
        DrawGuide(dc, XHeightTop, XHeightPen, view);
        DrawGuide(dc, MiddleTop, MiddlePen, view);
        DrawGuide(dc, Baseline, BaselinePen, view);
        DrawGuide(dc, UpperDiacriticTop, UpperDiacriticPen, view);
        DrawGuide(dc, LowerDiacriticTop, LowerDiacriticPen, view);

        if (Selection is { } frame)
        {
            DrawSelection(dc, frame);
        }
    }

    /// <summary>Ink inside the canvas is black. Ink outside it is green when the element is allowed to overflow (exported) and red when it is not. Erase strokes only paint inside the cell.</summary>
    private static void DrawElementWithState(DrawingContext dc, VectorElement element, Geometry cellClip, Geometry outsideClip)
    {
        if (element.Kind == VectorKind.Erase)
        {
            dc.PushClip(cellClip);
            DrawElement(dc, element, PaperBrush);
            dc.Pop();
            return;
        }

        dc.PushClip(cellClip);
        DrawElement(dc, element, InkBrush);
        dc.Pop();

        dc.PushClip(outsideClip);
        DrawElement(dc, element, element.AllowOverflow ? IncludedBrush : ExcludedBrush);
        dc.Pop();
    }

    private static void DrawElement(DrawingContext dc, VectorElement element, Brush inkBrush)
    {
        var geometry = new PathGeometry
        {
            FillRule = element.Kind == VectorKind.Fill ? FillRule.EvenOdd : FillRule.Nonzero
        };

        bool closeFigures = element.Kind == VectorKind.Fill || element.Closed;
        foreach (var contour in element.Contours)
        {
            if (contour.Length == 0)
            {
                continue;
            }

            var figure = new PathFigure
            {
                StartPoint = contour[0],
                IsClosed = closeFigures,
                IsFilled = element.Kind == VectorKind.Fill
            };
            figure.Segments.Add(new PolyLineSegment(contour.Skip(1), true));
            geometry.Figures.Add(figure);
        }

        geometry.Freeze();

        if (element.Kind == VectorKind.Fill)
        {
            dc.DrawGeometry(inkBrush, null, geometry);
            return;
        }

        var pen = element.Square
            ? new Pen(inkBrush, Math.Max(element.Width, 0.01)) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Miter }
            : new Pen(inkBrush, Math.Max(element.Width, 0.01))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
        dc.DrawGeometry(null, pen, geometry);
    }

    private void DrawGuide(DrawingContext dc, double cell, Pen pen, Rect view)
    {
        dc.DrawLine(pen, ToScreen(new Point(view.Left, cell)), ToScreen(new Point(view.Right, cell)));
    }

    private void DrawSelection(DrawingContext dc, SelectionFrame frame)
    {
        var corners = frame.Corners.Select(ToScreen).ToArray();
        for (int i = 0; i < corners.Length; i++)
        {
            dc.DrawLine(SelectionPen, corners[i], corners[(i + 1) % corners.Length]);
        }

        var top = ToScreen(frame.GetHandle(HandleKind.Top));
        var knob = ToScreen(frame.RotateHandle(RotateOffsetPx / Zoom));
        dc.DrawLine(SelectionSolidPen, top, knob);
        dc.DrawEllipse(RotateBrush, HandlePen, knob, KnobRadius, KnobRadius);

        foreach (var kind in new[]
                 {
                     HandleKind.TopLeft, HandleKind.Top, HandleKind.TopRight, HandleKind.Right,
                     HandleKind.BottomRight, HandleKind.Bottom, HandleKind.BottomLeft, HandleKind.Left
                 })
        {
            var p = ToScreen(frame.GetHandle(kind));
            dc.DrawRectangle(HandleFill, HandlePen, new Rect(p.X - HandleHalf, p.Y - HandleHalf, 2 * HandleHalf, 2 * HandleHalf));
        }
    }

    /// <summary>The visible area in cell units: the glyph cell plus margins for overflow and the diacritic lines.</summary>
    private Rect ViewRect(Models.Glyph glyph)
    {
        double top = Math.Min(-OverflowMarginCells, UpperDiacriticTop - 2);
        double bottom = Math.Max(glyph.Height + OverflowMarginCells, LowerDiacriticTop + 2);
        return new Rect(-OverflowMarginCells, top, glyph.Width + 2 * OverflowMarginCells, bottom - top);
    }

    private Rect CurrentView() => Glyph is null ? new Rect(0, 0, 0, 0) : ViewRect(Glyph);

    private Point ToScreen(Point cell)
    {
        var view = CurrentView();
        return new(Pad + (cell.X - view.X) * Zoom, Pad + (cell.Y - view.Y) * Zoom);
    }

    private Point ToCell(Point screen)
    {
        var view = CurrentView();
        return new(view.X + (screen.X - Pad) / Zoom, view.Y + (screen.Y - Pad) / Zoom);
    }

    private CanvasPointer CreatePointer(Point screen, bool erase) =>
        new(ToCell(screen), 1.0 / Zoom, erase, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        BeginPointer(e, erase: false);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        BeginPointer(e, erase: true);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndPointer();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        EndPointer();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
        {
            return;
        }

        PointerMoved?.Invoke(CreatePointer(e.GetPosition(this), _erase));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndPointer();
    }

    private void BeginPointer(MouseButtonEventArgs e, bool erase)
    {
        if (Glyph is null)
        {
            return;
        }

        _dragging = true;
        _erase = erase;
        CaptureMouse();
        PointerPressed?.Invoke(CreatePointer(e.GetPosition(this), erase));
        e.Handled = true;
    }

    private void EndPointer()
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        PointerReleased?.Invoke();
    }

    private static Pen GuidePen(Color color) =>
        Frozen(new Pen(Frozen(new SolidColorBrush(color)), 1.2));

    private static T Frozen<T>(T item) where T : Freezable
    {
        item.Freeze();
        return item;
    }
}
