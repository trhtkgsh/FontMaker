using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using FontMaker.Models;
using FontMaker.Services;

namespace FontMaker.ViewModels;

/// <summary>Whether strokes outside the editing cell are included in the final font (green), cut (red), or there are none.</summary>
public enum OverflowState
{
    None,
    Included,
    Excluded
}

/// <summary>One ASCII character slot: its pixels, traced outline, alignment warning, and overflow state.</summary>
public sealed partial class GlyphItem : ObservableObject
{
    private static readonly Brush IncludedMarkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x3E)));
    private static readonly Brush RedMarkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD9, 0x53, 0x4F)));

    [ObservableProperty]
    private Geometry _outline = Geometry.Empty;

    [ObservableProperty]
    private string? _issue;

    [ObservableProperty]
    private OverflowState _overflow;

    public GlyphItem(char character, Glyph glyph)
    {
        Character = character;
        Glyph = glyph;
        RefreshOutline();
    }

    public char Character { get; }

    public Glyph Glyph { get; }

    public string Label => Character == ' ' ? "␠" : Character.ToString();

    public int Code => Character;

    /// <summary>True for characters added outside the protected ASCII base set (32–126), which can be removed.</summary>
    public bool IsExtra => Code < FontExporter.FirstCode || Code > FontExporter.LastCode;

    public bool HasIssue => Issue is not null;

    public bool HasInk => !Glyph.IsEmpty;

    /// <summary>True when the "!" badge should show: an alignment issue or strokes outside the cell.</summary>
    public bool HasMark => Issue is not null || Overflow != OverflowState.None;

    /// <summary>Overflow badges follow the overflow type: green when included in the font, red when excluded. Alignment-only badges are red.</summary>
    public Brush MarkBrush => Overflow == OverflowState.Included ? IncludedMarkBrush : RedMarkBrush;

    public string? MarkTooltip
    {
        get
        {
            string? overflowText = Overflow switch
            {
                OverflowState.Included => "יש קווים מחוץ לתא שייכללו בגופן (ירוק).",
                OverflowState.Excluded => "יש קווים מחוץ לתא שלא ייכללו בגופן ויחתכו (אדום).",
                _ => null
            };

            if (Issue is null)
            {
                return overflowText;
            }

            return overflowText is null ? Issue : Issue + Environment.NewLine + overflowText;
        }
    }

    partial void OnIssueChanged(string? value)
    {
        OnPropertyChanged(nameof(HasIssue));
        RaiseMark();
    }

    partial void OnOverflowChanged(OverflowState value) => RaiseMark();

    private void RaiseMark()
    {
        OnPropertyChanged(nameof(HasMark));
        OnPropertyChanged(nameof(MarkBrush));
        OnPropertyChanged(nameof(MarkTooltip));
    }

    public void RefreshOutline()
    {
        var geometry = VectorTracer.BuildGeometry(Glyph);
        if (geometry.CanFreeze)
        {
            geometry.Freeze();
        }

        Outline = geometry;
        Overflow = ComputeOverflow();
        OnPropertyChanged(nameof(HasInk));
    }

    private OverflowState ComputeOverflow()
    {
        var cell = new Rect(0, 0, Glyph.Width, Glyph.Height);
        bool included = false;
        foreach (var element in Glyph.Elements)
        {
            if (element.Kind == VectorKind.Erase || element.IsInside(cell))
            {
                continue;
            }

            if (!element.AllowOverflow)
            {
                return OverflowState.Excluded;
            }

            included = true;
        }

        return included ? OverflowState.Included : OverflowState.None;
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
