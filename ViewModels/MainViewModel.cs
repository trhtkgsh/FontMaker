using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FontMaker.Models;
using FontMaker.Services;

namespace FontMaker.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private const int UndoLimit = 100;
    private const int MaxBrushSize = 4;

    private readonly DialogService _dialogs = new();
    private readonly List<(GlyphItem Item, VectorElement[] Elements)> _undo = new();
    private readonly List<(GlyphItem Item, VectorElement[] Elements)> _redo = new();
    private readonly Dictionary<char, GlyphItem> _byChar = new();
    private GlyphTypeface? _arial;

    private bool _loading;

    /// <summary>Em size in canvas pixels of the imported base font; 0 when no base font was imported.</summary>
    private double _emPixels;

    public MainViewModel()
    {
        for (int code = FontExporter.FirstCode; code <= FontExporter.LastCode; code++)
        {
            char c = (char)code;
            var item = new GlyphItem(c, new Glyph(c, CellWidth, CellHeight));
            Glyphs.Add(item);
            _byChar[c] = item;
        }

        GlyphsView = CollectionViewSource.GetDefaultView(Glyphs);
        GlyphsView.Filter = FilterGlyph;

        SourceCharsView = CollectionViewSource.GetDefaultView(SourceChars);
        SourceCharsView.Filter = FilterSourceChar;

        foreach (string family in Fonts.SystemFontFamilies
                     .Select(f => f.Source)
                     .Distinct()
                     .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase))
        {
            InstalledFonts.Add(family);
        }

        SelectedInstalledFont = InstalledFonts.Contains("Arial") ? "Arial" : InstalledFonts.FirstOrDefault();
        SelectedGlyph = _byChar['A'];
        RefreshAll();
    }

    [ObservableProperty] private string _fontName = "MyFont";
    [ObservableProperty] private int _cellWidth = 24;
    [ObservableProperty] private int _cellHeight = 32;
    [ObservableProperty] private int _capTop = 6;
    [ObservableProperty] private int _xHeightTop = 12;
    [ObservableProperty] private int _baseline = 26;
    [ObservableProperty] private int _spacing = 1;

    [ObservableProperty] private EditorTool _tool = EditorTool.Pen;
    [ObservableProperty] private int _brushSize = 1;
    [ObservableProperty] private double _zoom = 16;
    [ObservableProperty] private int _editRevision;

    [ObservableProperty] private int _threshold;
    [ObservableProperty] private bool _invertInk;
    [ObservableProperty] private int _denoiseSize = 3;
    [ObservableProperty] private bool _cropToInk;
    [ObservableProperty] private bool _readRightToLeft = true;
    [ObservableProperty] private bool _autoFitLines = true;
    [ObservableProperty] private bool _autoFixProportions;

    [ObservableProperty] private string _previewText = "ABC abc 0123 !?";
    [ObservableProperty] private double _previewScale = 4;
    [ObservableProperty] private Geometry _previewInk = Geometry.Empty;
    [ObservableProperty] private Geometry _previewCapGuide = Geometry.Empty;
    [ObservableProperty] private Geometry _previewXHeightGuide = Geometry.Empty;
    [ObservableProperty] private Geometry _previewBaselineGuide = Geometry.Empty;

    [ObservableProperty] private GlyphItem? _selectedGlyph;
    [ObservableProperty] private AlignmentIssue? _selectedIssue;
    [ObservableProperty] private string _alignmentSummary = string.Empty;
    [ObservableProperty] private string _stretchTopLine = nameof(GuideLine.Cap);
    [ObservableProperty] private string _stretchBottomLine = nameof(GuideLine.Baseline);
    [ObservableProperty] private string _statusText = "מוכן. בחר תו ורשום אותו, או ייבא תמונה.";

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string? _selectedInstalledFont;
    [ObservableProperty] private string _sourceSearchText = string.Empty;
    [ObservableProperty] private SourceChar? _selectedSourceChar;
    [ObservableProperty] private bool _filledShape;
    [ObservableProperty] private ThemeMode _theme = ThemeMode.System;

    public ObservableCollection<GlyphItem> Glyphs { get; } = new();

    /// <summary>Filtered view of <see cref="Glyphs"/> driven by <see cref="SearchText"/>.</summary>
    public ICollectionView GlyphsView { get; }

    /// <summary>Every character contained in <see cref="SelectedInstalledFont"/>.</summary>
    public ObservableCollection<SourceChar> SourceChars { get; } = new();

    /// <summary>Filtered view of <see cref="SourceChars"/> driven by <see cref="SourceSearchText"/>.</summary>
    public ICollectionView SourceCharsView { get; }

    public ObservableCollection<string> InstalledFonts { get; } = new();

    public ObservableCollection<AlignmentIssue> Issues { get; } = new();

    public FontMetrics Metrics => new(CellWidth, CellHeight, CapTop, XHeightTop, Baseline, Spacing);

    public int MiddleTop => Metrics.MiddleTop;

    public int UpperDiacriticTop => Metrics.UpperDiacriticTop;

    public int LowerDiacriticTop => Metrics.LowerDiacriticTop;

    public double CanvasWidth => CellWidth * Zoom;

    public double CanvasHeight => CellHeight * Zoom;

    public bool HasUndo => _undo.Count > 0;

    public bool HasRedo => _redo.Count > 0;

    partial void OnCellWidthChanged(int value)
    {
        ResizeAll();
        OnPropertyChanged(nameof(CanvasWidth));
    }

    partial void OnCellHeightChanged(int value)
    {
        ResizeAll();
        OnPropertyChanged(nameof(CanvasHeight));
    }

    partial void OnZoomChanged(double value)
    {
        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
    }

    partial void OnCapTopChanged(int value) => OnMetricsChanged();

    partial void OnXHeightTopChanged(int value) => OnMetricsChanged();

    partial void OnBaselineChanged(int value) => OnMetricsChanged();

    partial void OnSpacingChanged(int value) => OnMetricsChanged();

    partial void OnSearchTextChanged(string value) => GlyphsView.Refresh();

    partial void OnSourceSearchTextChanged(string value) => SourceCharsView.Refresh();

    partial void OnSelectedInstalledFontChanged(string? value) => LoadSourceChars(value);

    partial void OnThemeChanged(ThemeMode value)
    {
        if (Application.Current is { } app)
        {
            app.ThemeMode = value;
        }
    }

    partial void OnPreviewTextChanged(string value) => RefreshPreview();

    partial void OnSelectedIssueChanged(AlignmentIssue? value)
    {
        if (value is not null && _byChar.TryGetValue(value.Character, out var item))
        {
            SelectedGlyph = item;
        }
    }

    [RelayCommand]
    private void ZoomIn() => Zoom = Math.Min(48, Zoom + 4);

    [RelayCommand]
    private void ZoomOut() => Zoom = Math.Max(4, Zoom - 4);

    [RelayCommand]
    private void Undo()
    {
        if (_undo.Count == 0)
        {
            StatusText = "אין פעולות לביטול.";
            return;
        }

        var (item, elements) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add((item, item.Glyph.Elements.ToArray()));
        RestoreState(item, elements, $"בוטלה פעולה על '{item.Label}'.");
    }

    [RelayCommand]
    private void Redo()
    {
        if (_redo.Count == 0)
        {
            StatusText = "אין פעולות לשחזור.";
            return;
        }

        var (item, elements) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add((item, item.Glyph.Elements.ToArray()));
        RestoreState(item, elements, $"שוחזרה פעולה על '{item.Label}'.");
    }

    private void RestoreState(GlyphItem item, VectorElement[] elements, string message)
    {
        item.Glyph.SetElements(elements);
        item.RefreshOutline();
        SelectedGlyph = item;
        RefreshSelection();
        OnPropertyChanged(nameof(HasUndo));
        OnPropertyChanged(nameof(HasRedo));
        Finish(message, refreshAll: false);
    }

    [RelayCommand]
    private void AutoFixAlignment() => Run(() =>
    {
        int fixedCount = AutoFixGlyphs(Glyphs);
        Finish(fixedCount == 0
            ? "כל התווים כבר מיושרים, לא נדרש תיקון."
            : $"תוקנו {fixedCount} תווים ליישור אוטומטית. אפשר לבטל עם 'בטל'.");
    });

    [RelayCommand]
    private void ClearSelected()
    {
        var item = SelectedGlyph;
        if (item is null)
        {
            return;
        }

        Run(() =>
        {
            PushUndo(item);
            item.Glyph.SetPixels(new bool[item.Glyph.Pixels.Length]);
            item.RefreshOutline();
            Finish($"התו '{item.Label}' נוקה.", refreshAll: false);
        });
    }

    [RelayCommand]
    private void SmoothSelected()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            StatusText = "אין ציור בתו הנבחר להחלקה.";
            return;
        }

        Run(() =>
        {
            var before = item.Glyph.Elements.ToArray();
            item.Glyph.SetElements(before.Select(e => VectorSmoother.Smooth(e)));
            PushUndo(item, before);
            item.RefreshOutline();
            Finish($"התו '{item.Label}' הוחלק. אפשר לבטל עם 'בטל'.", refreshAll: false);
        });
    }

    [RelayCommand]
    private void ThickenSelected()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            StatusText = "אין ציור בתו הנבחר לעיבוי.";
            return;
        }

        Run(() =>
        {
            var before = item.Glyph.Elements.ToArray();
            if (!GlyphThickener.Thicken(item.Glyph))
            {
                Finish("לא נמצא ציור לעיבוי.", refreshAll: false);
                return;
            }

            PushUndo(item, before);
            item.RefreshOutline();
            Finish($"התו '{item.Label}' עובה. אפשר לבטל עם 'בטל'.", refreshAll: false);
        });
    }

    /// <summary>
    /// Thickens each drawn glyph's outline up to the 75th-percentile letter width. Letters already wider are left
    /// as they are, so no stroke is ever cut apart.
    /// </summary>
    [RelayCommand]
    private void UniformStrokes()
    {
        var items = Glyphs.Where(g => g.Glyph.Elements.Count > 0).ToList();
        if (items.Count == 0)
        {
            StatusText = "אין אותיות עם ציור.";
            return;
        }

        Run(() =>
        {
            var widths = items
                .Select(item => SkeletonStroker.EstimateWidth(item.Glyph))
                .Where(width => width > 0)
                .OrderBy(width => width)
                .ToList();
            if (widths.Count == 0)
            {
                Finish("לא נמצא ציור לאחידות עובי.", refreshAll: false);
                return;
            }

            double target = widths[widths.Count * 3 / 4];
            int changed = 0;
            foreach (var item in items)
            {
                var before = item.Glyph.Elements.ToArray();
                if (!SkeletonStroker.SetWidth(item.Glyph, target))
                {
                    continue;
                }

                PushUndo(item, before);
                item.RefreshOutline();
                changed++;
            }

            Finish($"עובי אחיד הוחל על {changed} אותיות (רוחב {target:0.00} תא). 'בטל' מבטל אות אחת בכל לחיצה.", refreshAll: false);
        });
    }

    /// <summary>Stretches the selected glyph vertically between the chosen top and bottom lines.</summary>
    [RelayCommand]
    private void StretchBetweenLines()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            StatusText = "אין ציור בתו הנבחר למתיחה.";
            return;
        }

        if (!Enum.TryParse(StretchTopLine, out GuideLine topLine) || !Enum.TryParse(StretchBottomLine, out GuideLine bottomLine))
        {
            return;
        }

        if (AlignmentFixer.LineRow(bottomLine, Metrics) <= AlignmentFixer.LineRow(topLine, Metrics))
        {
            StatusText = "הקו התחתון חייב להיות מתחת לקו העליון. בחר שוב.";
            return;
        }

        Run(() =>
        {
            var before = item.Glyph.Elements.ToArray();
            if (!AlignmentFixer.StretchBetween(item.Glyph, Metrics, topLine, bottomLine))
            {
                Finish("התו כבר נמתח בין שני הקווים האלה.", refreshAll: false);
                return;
            }

            PushUndo(item, before);
            item.RefreshOutline();
            Finish($"התו '{item.Label}' נמתח בין הקווים. אפשר לבטל עם 'בטל'.", refreshAll: false);
        });
    }

    /// <summary>Centers the selected glyph horizontally in its cell.</summary>
    [RelayCommand]
    private void CenterSelected()
    {
        var item = SelectedGlyph;
        if (item is null || item.Glyph.Elements.Count == 0)
        {
            StatusText = "אין ציור בתו הנבחר ליישור לאמצע.";
            return;
        }

        Run(() =>
        {
            var before = item.Glyph.Elements.ToArray();
            if (!AlignmentFixer.CenterHorizontally(item.Glyph, Metrics))
            {
                Finish("התו כבר מיושר לאמצע.", refreshAll: false);
                return;
            }

            PushUndo(item, before);
            item.RefreshOutline();
            Finish($"התו '{item.Label}' יושר לאמצע התא. אפשר לבטל עם 'בטל'.", refreshAll: false);
        });
    }

    [RelayCommand]
    private void ImportSheet() => Run(() =>
    {
        string? path = _dialogs.PickImage();
        if (path is not null)
        {
            ImportSheetFile(path);
        }
    });

    /// <summary>Finds the letters in a sheet image, asks the user which character each one is, and adds them to the font. Missing ASCII characters come from Arial.</summary>
    public void ImportSheetFile(string path)
    {
        var sheet = AnalyzeSheet(path, ReadRightToLeft);

        var slots = new List<LetterSlot>();
        for (int i = 0; i < sheet.Letters.Count; i++)
        {
            var preview = SheetAnalyzer.CreatePreview(SheetAnalyzer.ToGlyph(char.MinValue, sheet, sheet.Letters[i], Metrics), 3);
            slots.Add(new LetterSlot(i + 1, sheet.Letters[i].Line + 1, preview));
        }

        if (!_dialogs.ConfirmLetters(slots))
        {
            return;
        }

        ApplySheet(sheet, slots.Select(s => s.Character).ToArray());
    }

    /// <summary>Imports a sheet without asking the user. Characters are assigned to the detected letters in reading order. Used by the API.</summary>
    public string ImportSheetWithCharacters(string path, IReadOnlyList<string> characters, bool rightToLeft)
    {
        var sheet = AnalyzeSheet(path, rightToLeft);
        if (characters.Count != sheet.Letters.Count)
        {
            throw new InvalidOperationException($"זוהו {sheet.Letters.Count} אותיות בתמונה, אבל נשלחו {characters.Count} תווים.");
        }

        ApplySheet(sheet, characters.ToArray());
        return StatusText;
    }

    /// <summary>Imports a sheet using letter boxes given in sheet pixels, in reading order. Used by the API when automatic detection cannot find the letters.</summary>
    public string ImportSheetWithBoxes(string path, IReadOnlyList<string> characters, IReadOnlyList<DetectedLetter> letters)
    {
        if (characters.Count != letters.Count)
        {
            throw new InvalidOperationException($"נשלחו {letters.Count} תיבות אבל {characters.Count} תווים.");
        }

        var (ink, coverage) = LoadSheetInk(path);
        var sheet = SheetAnalyzer.FromBoxes(ink, coverage, Metrics, letters);
        ApplySheet(sheet, characters.ToArray());
        return StatusText;
    }

    private void ApplySheet(SheetAnalysis sheet, string[] characters)
    {
        ClearUndo();
        sheet = SheetAnalyzer.WithCharacters(sheet, characters.Select(t => t.Trim().Length == 1 ? t.Trim()[0] : char.MinValue).ToArray());
        var assigned = new HashSet<char>();
        for (int i = 0; i < characters.Length; i++)
        {
            string text = characters[i].Trim();
            if (text.Length != 1)
            {
                continue;
            }

            char character = text[0];
            var glyph = SheetAnalyzer.ToGlyph(character, sheet, sheet.Letters[i], Metrics);
            EnsureGlyph(character, out _).Glyph.SetElements(glyph.Elements);
            assigned.Add(character);
        }

        if (assigned.Count == 0)
        {
            Finish("לא הוזנו תווים, ולכן לא נוספו אותיות.");
            return;
        }

        int fromArial = FillMissingFromArial(assigned);
        string arialNote = fromArial < 0
            ? "הגופן Arial לא נמצא במחשב, לכן תווים שלא הוגדרו לא נוספו."
            : $"{fromArial} תווים חסרים נלקחו מ-Arial.";
        Finish($"נוספו {assigned.Count} תווים מהתמונה. {arialNote}");
    }

    /// <summary>Fills printable ASCII characters that the project does not define with Arial glyphs. Returns -1 when Arial is not installed.</summary>
    private int FillMissingFromArial(ISet<char> assigned)
    {
        var arial = BaseFontService.LoadInstalled("Arial");
        if (arial is null)
        {
            return -1;
        }

        int filled = 0;
        for (int code = FontExporter.FirstCode; code <= FontExporter.LastCode; code++)
        {
            char character = (char)code;
            if (assigned.Contains(character))
            {
                continue;
            }

            if (_byChar.TryGetValue(character, out var existing) && !existing.Glyph.IsEmpty)
            {
                continue;
            }

            var outline = BaseFontService.Vectorize(arial, character, Metrics);
            if (outline is null)
            {
                continue;
            }

            EnsureGlyph(character, out _).Glyph.SetElements(outline);
            filled++;
        }

        return filled;
    }


    [RelayCommand]
    private void ImportLetter() => Run(() =>
    {
        var item = SelectedGlyph;
        if (item is null)
        {
            return;
        }

        string? path = _dialogs.PickImage();
        if (path is null)
        {
            return;
        }

        PushUndo(item);
        ApplyInk(item.Character, LoadInk(path));
        Finish($"התו '{item.Label}' יובא מהתמונה.");
    });

    [RelayCommand]
    private void ImportBaseFont() => Run(() =>
    {
        string? path = _dialogs.PickFontFile();
        if (path is not null)
        {
            var typeface = BaseFontService.LoadTypeface(path);
            ApplyTypeface(typeface, Path.GetFileName(path), PrintableCodes(typeface));
        }
    });

    [RelayCommand]
    private void ImportInstalledFont() => Run(() =>
    {
        string family = SelectedInstalledFont ?? throw new InvalidOperationException("בחר גופן מהרשימה.");
        var typeface = BaseFontService.LoadInstalled(family)
            ?? throw new InvalidOperationException($"לא ניתן לקרוא את הגופן '{family}'.");
        ApplyTypeface(typeface, family, PrintableCodes(typeface));
    });

    /// <summary>All printable BMP characters the font maps to a glyph. Used when importing a whole font.</summary>
    private static List<int> PrintableCodes(GlyphTypeface typeface) =>
        typeface.CharacterToGlyphMap.Keys
            .Where(code => code >= 0x20 && code <= 0xFFFF && !char.IsSurrogate((char)code) && !char.IsControl((char)code))
            .Select(code => (int)code)
            .Order()
            .ToList();

    /// <summary>Adds the selected font character to the project at its own code point (creates the slot if needed).</summary>
    [RelayCommand]
    private void AddSourceChar() => Run(() =>
    {
        var source = SelectedSourceChar ?? throw new InvalidOperationException("בחר תו מהגופן ברשימה 'תווי הגופן'.");
        string family = SelectedInstalledFont ?? throw new InvalidOperationException("בחר גופן מהרשימה.");
        var typeface = BaseFontService.LoadInstalled(family)
            ?? throw new InvalidOperationException($"לא ניתן לקרוא את הגופן '{family}'.");
        var outline = BaseFontService.Vectorize(typeface, source.Character, Metrics)
            ?? throw new InvalidOperationException($"לגופן '{family}' אין את התו '{source.Label}'.");

        var item = EnsureGlyph(source.Character, out bool created);
        if (!created)
        {
            PushUndo(item);
        }

        item.Glyph.SetElements(outline);
        item.RefreshOutline();
        SelectedGlyph = item;
        Finish($"התו '{source.Label}' נוסף לפרויקט (קוד {source.Code}).");
    });

    /// <summary>Removes an extra character from the project. The base ASCII set cannot be removed.</summary>
    [RelayCommand]
    private void RemoveSelectedChar() => Run(() =>
    {
        var item = SelectedGlyph ?? throw new InvalidOperationException("בחר תו מרשימת 'תווי הפרויקט'.");
        if (!item.IsExtra)
        {
            throw new InvalidOperationException($"התו '{item.Label}' הוא מתווי הבסיס של הפרויקט ולא ניתן להסירו. אפשר לנקות אותו עם 'נקה את התו'.");
        }

        string label = item.Label;
        RemoveGlyph(item);
        Finish($"התו '{label}' הוסר מהפרויקט.");
    });

    /// <summary>Returns the slot for <paramref name="character"/>, creating it in code order when missing.</summary>
    private GlyphItem EnsureGlyph(char character, out bool created)
    {
        if (_byChar.TryGetValue(character, out var existing))
        {
            created = false;
            return existing;
        }

        created = true;
        var item = new GlyphItem(character, new Glyph(character, CellWidth, CellHeight));
        _byChar[character] = item;

        int index = 0;
        while (index < Glyphs.Count && Glyphs[index].Code < character)
        {
            index++;
        }

        Glyphs.Insert(index, item);
        return item;
    }

    private void RemoveGlyph(GlyphItem item)
    {
        int index = Glyphs.IndexOf(item);
        _undo.RemoveAll(entry => entry.Item == item);
        _redo.RemoveAll(entry => entry.Item == item);
        _byChar.Remove(item.Character);
        Glyphs.Remove(item);
        OnPropertyChanged(nameof(HasUndo));
        OnPropertyChanged(nameof(HasRedo));
        SelectedGlyph = Glyphs[Math.Min(index, Glyphs.Count - 1)];
    }


    /// <summary>Fills <see cref="SourceChars"/> with the characters the font maps to a glyph (printable BMP only).</summary>
    private void LoadSourceChars(string? family)
    {
        SourceChars.Clear();
        SelectedSourceChar = null;

        if (family is not null && BaseFontService.LoadInstalled(family) is { } typeface)
        {
            foreach (int code in typeface.CharacterToGlyphMap.Keys.Order())
            {
                if (code < 0x20 || code > 0xFFFF || char.IsSurrogate((char)code) || char.IsControl((char)code))
                {
                    continue;
                }

                SourceChars.Add(new SourceChar((char)code));
            }
        }

        SourceCharsView.Refresh();
    }

    private bool FilterSourceChar(object obj)
    {
        if (obj is not SourceChar item)
        {
            return false;
        }

        string query = SourceSearchText.Trim();
        if (query.Length == 0)
        {
            return true;
        }

        return item.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (int.TryParse(query, out int code) && code == item.Code);
    }

    /// <summary>Imports the given font characters, plus every character already in the project. Characters the font lacks are left unchanged.</summary>
    private void ApplyTypeface(GlyphTypeface typeface, string source, IReadOnlyCollection<int> fontCodes)
    {
        ClearUndo();
        FontName = Path.GetFileNameWithoutExtension(source);
        _emPixels = BaseFontService.EmPixels(typeface, Metrics);
        var codes = new SortedSet<int>(fontCodes);
        codes.UnionWith(_byChar.Keys.Select(c => (int)c));

        int imported = 0;
        int added = 0;
        foreach (int code in codes)
        {
            char character = (char)code;
            var outline = BaseFontService.Vectorize(typeface, character, Metrics);
            if (outline is null)
            {
                continue;
            }

            var item = EnsureGlyph(character, out bool created);
            item.Glyph.SetElements(outline);
            item.Glyph.Source = BaseFontService.SourceMetricsOf(typeface, character, Metrics);
            item.RefreshOutline();
            imported++;
            if (created)
            {
                added++;
            }
        }

        Finish($"הפונט '{source}': נוספו {added} תווים חדשים ועודכנו {imported - added} תווים קיימים.");
    }

    [RelayCommand]
    private void Export() => Run(() =>
    {
        string? path = _dialogs.SaveExport(FontName);
        if (path is null)
        {
            return;
        }

        _dialogs.ShowInfo(ExportTo(path));
    });

    /// <summary>Writes the BMFont (.fnt), TrueType (.ttf) and SVG files for the given .fnt path. Returns a summary for the user.</summary>
    public string ExportTo(string path)
    {
        var glyphs = Glyphs.ToDictionary(i => i.Character, i => i.Glyph);
        FontExporter.ExportBitmapFont(path, FontName, Metrics, glyphs);

        string ttfPath = Path.ChangeExtension(path, ".ttf");
        TrueTypeWriter.Write(ttfPath, FontName, Metrics, glyphs, _emPixels);

        string? directory = Path.GetDirectoryName(path);
        string svgFolder = Path.Combine(directory ?? string.Empty, FontName + "_svg");
        FontExporter.ExportSvg(svgFolder, glyphs);

        StatusText = "הייצוא הושלם.";
        return $"הייצוא הושלם:\n- TrueType (התקנה במחשב): {ttfPath}\n- BMFont: {path}\n- SVG: {svgFolder}";
    }

    [RelayCommand]
    private void SaveProject() => Run(() =>
    {
        string? path = _dialogs.SaveProject(FontName);
        if (path is null)
        {
            return;
        }

        var data = new ProjectData(
            FontName, CellWidth, CellHeight, CapTop, XHeightTop, Baseline, Spacing,
            Glyphs.ToDictionary(i => ((int)i.Character).ToString(), i => ProjectStorage.ToRows(i.Glyph)),
            Glyphs.ToDictionary(i => ((int)i.Character).ToString(), i => ProjectStorage.ToElementData(i.Glyph)),
            _emPixels);
        ProjectStorage.Save(path, data);
        StatusText = "הפרויקט נשמר.";
    });

    [RelayCommand]
    private void OpenProject() => Run(() =>
    {
        string? path = _dialogs.PickProject();
        if (path is null)
        {
            return;
        }

        var data = ProjectStorage.Load(path);
        _loading = true;
        try
        {
            FontName = data.FontName;
            CellWidth = data.CellWidth;
            CellHeight = data.CellHeight;
            CapTop = data.CapTop;
            XHeightTop = data.XHeightTop;
            Baseline = data.Baseline;
            Spacing = data.Spacing;
            _emPixels = data.EmPixels;
        }
        finally
        {
            _loading = false;
        }

        foreach (var extra in Glyphs.Where(g => g.IsExtra).ToList())
        {
            RemoveGlyph(extra);
        }

        foreach (string key in data.Glyphs.Keys)
        {
            if (int.TryParse(key, out int code) && code is >= 0x20 and <= 0xFFFF && !char.IsSurrogate((char)code))
            {
                EnsureGlyph((char)code, out _);
            }
        }

        foreach (var item in Glyphs)
        {
            string key = ((int)item.Character).ToString();
            if (data.Vectors is not null && data.Vectors.TryGetValue(key, out var elements))
            {
                ProjectStorage.ApplyElements(item.Glyph, elements);
            }
            else
            {
                data.Glyphs.TryGetValue(key, out var rows);
                ProjectStorage.ApplyRows(item.Glyph, rows);
            }
        }

        ClearUndo();
        Finish("הפרויקט נטען.");
    });

    private void ApplyInk(char character, bool[,] cell)
    {
        var converted = ImageProcessor.ToGlyph(character, cell, CellWidth, CellHeight, CropToInk);
        _byChar[character].Glyph.SetPixels(converted.Pixels);
    }

    /// <summary>Detects the letters in a sheet image. Letters are returned in reading order.</summary>
    private SheetAnalysis AnalyzeSheet(string path, bool rightToLeft)
    {
        var (ink, coverage) = LoadSheetInk(path);
        var sheet = SheetAnalyzer.Analyze(ink, coverage, Metrics, rightToLeft);
        if (sheet.Letters.Count == 0)
        {
            throw new InvalidOperationException("לא זוהו אותיות בתמונה. נסה תמונה עם כתב כהה על רקע בהיר, או שנה את סף הזיהוי בהגדרות.");
        }

        return sheet;
    }

    /// <summary>Loads a sheet with a local threshold, which copes with shadows and uneven light in phone photos. Returns the yes/no ink mask and the coverage it was cut from.</summary>
    private static (bool[,] Ink, float[] Coverage) LoadSheetInk(string path)
    {
        var scan = ImageProcessor.Scan(ImageProcessor.Load(path));
        int radius = Math.Max(15, Math.Min(scan.Width, scan.Height) / 25);
        var coverage = ImageProcessor.LocalCoverage(scan, radius, 0.75);
        var ink = new bool[scan.Width, scan.Height];
        for (int i = 0; i < coverage.Length; i++)
        {
            ink[i % scan.Width, i / scan.Width] = coverage[i] > 0.5f;
        }

        return (ink, coverage);
    }

    private bool[,] LoadInk(string path)
    {
        var source = ImageProcessor.Load(path);
        var scan = ImageProcessor.Scan(source);
        int threshold = Threshold > 0 ? Threshold : ImageProcessor.AutoThreshold(scan);
        var ink = ImageProcessor.Binarize(scan, threshold, InvertInk);
        ImageProcessor.RemoveSpeckles(ink, DenoiseSize);
        return ink;
    }

    private bool FilterGlyph(object obj)
    {
        if (obj is not GlyphItem item)
        {
            return false;
        }

        string query = SearchText.Trim();
        if (query.Length == 0)
        {
            return true;
        }

        return item.Character.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)
            || (int.TryParse(query, out int code) && code == item.Code);
    }

    /// <summary>Applies <see cref="AlignmentFixer"/> to each glyph that needs it. Every change is undoable. Returns the number of glyphs changed.</summary>
    private int AutoFixGlyphs(IEnumerable<GlyphItem> items)
    {
        var options = new AlignmentOptions(AutoFitLines, AutoFixProportions);
        int fixedCount = 0;
        foreach (var item in items.ToList())
        {
            var before = item.Glyph.Elements.ToArray();
            Glyph? reference = options.FixProportions ? ArialReference(item.Character) : null;
            if (!AlignmentFixer.Apply(item.Glyph, Metrics, options, reference))
            {
                continue;
            }

            PushUndo(item, before);
            item.RefreshOutline();
            fixedCount++;
        }

        return fixedCount;
    }

    /// <summary>Returns Arial's rendering of the character, used as the proportion reference. Null if Arial or the character is unavailable.</summary>
    private Glyph? ArialReference(char character)
    {
        _arial ??= BaseFontService.LoadInstalled("Arial");
        return _arial is null ? null : BaseFontService.Rasterize(_arial, character, Metrics);
    }

    private void ClearUndo()
    {
        _undo.Clear();
        _redo.Clear();
        OnPropertyChanged(nameof(HasUndo));
        OnPropertyChanged(nameof(HasRedo));
    }

    private void ResizeAll()
    {
        ClearUndo();
        foreach (var item in Glyphs)
        {
            item.Glyph.Resize(CellWidth, CellHeight);
        }

        if (!_loading)
        {
            RefreshAll();
        }
    }

    private void OnMetricsChanged()
    {
        OnPropertyChanged(nameof(MiddleTop));
        OnPropertyChanged(nameof(UpperDiacriticTop));
        OnPropertyChanged(nameof(LowerDiacriticTop));
        if (!_loading)
        {
            RefreshAll();
        }
    }

    private void Finish(string status, bool refreshAll = true)
    {
        StatusText = status;
        if (refreshAll)
        {
            RefreshAll();
        }
        else
        {
            RefreshIssues();
            RefreshPreview();
        }

        EditRevision++;
    }

    private void RefreshAll()
    {
        foreach (var item in Glyphs)
        {
            item.RefreshOutline();
        }

        RefreshIssues();
        RefreshPreview();
    }

    private void RefreshIssues()
    {
        foreach (var item in Glyphs)
        {
            item.Issue = null;
        }

        var issues = AlignmentChecker.Check(Glyphs.Select(i => i.Glyph), Metrics);
        foreach (var issue in issues)
        {
            if (_byChar.TryGetValue(issue.Character, out var item))
            {
                item.Issue = item.Issue is null ? issue.Message : $"{item.Issue}\n{issue.Message}";
            }
        }

        Issues.Clear();
        foreach (var issue in issues)
        {
            Issues.Add(issue);
        }

        AlignmentSummary = issues.Count == 0
            ? "כל התווים מיושרים ✔"
            : $"{issues.Count} בעיות יישור דורשות תשומת לב";
    }

    private void RefreshPreview()
    {
        int step = CellWidth + Spacing;
        var ink = new GeometryGroup { FillRule = FillRule.Nonzero };
        int x = 0;
        foreach (char ch in PreviewText)
        {
            if (_byChar.TryGetValue(ch, out var item) && item.HasInk)
            {
                var placed = item.Outline.Clone();
                placed.Transform = new TranslateTransform(x, 0);
                ink.Children.Add(placed);
            }

            x += step;
        }

        ink.Freeze();
        double width = Math.Max(1, PreviewText.Length * step);

        PreviewInk = ink;
        PreviewCapGuide = CreateGuide(CapTop, width);
        PreviewXHeightGuide = CreateGuide(XHeightTop, width);
        PreviewBaselineGuide = CreateGuide(Baseline, width);
    }

    private static Geometry CreateGuide(int row, double width)
    {
        var line = new LineGeometry(new System.Windows.Point(0, row), new System.Windows.Point(width, row));
        line.Freeze();
        return line;
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _dialogs.ShowError(ex.Message);
            StatusText = "אירעה שגיאה.";
        }
    }
}
