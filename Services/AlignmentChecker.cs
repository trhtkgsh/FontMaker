using FontMaker.Models;

namespace FontMaker.Services;

public sealed record AlignmentIssue(char Character, string Message);

/// <summary>
/// Checks each drawn glyph against the project lines: baseline, cap height and x-height.
/// Empty glyphs are skipped, since they are simply not drawn yet.
/// </summary>
public static class AlignmentChecker
{
    private const string Capitals = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string LowerX = "acemnorsuvwxzgpqy";
    private const string Round = "OCGQSoecs0";
    private const string Descenders = "gjpqy";
    private const string SkipBaseline = "Q";
    private const string HebrewTall = "טלףץ";
    private const string HebrewDescenders = "קךן";

    public static bool IsHebrewLetter(char c) => c >= '\u05D0' && c <= '\u05EA';

    /// <summary>Yod is a short letter: it fills the band from the x-height line (green) down to the middle line (yellow).</summary>
    public static bool HasBand(char c) => c == 'י';

    public static List<AlignmentIssue> Check(IEnumerable<Glyph> glyphs, FontMetrics m)
    {
        var issues = new List<AlignmentIssue>();
        foreach (var glyph in glyphs)
        {
            if (glyph.Character != ' ' && !glyph.IsEmpty)
            {
                CheckGlyph(glyph, m, issues);
            }
        }

        return issues;
    }

    /// <summary>Returns the line the top of the character should sit on (null = not checked) and whether its bottom must sit on the baseline.</summary>
    public static void GetRules(char c, FontMetrics m, out int? expectedTop, out bool checkBaseline)
    {
        if (HasBand(c))
        {
            expectedTop = m.XHeightTop;
            checkBaseline = false;
            return;
        }

        // Hebrew has three heights: tall letters reach the cap line, descenders hang below the baseline, and the rest are average (x-height).
        if (IsHebrewLetter(c))
        {
            expectedTop = HebrewTall.Contains(c) ? m.CapTop : m.XHeightTop;
            checkBaseline = !HebrewDescenders.Contains(c);
            return;
        }

        expectedTop = Capitals.Contains(c) ? m.CapTop : LowerX.Contains(c) ? m.XHeightTop : null;
        checkBaseline = char.IsAsciiLetterOrDigit(c) && !Descenders.Contains(c) && !SkipBaseline.Contains(c);
    }

    private static void CheckGlyph(Glyph glyph, FontMetrics m, List<AlignmentIssue> issues)
    {
        char c = glyph.Character;
        GlyphMath.TryGetInkBounds(glyph, out int minX, out int minY, out int maxX, out int maxY);

        if (minX == 0 || minY == 0 || maxX == glyph.Width - 1 || maxY == glyph.Height - 1)
        {
            issues.Add(new AlignmentIssue(c, "האות נוגעת בשפת התא - ייתכן שהיא תיחתך"));
        }

        int tolerance = Round.Contains(c) ? 1 : 0;

        GetRules(c, m, out int? expectedTop, out bool checkBaseline);
        if (expectedTop is int top && Math.Abs(minY - top) > tolerance)
        {
            issues.Add(new AlignmentIssue(c, $"ראש האות לא מיושר לקו הגובה (סטייה של {Math.Abs(minY - top)} פיקסלים)"));
        }

        if (checkBaseline && Math.Abs(maxY - (m.Baseline - 1)) > tolerance)
        {
            issues.Add(new AlignmentIssue(c, $"תחתית האות לא נוגעת בקו הבסיס (סטייה של {Math.Abs(maxY - (m.Baseline - 1))} פיקסלים)"));
        }
    }
}
