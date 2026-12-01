using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FontMaker.Controls;
using FontMaker.Models;
using FontMaker.Services;

namespace FontMaker.ViewModels;

/// <summary>Vector editing: pen, eraser, shapes, and the Photoshop-style selection box.</summary>
public sealed partial class MainViewModel
{
    /// <summary>Minimum distance in cells between two stroke samples. Smaller moves are skipped to keep the glyph light.</summary>
    private const double MinSampleCells = 0.1;

    /// <summary>Arrow-key step in cells. Shift + arrow moves a whole cell.</summary>
    private const double FineNudgeCells = 0.25;
    private const double CoarseNudgeCells = 1;

    private const double SelectTolerancePx = 6;
    private const double RotateSnapDegrees = 15;

    private enum Gesture
    {
        None,
        Draw,
        Shape,
        Transform
    }

    private Gesture _gesture;
    private GlyphItem? _gItem;
    private VectorElement[] _gBase = Array.Empty<VectorElement>();
    private readonly List<Point> _gPoints = new();
    private bool _gStraightPending;
    private Point _gStart;
    private double _gStartAngle;
    private bool _gErase;
    private bool _gChanged;
    private HandleKind _gHandle;
    private SelectionFrame? _gFrame;
    private int[] _gIndices = Array.Empty<int>();
    private int[] _selectedIndices = Array.Empty<int>();

    [ObservableProperty] private SelectionFrame? _selection;

    /// <summary>When on, pen, eraser and shapes snap to the cells of the glyph, so the drawing is made of whole pixels.</summary>
    [ObservableProperty] private bool _pixelMode;

    partial void OnSelectedGlyphChanged(GlyphItem? value) => RefreshSelection();

    partial void OnToolChanged(EditorTool value) => RefreshSelection();

    /// <summary>The Select tool always works on the whole glyph, so there are no layers: move, scale and rotate affect all content.</summary>
    private void RefreshSelection()
    {
        var item = SelectedGlyph;
        if (Tool != EditorTool.Select || item is null)
        {
            ClearSelection();
            return;
        }

        _selectedIndices = Enumerable.Range(0, item.Glyph.Elements.Count).ToArray();
        Selection = BuildSelectionFrame(item.Glyph.Elements, _selectedIndices);
    }

    private Point Sample(Point cell) =>
        PixelMode ? new Point(Math.Floor(cell.X) + 0.5, Math.Floor(cell.Y) + 0.5) : cell;

    /// <summary>Called by the editor when the pointer goes down on the glyph.</summary>
    public void OnPointerPressed(CanvasPointer p)
    {
        var item = SelectedGlyph;
        if (item is null)
        {
            return;
        }

        Run(() =>
        {
            _gItem = item;
            _gBase = item.Glyph.Elements.ToArray();
            _gStart = Sample(p.Cell);
            _gErase = p.Erase || Tool == EditorTool.Eraser;
            _gChanged = false;
            _gPoints.Clear();
            _gStraightPending = false;

            switch (Tool)
            {
                case EditorTool.Pen:
                case EditorTool.Eraser:
                    _gesture = Gesture.Draw;
                    _gPoints.Add(Sample(p.Cell));
                    ShowDraft(VectorElement.Stroke(_gPoints.ToArray(), PenWidth(), _gErase, square: PixelMode));
                    break;
                case EditorTool.Line:
                case EditorTool.Rectangle:
                case EditorTool.Ellipse:
                    _gesture = Gesture.Shape;
                    break;
                case EditorTool.Select:
                    BeginTransform(p);
                    break;
            }
        });
    }

    /// <summary>Called by the editor while the pointer moves with a button held. The glyph updates on every move.</summary>
    public void OnPointerMoved(CanvasPointer p)
    {
        if (_gesture == Gesture.None)
        {
            return;
        }

        Run(() =>
        {
            switch (_gesture)
            {
                case Gesture.Draw:
                    if (p.Shift)
                    {
                        // Holding Shift previews a straight line from the last freehand point.
                        _gStraightPending = true;
                        var straight = _gPoints.Append(Sample(p.Cell)).ToArray();
                        ShowDraft(VectorElement.Stroke(straight, PenWidth(), _gErase, square: PixelMode));
                    }
                    else if (_gStraightPending || (Sample(p.Cell) - _gPoints[^1]).Length >= MinSampleCells)
                    {
                        // Releasing Shift keeps the straight segment, ending at the pointer, and resumes freehand from there.
                        _gStraightPending = false;
                        _gPoints.Add(Sample(p.Cell));
                        ShowDraft(VectorElement.Stroke(_gPoints.ToArray(), PenWidth(), _gErase, square: PixelMode));
                    }

                    break;
                case Gesture.Shape:
                    ShowDraft(BuildShape(_gStart, Sample(p.Cell), p.Shift));
                    break;
                case Gesture.Transform:
                    UpdateTransform(p);
                    break;
            }
        });
    }

    /// <summary>Called by the editor when the held button is released. Commits one undo step for the whole gesture.</summary>
    public void OnPointerReleased()
    {
        if (_gesture == Gesture.None)
        {
            return;
        }

        var item = _gItem;
        var before = _gBase;
        bool changed = _gChanged;

        _gesture = Gesture.None;
        _gItem = null;
        _gBase = Array.Empty<VectorElement>();
        _gPoints.Clear();
        _gFrame = null;
        _gIndices = Array.Empty<int>();

        if (item is null)
        {
            return;
        }

        Run(() =>
        {
            if (!changed)
            {
                item.Glyph.SetElements(before);
                EditRevision++;
                return;
            }

            PushUndo(item, before);
            item.RefreshOutline();
            Finish($"עודכן התו '{item.Label}'.", refreshAll: false);
        });
    }

    /// <summary>Shows the in-progress gesture on the glyph, so the user sees the result while dragging.</summary>
    private void ShowDraft(VectorElement draft)
    {
        _gItem!.Glyph.SetElements(_gBase.Append(draft));
        _gChanged = true;
        EditRevision++;
    }

    private double PenWidth() => Math.Clamp(BrushSize, 1, MaxBrushSize);

    private VectorElement BuildShape(Point start, Point end, bool constrain)
    {
        double width = PenWidth();
        bool filled = FilledShape && !_gErase;
        switch (Tool)
        {
            case EditorTool.Line:
                if (constrain)
                {
                    end = SnapToAngle(start, end);
                }

                return VectorElement.Stroke(VectorTools.Line(start, end), width, _gErase, square: PixelMode);
            case EditorTool.Rectangle:
                if (constrain)
                {
                    end = Square(start, end);
                }

                return filled
                    ? VectorElement.Region(new[] { VectorTools.Rectangle(start, end) })
                    : VectorElement.Stroke(VectorTools.Rectangle(start, end), width, _gErase, closed: true, square: PixelMode);
            default:
                if (constrain)
                {
                    end = Square(start, end);
                }

                return filled
                    ? VectorElement.Region(new[] { VectorTools.Ellipse(start, end) })
                    : VectorElement.Stroke(VectorTools.Ellipse(start, end), width, _gErase, closed: true, square: PixelMode);
        }
    }

    /// <summary>Snaps a line to the nearest 45° direction, keeping its length.</summary>
    private static Point SnapToAngle(Point start, Point end)
    {
        var d = end - start;
        double step = Math.PI / 4;
        double angle = Math.Round(Math.Atan2(d.Y, d.X) / step) * step;
        return new Point(start.X + d.Length * Math.Cos(angle), start.Y + d.Length * Math.Sin(angle));
    }

    /// <summary>Makes the box square, using the larger drag distance as the side.</summary>
    private static Point Square(Point start, Point end)
    {
        var d = end - start;
        double side = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
        return new Point(start.X + (d.X < 0 ? -side : side), start.Y + (d.Y < 0 ? -side : side));
    }

    private void BeginTransform(CanvasPointer p)
    {
        if (Selection is not { } frame)
        {
            return;
        }

        var handle = frame.HitTest(p.Cell, p.PxToCell);
        if (handle == HandleKind.None && frame.IsInside(p.Cell))
        {
            handle = HandleKind.Move;
        }

        if (handle != HandleKind.None)
        {
            StartTransform(handle, p, frame, _selectedIndices);
        }
    }

    private void StartTransform(HandleKind handle, CanvasPointer p, SelectionFrame frame, int[] indices)
    {
        _gesture = Gesture.Transform;
        _gHandle = handle;
        _gStart = p.Cell;
        _gFrame = frame;
        _gIndices = indices;
        _gStartAngle = AngleOf(frame.Center, p.Cell);
        _gChanged = false;
    }

    /// <summary>Applies the drag as one matrix to the snapshot taken at press, so the motion never compounds.</summary>
    private void UpdateTransform(CanvasPointer p)
    {
        var item = _gItem!;
        var frame = _gFrame!;
        Matrix m = _gHandle switch
        {
            HandleKind.Move => SelectionFrame.MoveMatrix(ConstrainMove(p.Cell - _gStart, p.Shift)),
            HandleKind.Rotate => RotationMatrix(p, frame),
            _ => frame.ScaleMatrix(_gHandle, p.Cell, p.Shift)
        };

        var elements = (VectorElement[])_gBase.Clone();
        foreach (int i in _gIndices)
        {
            elements[i] = _gBase[i].Transform(m);
        }

        item.Glyph.SetElements(elements);
        Selection = frame.Transform(m);
        _gChanged = _gChanged || !m.IsIdentity;
        EditRevision++;
    }

    /// <summary>With Shift, a move is locked to the axis the pointer has moved along most.</summary>
    private static Vector ConstrainMove(Vector d, bool shift) =>
        !shift ? d : Math.Abs(d.X) >= Math.Abs(d.Y) ? new Vector(d.X, 0) : new Vector(0, d.Y);

    private Matrix RotationMatrix(CanvasPointer p, SelectionFrame frame)
    {
        double angle = AngleOf(frame.Center, p.Cell) - _gStartAngle;
        while (angle > 180)
        {
            angle -= 360;
        }

        while (angle < -180)
        {
            angle += 360;
        }

        if (p.Shift)
        {
            angle = Math.Round(angle / RotateSnapDegrees) * RotateSnapDegrees;
        }

        return frame.RotateMatrix(angle);
    }

    private static double AngleOf(Point center, Point p) =>
        Math.Atan2(p.Y - center.Y, p.X - center.X) * 180 / Math.PI;

    private static SelectionFrame? BuildSelectionFrame(IReadOnlyList<VectorElement> elements, int[] indices)
    {
        var bounds = Rect.Empty;
        foreach (int i in indices)
        {
            bounds = Rect.Union(bounds, elements[i].Bounds);
        }

        return bounds.IsEmpty ? null : SelectionFrame.FromBounds(bounds);
    }

    private void ClearSelection()
    {
        _selectedIndices = Array.Empty<int>();
        Selection = null;
    }

    [RelayCommand]
    private void SelectAll()
    {
        var item = SelectedGlyph;
        if (item is null)
        {
            return;
        }

        Tool = EditorTool.Select;
        RefreshSelection();
        if (Selection is null)
        {
            StatusText = $"התו '{item.Label}' ריק.";
        }
    }

    /// <summary>Moves the selection (or the whole glyph when nothing is selected) by a quarter cell, or a whole cell with Shift. Bound to the arrow keys; holding a key moves repeatedly.</summary>
    [RelayCommand]
    private void Nudge(string? direction)
    {
        if (Keyboard.FocusedElement is TextBoxBase or Selector)
        {
            return;
        }

        bool coarse = direction?.StartsWith("Shift", StringComparison.Ordinal) == true;
        double step = coarse ? CoarseNudgeCells : FineNudgeCells;
        var delta = direction?.Replace("Shift", "") switch
        {
            "Left" => new Vector(-step, 0),
            "Right" => new Vector(step, 0),
            "Up" => new Vector(0, -step),
            "Down" => new Vector(0, step),
            _ => (Vector?)null
        };
        if (delta is not { } d)
        {
            return;
        }

        TransformSelection("הזז", _ => SelectionFrame.MoveMatrix(d));
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            return;
        }

        Run(() =>
        {
            PushUndo(item);
            item.Glyph.SetElements(Array.Empty<VectorElement>());
            RefreshSelection();
            item.RefreshOutline();
            Finish($"נמחק כל התוכן של התו '{item.Label}'. אפשר לבטל עם 'בטל'.", refreshAll: false);
        });
    }

    [RelayCommand]
    private void ScaleUp() => TransformSelection("הגדל", c => ScaleAbout(c, 1.1));

    [RelayCommand]
    private void ScaleDown() => TransformSelection("הקטן", c => ScaleAbout(c, 0.9));

    [RelayCommand]
    private void RotateRight() => TransformSelection("סובב", c => RotateAbout(c, 90));

    [RelayCommand]
    private void RotateLeft() => TransformSelection("סובב", c => RotateAbout(c, -90));

    [RelayCommand]
    private void TiltRight() => TransformSelection("הטה", c => RotateAbout(c, 5));

    [RelayCommand]
    private void TiltLeft() => TransformSelection("הטה", c => RotateAbout(c, -5));

    /// <summary>Transforms the selection about its center. With no selection, the whole glyph is transformed about the glyph center.</summary>
    private void TransformSelection(string action, Func<Point, Matrix> build)
    {
        var item = SelectedGlyph;
        if (item is null)
        {
            return;
        }

        Run(() =>
        {
            var elements = item.Glyph.Elements.ToArray();
            var frame = Selection;
            bool useSelection = frame is not null && _selectedIndices.Length > 0;
            int[] indices = useSelection ? _selectedIndices : Enumerable.Range(0, elements.Length).ToArray();
            if (indices.Length == 0)
            {
                Finish($"התו '{item.Label}' ריק, אין מה ל{action}.", refreshAll: false);
                return;
            }

            Point pivot = useSelection
                ? frame!.Center
                : new Point(item.Glyph.Width / 2.0, item.Glyph.Height / 2.0);
            Matrix m = build(pivot);

            PushUndo(item);
            foreach (int i in indices)
            {
                elements[i] = elements[i].Transform(m);
            }

            item.Glyph.SetElements(elements);
            if (useSelection)
            {
                Selection = frame!.Transform(m);
            }

            item.RefreshOutline();
            Finish($"{action} את התו '{item.Label}'. אפשר לבטל עם 'בטל'.", refreshAll: false);
        });
    }

    /// <summary>Line or side the selection snaps to. Color lines snap the ink top, or the ink bottom for baseline and lower diacritics.</summary>
    private enum SnapLine
    {
        Cap,
        XHeight,
        Middle,
        UpperDiacritic,
        Baseline,
        LowerDiacritic,
        Top,
        Bottom,
        Left,
        Right
    }

    [ObservableProperty] private string _snapTarget = nameof(SnapLine.Cap);

    /// <summary>Moves the selection (or the whole glyph) so its edge sits on the chosen line or cell side.</summary>
    [RelayCommand]
    private void SnapSelection()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            StatusText = "אין ציור בתו הנבחר להצמדה.";
            return;
        }

        if (!Enum.TryParse(SnapTarget, out SnapLine line))
        {
            return;
        }

        TransformSelection("הוצמד", _ => SnapMatrix(item, line));
    }

    private Matrix SnapMatrix(GlyphItem item, SnapLine line)
    {
        var elements = item.Glyph.Elements;
        Rect bounds = TargetIndices(item).Select(i => elements[i].Bounds).Aggregate(Rect.Empty, Rect.Union);
        if (bounds.IsEmpty)
        {
            return Matrix.Identity;
        }

        switch (line)
        {
            case SnapLine.Left:
                return new Matrix(1, 0, 0, 1, -bounds.Left, 0);
            case SnapLine.Right:
                return new Matrix(1, 0, 0, 1, item.Glyph.Width - bounds.Right, 0);
            case SnapLine.Top:
                return new Matrix(1, 0, 0, 1, 0, -bounds.Top);
            case SnapLine.Bottom:
                return new Matrix(1, 0, 0, 1, 0, item.Glyph.Height - bounds.Bottom);
            case SnapLine.Baseline:
            case SnapLine.UpperDiacritic:
                return new Matrix(1, 0, 0, 1, 0, LineY(line) - bounds.Bottom);
            default:
                return new Matrix(1, 0, 0, 1, 0, LineY(line) - bounds.Top);
        }
    }

    private int LineY(SnapLine line) => AlignmentFixer.LineRow(Enum.Parse<GuideLine>(line.ToString()), Metrics);

    /// <summary>Overflow toggle for the selection, or the whole glyph. If any target is cut, all of them become included.</summary>
    [RelayCommand]
    private void ToggleOverflow()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            StatusText = "אין ציור בתו הנבחר.";
            return;
        }

        Run(() =>
        {
            var elements = item.Glyph.Elements.ToArray();
            int[] indices = TargetIndices(item);
            bool allow = indices.Any(i => !elements[i].AllowOverflow);

            PushUndo(item);
            foreach (int i in indices)
            {
                elements[i] = elements[i].WithAllowOverflow(allow);
            }

            item.Glyph.SetElements(elements);
            item.RefreshOutline();
            Finish(allow
                ? $"הקווים שנבחרו מחוץ לתא ייכללו בגופן (ירוק) בתו '{item.Label}'."
                : $"הקווים שנבחרו מחוץ לתא ייחתכו (אדום) בתו '{item.Label}'.", refreshAll: false);
        });
    }

    private int[] TargetIndices(GlyphItem item) =>
        Selection is not null && _selectedIndices.Length > 0
            ? _selectedIndices
            : Enumerable.Range(0, item.Glyph.Elements.Count).ToArray();

    private static Matrix ScaleAbout(Point center, double factor)
    {
        var m = Matrix.Identity;
        m.ScaleAt(factor, factor, center.X, center.Y);
        return m;
    }

    private static Matrix RotateAbout(Point center, double degrees)
    {
        var m = Matrix.Identity;
        m.RotateAt(degrees, center.X, center.Y);
        return m;
    }

    private void PushUndo(GlyphItem item) => PushUndo(item, item.Glyph.Elements.ToArray());

    private void PushUndo(GlyphItem item, VectorElement[] elements)
    {
        _undo.Add((item, elements));
        if (_undo.Count > UndoLimit)
        {
            _undo.RemoveAt(0);
        }

        // A new action makes the old redo history meaningless.
        _redo.Clear();
        OnPropertyChanged(nameof(HasUndo));
        OnPropertyChanged(nameof(HasRedo));
    }
}
