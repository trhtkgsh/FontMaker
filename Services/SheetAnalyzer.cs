using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>A letter found in a sheet image. Coordinates are in sheet pixels; Baseline is the baseline of its line.</summary>
public sealed record DetectedLetter(int X, int Y, int Width, int Height, int Line, double Baseline);

/// <summary>The analyzed sheet. Ink is the yes/no mask used for detection; Coverage (0 = paper, 1 = ink, row-major) gives the outline. CellPerSheetPixel converts sheet pixels into glyph-cell pixels.</summary>
public sealed record SheetAnalysis(bool[,] Ink, float[] Coverage, IReadOnlyList<DetectedLetter> Letters, double CellPerSheetPixel)
{
    /// <summary>Thickness of a typical pen stroke, in sheet pixels.</summary>
    public double StrokeWidth { get; init; } = 1;

    /// <summary>Height of a typical letter body, from its roof to its bottom, in sheet pixels.</summary>
    public double Body { get; init; } = 1;

    /// <summary>Typical body height of each line that has enough full letters. Handwritten lines differ a little in size.</summary>
    public IReadOnlyDictionary<int, double> LineBody { get; init; } = new Dictionary<int, double>();

    /// <summary>Dot radius and stem width shared by every tag (crown stroke) on the sheet, in sheet pixels. Zero when the sheet is not scribal.</summary>
    public double TagRadius { get; init; }

    public double TagStem { get; init; }

    /// <summary>Scribal (STaM) writing: square letters that hang from one line and carry tags.</summary>
    public bool IsScribal => TagRadius > 0;
}

/// <summary>Finds the letters in a sheet image and maps each one onto a glyph cell, aligned to the baseline.</summary>
public static class SheetAnalyzer
{
    private static readonly (int Dx, int Dy)[] Around =
        [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];

    private const int InkArgb = unchecked((int)0xFF000000);
    private const int PaperArgb = unchecked((int)0xFFFFFFFF);

    /// <summary>Resolution multiplier for tracing a letter's outline.</summary>
    private const int SmoothScale = 4;

    /// <summary>The traced outline is simplified to within this fraction of the cell height (under one font unit), so curves stay smooth at any size.</summary>
    private const double OutlineTolerance = 1 / 1500.0;

    /// <summary>Blur radius of one pass as a fraction of the pen width. Three passes are applied.</summary>
    private const double EdgeBlur = 0.035;

    /// <summary>A run of ink at least this wide (in pen widths) is the head or roof of a letter.</summary>
    private const double WideRun = 0.7;

    /// <summary>A run of ink up to this wide (in pen widths) can belong to a tag: its stem or its dot.</summary>
    private const double ThinRun = 0.65;

    /// <summary>Scribal (STaM) letters that do not end on the baseline: the finals and qof go below it, yod stops above it. They are sized like their neighbours.</summary>
    private const string OffBaseline = "ךןףץקי";

    /// <summary>Scribal letters with a thick part above the roof: the neck of lamed and the peak of chet.</summary>
    private const string Peaked = "לח";

    /// <summary>A sheet with at least this many tags is scribal writing, where every letter hangs from one line.</summary>
    private const int ScribalTags = 3;

    /// <summary>A crown stroke (tag): a thin stem that rises from the head of a letter to <see cref="Top"/> and ends there in a dot. Letter-box pixels.</summary>
    private sealed record Tag(Point Base, Point Top, double Radius, double StemWidth);

    /// <summary>Strokes closer than 2 * Grow pixels belong to the same letter.</summary>
    private const int Grow = 2;

    /// <summary>Regions with fewer ink pixels are noise.</summary>
    private const int MinInkPixels = 20;

    private sealed record Box(int X, int Y, int W, int H, int Ink)
    {
        public int Right => X + W;
        public int Bottom => Y + H;
        public double CenterX => X + W / 2.0;
        public double CenterY => Y + H / 2.0;
    }

    /// <summary>Detects letters in a binarized sheet. Lines run top to bottom; letters inside a line run right to left when <paramref name="rightToLeft"/> is set.</summary>
    public static SheetAnalysis Analyze(bool[,] ink, float[] coverage, FontMetrics metrics, bool rightToLeft)
    {
        var boxes = FindComponents(ink);
        if (boxes.Count == 0)
        {
            return new SheetAnalysis(ink, coverage, [], 1.0);
        }

        double typical = Median(boxes.Select(b => (double)b.H));
        var merged = MergeTouching(boxes, typical);

        var letters = new List<DetectedLetter>();
        var lines = GroupLines(merged, typical);
        for (int lineIndex = 0; lineIndex < lines.Count; lineIndex++)
        {
            var line = lines[lineIndex];
            double baseline = Median(line.Select(b => (double)b.Bottom));
            var ordered = rightToLeft ? line.OrderByDescending(b => b.CenterX) : line.OrderBy(b => b.CenterX);
            foreach (var b in ordered)
            {
                letters.Add(new DetectedLetter(b.X, b.Y, b.W, b.H, lineIndex, baseline));
            }
        }

        // A letter of typical height fills the cap height of the glyph cell.
        double capHeight = Math.Max(1, metrics.Baseline - metrics.CapTop);
        return Measure(new SheetAnalysis(ink, coverage, letters, capHeight / typical));
    }

    /// <summary>Builds a sheet from letter boxes the user or a splitter already found, in reading order. Used when automatic detection misses letters.</summary>
    public static SheetAnalysis FromBoxes(bool[,] ink, float[] coverage, FontMetrics metrics, IReadOnlyList<DetectedLetter> letters)
    {
        double typical = Math.Max(1, Median(letters.Select(l => (double)l.Height)));
        double capHeight = Math.Max(1, metrics.Baseline - metrics.CapTop);
        return Measure(new SheetAnalysis(ink, coverage, letters, capHeight / typical));
    }

    /// <summary>
    /// Tells the sheet which character each letter is (char.MinValue = unknown). On a scribal sheet the body height is then
    /// measured only on letters that stand on the baseline, so finals and yod come out in the same size as their neighbours.
    /// </summary>
    public static SheetAnalysis WithCharacters(SheetAnalysis sheet, IReadOnlyList<char> characters)
    {
        var bodies = new List<(int Line, double Body)>();
        for (int i = 0; i < sheet.Letters.Count && i < characters.Count && sheet.IsScribal; i++)
        {
            char c = characters[i];
            if (!AlignmentChecker.IsHebrewLetter(c) || OffBaseline.Contains(c))
            {
                continue;
            }

            var mask = Crop(sheet.Ink, sheet.Letters[i]);
            bodies.Add((sheet.Letters[i].Line, mask.GetLength(1) - RoofOf(c, mask, sheet.StrokeWidth)));
        }

        if (bodies.Count == 0)
        {
            return sheet;
        }

        var lines = bodies
            .GroupBy(b => b.Line)
            .Where(g => g.Count() >= 3)
            .ToDictionary(g => g.Key, g => Median(g.Select(b => b.Body)));
        return sheet with { Body = Math.Max(1, Median(bodies.Select(b => b.Body))), LineBody = lines };
    }

    /// <summary>
    /// Turns <paramref name="letter"/> into smooth vector outlines. The outline is the 50% boundary of the photo's
    /// coverage inside the letter box, placed on the glyph cell as one filled region.
    /// Scribal Hebrew letters hang from the x-height line; everything else stands on the baseline of its line.
    /// </summary>
    public static Glyph ToGlyph(char character, SheetAnalysis sheet, DetectedLetter letter, FontMetrics metrics)
    {
        var contours = sheet.IsScribal && AlignmentChecker.IsHebrewLetter(character)
            ? ScribalContours(character, sheet, letter, metrics)
            : BaselineContours(sheet, letter, metrics);

        var glyph = new Glyph(character, metrics.Width, metrics.Height);
        glyph.SetElements(contours.Count == 0
            ? []
            : [VectorSmoother.Smooth(VectorElement.Region(contours), 1, metrics.Height * OutlineTolerance)]);
        return glyph;
    }

    /// <summary>The letter at the sheet's cap-height scale, standing on the baseline of its line.</summary>
    private static List<Point[]> BaselineContours(SheetAnalysis sheet, DetectedLetter letter, FontMetrics metrics)
    {
        double scale = sheet.CellPerSheetPixel;
        double centerX = letter.X + letter.Width / 2.0;
        return TraceLetter(sheet, letter, [], null)
            .Select(c => c.Select(p => new Point(
                metrics.Width / 2.0 + (p.X - centerX) * scale,
                metrics.Baseline - (letter.Baseline - p.Y) * scale)).ToArray())
            .ToList();
    }

    /// <summary>
    /// A scribal letter keeps its drawn proportions: one scale puts its roof on the x-height line and its bottom on the baseline.
    /// Tags, the neck of lamed and the peak of chet rise above the roof. Finals and qof run below the baseline and yod stops
    /// above it, so these hang from the roof line at the size of their neighbours.
    /// Tags are redrawn as a clean stem with a dot, at the place and height they have in the photo.
    /// </summary>
    private static List<Point[]> ScribalContours(char character, SheetAnalysis sheet, DetectedLetter letter, FontMetrics metrics)
    {
        var mask = Crop(sheet.Ink, letter);
        int roofRow = RoofOf(character, mask, sheet.StrokeWidth);
        var erase = new bool[mask.GetLength(0), mask.GetLength(1)];
        var tags = FindTags(mask, roofRow, sheet.StrokeWidth, sheet.Body, erase)
            .Select(t => t with { Radius = sheet.TagRadius, StemWidth = sheet.TagStem })
            .ToList();

        var loops = TraceLetter(sheet, letter, tags, erase);
        if (loops.Count == 0)
        {
            return [];
        }

        double roof = letter.Y + roofRow;
        double bottom = loops.Max(c => c.Max(p => p.Y));
        double left = loops.Min(c => c.Min(p => p.X)), right = loops.Max(c => c.Max(p => p.X));
        double typical = sheet.LineBody.TryGetValue(letter.Line, out double lineBody) ? lineBody : sheet.Body;
        double height = OffBaseline.Contains(character) || bottom - roof < 1 ? typical : bottom - roof;
        double scale = Math.Max(1, metrics.Baseline - metrics.XHeightTop) / height;
        double centerX = (left + right) / 2;

        return loops
            .Select(c => c.Select(p => new Point(
                metrics.Width / 2.0 + (p.X - centerX) * scale,
                metrics.XHeightTop + (p.Y - roof) * scale)).ToArray())
            .ToList();
    }

    /// <summary>
    /// Outline of the letter's own ink in sheet pixels. Only coverage inside the letter's box is used,
    /// so neighbouring letters do not leak in. The coverage is blurred by a small fraction of the pen width, which
    /// smooths the paper grain on the edges and keeps the shape of the strokes.
    /// Pixels marked in <paramref name="erase"/> are cleared and <paramref name="tags"/> are drawn in their place.
    /// </summary>
    private static IReadOnlyList<Point[]> TraceLetter(SheetAnalysis sheet, DetectedLetter letter, IReadOnlyList<Tag> tags, bool[,]? erase)
    {
        const int pad = 4;
        int sheetWidth = sheet.Ink.GetLength(0), sheetHeight = sheet.Ink.GetLength(1);
        int w = letter.Width + 2 * pad, h = letter.Height + 2 * pad;
        var coverage = new float[w * h];
        for (int y = 0; y < letter.Height; y++)
        {
            for (int x = 0; x < letter.Width; x++)
            {
                int sx = letter.X + x, sy = letter.Y + y;
                if (sx >= 0 && sy >= 0 && sx < sheetWidth && sy < sheetHeight && erase?[x, y] != true)
                {
                    coverage[(y + pad) * w + x + pad] = sheet.Coverage[sy * sheetWidth + sx];
                }
            }
        }

        int bw = w * SmoothScale, bh = h * SmoothScale;
        int radius = Math.Max(SmoothScale, (int)Math.Round(sheet.StrokeWidth * SmoothScale * EdgeBlur));
        var fine = MaskOutliner.Blur(MaskOutliner.Upsample(coverage, w, h, SmoothScale), bw, bh, radius, 3);
        foreach (var tag in tags)
        {
            DrawTag(fine, bw, bh, pad, tag);
        }

        int originX = letter.X - pad, originY = letter.Y - pad;
        return MaskOutliner.TraceField(fine, bw, bh, SmoothScale)
            .Select(c => c.Select(p => new Point(p.X + originX, p.Y + originY)).ToArray())
            .ToArray();
    }

    /// <summary>Paints a tag into the fine coverage grid as a stem with a round dot on top. The stem starts a little inside the head so the two join.</summary>
    private static void DrawTag(float[] fine, int bw, int bh, int pad, Tag tag)
    {
        var dot = new Point(tag.Top.X, tag.Top.Y + tag.Radius);
        double half = tag.StemWidth / 2;
        double reach = Math.Max(tag.Radius, half) + 1;
        int x0 = Math.Max(0, (int)((Math.Min(tag.Base.X, dot.X) - reach + pad) * SmoothScale));
        int x1 = Math.Min(bw - 1, (int)((Math.Max(tag.Base.X, dot.X) + reach + pad) * SmoothScale));
        int y0 = Math.Max(0, (int)((Math.Min(tag.Base.Y, dot.Y) - reach + pad) * SmoothScale));
        int y1 = Math.Min(bh - 1, (int)((Math.Max(tag.Base.Y, dot.Y) + reach + pad) * SmoothScale));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                var p = new Point((x + 0.5) / SmoothScale - pad, (y + 0.5) / SmoothScale - pad);
                double distance = Math.Min(DistanceToSegment(p, tag.Base, dot) - half, (p - dot).Length - tag.Radius);
                float value = (float)Math.Clamp(0.5 - distance * SmoothScale, 0, 1);
                if (value > fine[y * bw + x])
                {
                    fine[y * bw + x] = value;
                }
            }
        }
    }

    /// <summary>Stroke thickness, body height and tag size of the sheet, measured before the characters are known.</summary>
    private static SheetAnalysis Measure(SheetAnalysis sheet)
    {
        if (sheet.Letters.Count == 0)
        {
            return sheet;
        }

        var masks = sheet.Letters.Select(l => Crop(sheet.Ink, l)).ToList();
        double stroke = Median(masks.Select(StrokeWidth));
        var roofs = masks.Select(m => Roof(m, stroke)).ToList();
        double body = Math.Max(1, Median(masks.Select((m, i) => (double)(m.GetLength(1) - roofs[i]))));
        var tags = masks.SelectMany((m, i) => FindTags(m, roofs[i], stroke, body, null)).ToList();
        bool scribal = tags.Count >= ScribalTags;
        return sheet with
        {
            StrokeWidth = stroke,
            Body = body,
            TagRadius = scribal ? Median(tags.Select(t => t.Radius)) : 0,
            // Photographed stems are hairlines; a floor keeps them visible at text sizes.
            TagStem = scribal ? Math.Max(Median(tags.Select(t => t.StemWidth)), 0.16 * stroke) : 0,
        };
    }

    private static bool[,] Crop(bool[,] ink, DetectedLetter letter)
    {
        int sheetWidth = ink.GetLength(0), sheetHeight = ink.GetLength(1);
        var mask = new bool[letter.Width, letter.Height];
        for (int y = 0; y < letter.Height; y++)
        {
            for (int x = 0; x < letter.Width; x++)
            {
                int sx = letter.X + x, sy = letter.Y + y;
                mask[x, y] = sx >= 0 && sy >= 0 && sx < sheetWidth && sy < sheetHeight && ink[sx, sy];
            }
        }

        return mask;
    }

    /// <summary>Thickness of the thickest stroke: twice the largest distance from ink to paper (chessboard distance, two passes).</summary>
    private static double StrokeWidth(bool[,] mask)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        var d = new int[w, h];
        int At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 0 : d[x, y];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                d[x, y] = mask[x, y] ? 1 + Math.Min(Math.Min(At(x - 1, y), At(x, y - 1)), Math.Min(At(x - 1, y - 1), At(x + 1, y - 1))) : 0;
            }
        }

        int deepest = 0;
        for (int y = h - 1; y >= 0; y--)
        {
            for (int x = w - 1; x >= 0; x--)
            {
                if (mask[x, y])
                {
                    d[x, y] = Math.Min(d[x, y], 1 + Math.Min(Math.Min(At(x + 1, y), At(x, y + 1)), Math.Min(At(x + 1, y + 1), At(x - 1, y + 1))));
                    deepest = Math.Max(deepest, d[x, y]);
                }
            }
        }

        return Math.Max(1, 2 * deepest - 1);
    }

    /// <summary>Ink runs of one row as (start, length).</summary>
    private static List<(int Start, int Length)> Runs(bool[,] mask, int y)
    {
        int w = mask.GetLength(0);
        var runs = new List<(int, int)>();
        int start = -1;
        for (int x = 0; x <= w; x++)
        {
            bool ink = x < w && mask[x, y];
            if (ink && start < 0)
            {
                start = x;
            }
            else if (!ink && start >= 0)
            {
                runs.Add((start, x - start));
                start = -1;
            }
        }

        return runs;
    }

    private static int RoofOf(char character, bool[,] mask, double stroke) =>
        Peaked.Contains(character) ? RoofBelowPeak(mask, stroke) : Roof(mask, stroke);

    /// <summary>
    /// Row where the body of the letter starts. Tags and corner spurs above it are much narrower than a pen stroke,
    /// so the roof is the first row that holds a wide run of ink for several rows.
    /// </summary>
    private static int Roof(bool[,] mask, double stroke)
    {
        int h = mask.GetLength(1);
        var longest = new int[h];
        for (int y = 0; y < h; y++)
        {
            longest[y] = Runs(mask, y).Select(r => r.Length).DefaultIfEmpty(0).Max();
        }

        double wide = WideRun * stroke, start = 0.35 * stroke;
        int hold = Math.Max(2, (int)(stroke / 4));
        for (int y = 0; y < h; y++)
        {
            bool held = true;
            for (int k = 0; k < hold && y + k < h && held; k++)
            {
                held = longest[y + k] >= wide;
            }

            if (!held)
            {
                continue;
            }

            // The top edge of the roof is slightly slanted or rounded, so step up to where it begins.
            while (y > 0 && longest[y - 1] >= start)
            {
                y--;
            }

            return y;
        }

        return 0;
    }

    /// <summary>
    /// Roof of a letter that carries a thick part above it (lamed, scribal chet). The roof is where the ink in a row
    /// grows the most, which is where the neck or the peak meets the wide roof stroke.
    /// </summary>
    private static int RoofBelowPeak(bool[,] mask, double stroke)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        var count = new int[h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (mask[x, y])
                {
                    count[y]++;
                }
            }
        }

        int span = Math.Max(2, (int)(stroke / 6));
        double Average(int from, int to)
        {
            double sum = 0;
            for (int y = Math.Max(0, from); y < Math.Min(h, to); y++)
            {
                sum += count[y];
            }

            return sum / span;
        }

        int best = 0;
        double bestJump = double.MinValue;
        for (int y = 0; y < h * 0.7; y++)
        {
            double jump = Average(y, y + span) - Average(y - span, y);
            if (jump > bestJump)
            {
                bestJump = jump;
                best = y;
            }
        }

        return best;
    }

    /// <summary>
    /// Finds the tags above the roof: thin ink that ends in a dot, either on a stem or floating where the stem is too faint to see.
    /// Their pixels (and the faint edge around them) are marked in <paramref name="erase"/> so they can be redrawn cleanly.
    /// </summary>
    private static List<Tag> FindTags(bool[,] mask, int roof, double stroke, double body, bool[,]? erase)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        var tags = new List<Tag>();
        if (roof <= 0)
        {
            return tags;
        }

        // Thin ink: runs clearly narrower than a pen stroke.
        var thin = new bool[w, roof];
        for (int y = 0; y < roof; y++)
        {
            foreach (var (start, length) in Runs(mask, y))
            {
                if (length <= ThinRun * stroke)
                {
                    for (int x = start; x < start + length; x++)
                    {
                        thin[x, y] = true;
                    }
                }
            }
        }

        var seen = new bool[w, roof];
        var queue = new Queue<(int X, int Y)>();
        for (int sy = 0; sy < roof; sy++)
        {
            for (int sx = 0; sx < w; sx++)
            {
                if (!thin[sx, sy] || seen[sx, sy])
                {
                    continue;
                }

                var pixels = new List<(int X, int Y)>();
                seen[sx, sy] = true;
                queue.Enqueue((sx, sy));
                while (queue.Count > 0)
                {
                    var (cx, cy) = queue.Dequeue();
                    pixels.Add((cx, cy));
                    foreach (var (dx, dy) in Around)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx >= 0 && ny >= 0 && nx < w && ny < roof && thin[nx, ny] && !seen[nx, ny])
                        {
                            seen[nx, ny] = true;
                            queue.Enqueue((nx, ny));
                        }
                    }
                }

                if (ReadTag(mask, pixels, roof, stroke, body, erase) is { } tag)
                {
                    tags.Add(tag);
                }
            }
        }

        return tags;
    }

    /// <summary>Decides whether a piece of thin ink above the roof is a tag, and measures it.</summary>
    private static Tag? ReadTag(bool[,] mask, List<(int X, int Y)> pixels, int roof, double stroke, double body, bool[,]? erase)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        int top = pixels.Min(p => p.Y), bottom = pixels.Max(p => p.Y);
        int rows = bottom - top + 1;
        var min = Enumerable.Repeat(int.MaxValue, rows).ToArray();
        var max = Enumerable.Repeat(int.MinValue, rows).ToArray();
        var count = new int[rows];
        foreach (var (x, y) in pixels)
        {
            min[y - top] = Math.Min(min[y - top], x);
            max[y - top] = Math.Max(max[y - top], x);
            count[y - top]++;
        }

        // The dot is the widest part and sits at the top.
        int dotRow = 0;
        for (int r = 1; r < Math.Ceiling(rows * 0.6); r++)
        {
            if (count[r] > count[dotRow])
            {
                dotRow = r;
            }
        }

        int dotWidth = count[dotRow];
        int neck = dotRow == rows - 1 ? dotWidth : count.Skip(dotRow + 1).Min();
        bool hasStem = neck <= 0.6 * dotWidth;

        // A dot whose stem is too faint to see has paper right under it.
        bool floating = bottom + 1 < h;
        for (int x = Math.Max(0, min[^1] - 1); floating && x <= Math.Min(w - 1, max[^1] + 1); x++)
        {
            floating = !mask[x, bottom + 1];
        }

        // A tag stands clearly above the roof; corner spurs are short and widest at their base.
        if (dotWidth < 0.25 * stroke || !(hasStem || floating) || roof - top < 0.2 * body)
        {
            return null;
        }

        // Follow the stem from the dot down to the head it stands on. It may be broken, and the head may start below the roof row.
        double dotCentre = (min[dotRow] + max[dotRow] + 1) / 2.0;
        var own = pixels.Where(p => p.Y <= top + dotRow).ToList();
        var stemWidths = new List<double>();
        double stemX = dotCentre;
        double reach = Math.Max(2, 0.15 * stroke);
        int baseRow = roof;
        for (int y = top + dotRow + 1; y < Math.Min(h, roof + (int)stroke); y++)
        {
            var under = Runs(mask, y).Where(r => r.Start <= stemX + reach && r.Start + r.Length >= stemX - reach).ToList();
            if (under.Count == 0)
            {
                continue;
            }

            var run = under.MinBy(r => Math.Abs(r.Start + r.Length / 2.0 - stemX));
            if (run.Length > ThinRun * stroke)
            {
                baseRow = y;
                break;
            }

            for (int x = run.Start; x < run.Start + run.Length; x++)
            {
                own.Add((x, y));
            }

            stemX = run.Start + run.Length / 2.0;
            if (run.Length <= 0.6 * dotWidth)
            {
                stemWidths.Add(run.Length);
            }
        }

        if (erase is not null)
        {
            // Two more pixels around the tag hold its faint edge. Ink that is not part of the tag, and the head below it, stay.
            var ownSet = own.ToHashSet();
            foreach (var (x, y) in own)
            {
                for (int ny = Math.Max(0, y - 2); ny <= Math.Min(Math.Min(h, baseRow) - 1, y + 2); ny++)
                {
                    for (int nx = Math.Max(0, x - 2); nx <= Math.Min(w - 1, x + 2); nx++)
                    {
                        if (!mask[nx, ny] || ownSet.Contains((nx, ny)))
                        {
                            erase[nx, ny] = true;
                        }
                    }
                }
            }
        }

        double radius = dotWidth / 2.0;
        double stemWidth = stemWidths.Count > 0 ? Median(stemWidths) : 0.14 * stroke;
        return new Tag(new Point(stemX, baseRow + 0.15 * stroke), new Point(dotCentre, top), radius, stemWidth);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        Vector ab = b - a;
        double length2 = ab.LengthSquared;
        double t = length2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / length2, 0, 1);
        return (p - new Point(a.X + ab.X * t, a.Y + ab.Y * t)).Length;
    }


    /// <summary>Creates a scaled, pixel-exact picture of a glyph for the assignment dialog.</summary>
    public static ImageSource CreatePreview(Glyph glyph, int scale)
    {
        int w = glyph.Width * scale, h = glyph.Height * scale;
        var argb = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                argb[y * w + x] = glyph.IsInk(x / scale, y / scale) ? InkArgb : PaperArgb;
            }
        }

        var bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, w, h), argb, w * 4, 0);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Bounding boxes of 8-connected ink regions.</summary>
    private static List<Box> FindComponents(bool[,] ink)
    {
        int w = ink.GetLength(0), h = ink.GetLength(1);
        var mask = Dilate(ink, Grow);
        var visited = new bool[w, h];
        var boxes = new List<Box>();
        var queue = new Queue<(int X, int Y)>();

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!mask[x, y] || visited[x, y])
                {
                    continue;
                }

                int minX = x, maxX = x, minY = y, maxY = y, inkCount = 0;
                visited[x, y] = true;
                queue.Enqueue((x, y));
                while (queue.Count > 0)
                {
                    var (cx, cy) = queue.Dequeue();
                    if (ink[cx, cy])
                    {
                        inkCount++;
                    }

                    minX = Math.Min(minX, cx);
                    maxX = Math.Max(maxX, cx);
                    minY = Math.Min(minY, cy);
                    maxY = Math.Max(maxY, cy);
                    foreach (var (dx, dy) in Around)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h || !mask[nx, ny] || visited[nx, ny])
                        {
                            continue;
                        }

                        visited[nx, ny] = true;
                        queue.Enqueue((nx, ny));
                    }
                }

                if (inkCount < MinInkPixels)
                {
                    continue;
                }

                // The mask grew each stroke by Grow pixels, so shrink the box back to the ink.
                int x0 = minX + Grow, y0 = minY + Grow;
                boxes.Add(new Box(x0, y0, Math.Max(1, maxX - minX + 1 - 2 * Grow), Math.Max(1, maxY - minY + 1 - 2 * Grow), inkCount));
            }
        }

        return boxes;
    }

    private static bool[,] Dilate(bool[,] ink, int radius)
    {
        int w = ink.GetLength(0), h = ink.GetLength(1);
        var mask = new bool[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!ink[x, y])
                {
                    continue;
                }

                for (int dy = -radius; dy <= radius; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h)
                    {
                        continue;
                    }

                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int nx = x + dx;
                        if (nx >= 0 && nx < w)
                        {
                            mask[nx, ny] = true;
                        }
                    }
                }
            }
        }

        return mask;
    }

    /// <summary>Joins parts of one letter (a dot, a broken stroke) when they overlap horizontally and nearly touch vertically.</summary>
    private static List<Box> MergeTouching(List<Box> boxes, double typical)
    {
        var list = new List<Box>(boxes);
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < list.Count && !merged; i++)
            {
                for (int j = i + 1; j < list.Count && !merged; j++)
                {
                    if (ShouldMerge(list[i], list[j], typical))
                    {
                        list[i] = Union(list[i], list[j]);
                        list.RemoveAt(j);
                        merged = true;
                    }
                }
            }
        }

        return list;
    }

    private static bool ShouldMerge(Box a, Box b, double typical)
    {
        int overlapX = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        int gapY = Math.Max(a.Y, b.Y) - Math.Min(a.Bottom, b.Bottom);
        return overlapX >= Math.Min(a.W, b.W) / 2.0 && gapY <= typical * 0.25;
    }

    private static Box Union(Box a, Box b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new Box(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y, a.Ink + b.Ink);
    }

    /// <summary>Groups boxes into text lines, top to bottom. A box joins a line when it overlaps the line's vertical span, so tall letters stay with their row.</summary>
    private static List<List<Box>> GroupLines(List<Box> boxes, double typical)
    {
        var lines = new List<List<Box>>();
        foreach (var box in boxes.OrderBy(b => b.CenterY))
        {
            var target = lines.FirstOrDefault(line => VerticalOverlap(line, box) >= box.H * 0.3);
            if (target is not null)
            {
                target.Add(box);
            }
            else
            {
                lines.Add([box]);
            }
        }

        return lines;
    }

    private static double VerticalOverlap(List<Box> line, Box box)
    {
        int top = line.Min(b => b.Y);
        int bottom = line.Max(b => b.Bottom);
        return Math.Min(bottom, box.Bottom) - Math.Max(top, box.Y);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
