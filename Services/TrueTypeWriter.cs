using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>Writes an installable TrueType (.ttf) font whose outlines are the traced vector shapes of each glyph.</summary>
public static class TrueTypeWriter
{
    private const int UnitsPerEm = 1000;
    private const uint HeadMagic = 0x5F0F3CF5;
    private const uint ChecksumMagic = 0xB1B0AFBA;

    /// <param name="emPixels">Canvas pixels per em. Imported base fonts pass their own em so the glyph proportions match the source; 0 uses the cell height.</param>
    public static void Write(string path, string fontName, FontMetrics m, IReadOnlyDictionary<char, Glyph> glyphs, double emPixels = 0)
    {
        double scale = (double)UnitsPerEm / (emPixels > 0 ? emPixels : m.Height);
        var codes = glyphs.Keys
            .Where(c => !char.IsSurrogate(c) && c <= 0xFFFF)
            .Select(c => (int)c)
            .Order()
            .ToList();

        // Glyph 0 is .notdef and stays empty. Glyph N+1 maps to codes[N].
        var infos = new List<GlyphInfo> { GlyphInfo.Empty(UnitsPerEm / 2) };
        var markKinds = new Dictionary<int, MarkKind>();
        foreach (int code in codes)
        {
            var info = BuildGlyph(glyphs[(char)code], m, scale);
            if (IsMark(code))
            {
                // Marks take no advance; GPOS moves them onto their base letter.
                info = info with { Advance = 0 };
                if (info.HasContours)
                {
                    markKinds[infos.Count] = ClassifyMark(code);
                }
            }

            infos.Add(info);
        }

        var glyf = new Be();
        var loca = new List<uint>();
        foreach (var info in infos)
        {
            loca.Add((uint)glyf.Length);
            glyf.Bytes(info.Data);
        }

        loca.Add((uint)glyf.Length);

        var contoured = infos.Where(i => i.HasContours).ToList();
        int xMin = contoured.Count == 0 ? 0 : contoured.Min(i => i.XMin);
        int yMin = contoured.Count == 0 ? 0 : contoured.Min(i => i.YMin);
        int xMax = contoured.Count == 0 ? 0 : contoured.Max(i => i.XMax);
        int yMax = contoured.Count == 0 ? 0 : contoured.Max(i => i.YMax);
        int ascender = (int)Math.Round(m.Baseline * scale);
        int descender = -(int)Math.Round((m.Height - m.Baseline) * scale);
        int numGlyphs = infos.Count;

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["OS/2"] = BuildOs2(ascender, descender, codes),
            ["cmap"] = BuildCmap(codes),
            ["glyf"] = glyf.ToArray(),
            ["head"] = BuildHead(xMin, yMin, xMax, yMax),
            ["hhea"] = BuildHhea(ascender, descender, infos),
            ["hmtx"] = BuildHmtx(infos),
            ["loca"] = BuildLoca(loca),
            ["maxp"] = BuildMaxp(infos, numGlyphs),
            ["name"] = BuildName(fontName),
            ["post"] = BuildPost(),
        };
        if (markKinds.Count > 0)
        {
            tables["GPOS"] = BuildGpos(infos, markKinds);
        }

        var file = new Be();
        int tableCount = tables.Count;
        int searchRange = 16 * (1 << (int)Math.Floor(Math.Log2(tableCount)));
        file.U32(0x00010000);
        file.U16(tableCount);
        file.U16(searchRange);
        file.U16((int)Math.Floor(Math.Log2(tableCount)));
        file.U16(tableCount * 16 - searchRange);

        int offset = 12 + 16 * tableCount;
        var offsets = new Dictionary<string, int>();
        foreach (var (tag, data) in tables)
        {
            offsets[tag] = offset;
            file.Bytes(Encoding.ASCII.GetBytes(tag));
            file.U32(Checksum(data));
            file.U32((uint)offset);
            file.U32((uint)data.Length);
            offset += Pad4(data.Length);
        }

        foreach (var (_, data) in tables)
        {
            file.Bytes(data);
            file.Pad();
        }

        byte[] bytes = file.ToArray();
        int headOffset = offsets["head"];
        Array.Clear(bytes, headOffset + 8, 4);
        uint adjustment = ChecksumMagic - Checksum(bytes);
        bytes[headOffset + 8] = (byte)(adjustment >> 24);
        bytes[headOffset + 9] = (byte)(adjustment >> 16);
        bytes[headOffset + 10] = (byte)(adjustment >> 8);
        bytes[headOffset + 11] = (byte)adjustment;

        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Traces the glyph's vectors at higher resolution, so curves keep their smooth shape in the font.</summary>
    private const int TraceSupersample = 8;

    private static GlyphInfo BuildGlyph(Glyph glyph, FontMetrics m, double scale)
    {
        // Filled regions (sheet imports) keep their smooth outlines when they are fully exported.
        // Stroke glyphs and parts outside the cell that are not allowed to overflow are rasterized and traced.
        var cell = new Rect(0, 0, glyph.Width, glyph.Height);
        var contours = glyph.Elements.Count > 0
            && glyph.Elements.All(e => e.Kind == VectorKind.Fill && (e.AllowOverflow || e.IsInside(cell)))
            ? FillContours(glyph, m, scale)
            : TracedContours(glyph, m, scale);
        if (contours.Count == 0)
        {
            return GlyphInfo.Empty(glyph.Source is { } blank
                ? (int)Math.Round(blank.Advance * scale)
                : Math.Max(0, (int)Math.Round(GlyphMath.Advance(glyph, m.Spacing) * scale)));
        }

        // Imported glyphs keep the font's own origin, so the outline sits at the same offset from its origin as in the source.
        // Other glyphs move their ink to x = 0 and add spacing, so they never overlap the neighbour even when the outline is wider than the pixel mask.
        int shiftX = glyph.Source is { } source
            ? (int)Math.Round(source.OriginX * scale)
            : contours.Min(c => c.Min(p => p.X));
        if (shiftX != 0)
        {
            contours = contours.Select(c => c.Select(p => (X: p.X - shiftX, p.Y)).ToList()).ToList();
        }

        int xMin = contours.Min(c => c.Min(p => p.X));
        int yMin = contours.Min(c => c.Min(p => p.Y));
        int xMax = contours.Max(c => c.Max(p => p.X));
        int yMax = contours.Max(c => c.Max(p => p.Y));
        int advance = glyph.Source is { } metrics
            ? (int)Math.Round(metrics.Advance * scale)
            : xMax + (int)Math.Round(m.Spacing * scale);
        int pointCount = contours.Sum(c => c.Count);

        var b = new Be();
        b.I16(contours.Count);
        b.I16(xMin);
        b.I16(yMin);
        b.I16(xMax);
        b.I16(yMax);

        int end = -1;
        foreach (var contour in contours)
        {
            end += contour.Count;
            b.U16(end);
        }

        b.U16(0);

        // Every point is on-curve and stored as a 16-bit delta, so no short-vector flags are needed.
        for (int i = 0; i < pointCount; i++)
        {
            b.U8(0x01);
        }

        int previous = 0;
        foreach (var contour in contours)
        {
            foreach (var p in contour)
            {
                b.I16(p.X - previous);
                previous = p.X;
            }
        }

        previous = 0;
        foreach (var contour in contours)
        {
            foreach (var p in contour)
            {
                b.I16(p.Y - previous);
                previous = p.Y;
            }
        }

        b.Pad();
        return new GlyphInfo(advance, true, xMin, yMin, xMax, yMax, pointCount, contours.Count, b.ToArray());
    }

    /// <summary>Outlines of filled regions in font units. Pixel y grows downward, font y grows upward, and the baseline maps to y = 0.</summary>
    private static List<List<(int X, int Y)>> FillContours(Glyph glyph, FontMetrics m, double scale)
    {
        var result = new List<List<(int X, int Y)>>();
        foreach (var contour in glyph.Elements.SelectMany(e => e.Contours))
        {
            var points = new List<(int X, int Y)>();
            foreach (var p in contour)
            {
                var q = ((int)Math.Round(p.X * scale), (int)Math.Round((m.Baseline - p.Y) * scale));
                if (points.Count == 0 || points[^1] != q)
                {
                    points.Add(q);
                }
            }

            if (points.Count > 1 && points[0] == points[^1])
            {
                points.RemoveAt(points.Count - 1);
            }

            if (points.Count >= 3)
            {
                result.Add(points);
            }
        }

        return result;
    }

    /// <summary>
    /// Rasterizes stroke glyphs at higher resolution and traces their outlines in font units.
    /// The area is the cell plus any elements that allow overflow, so their outside parts are kept.
    /// </summary>
    private static List<List<(int X, int Y)>> TracedContours(Glyph glyph, FontMetrics m, double scale)
    {
        var cell = new Rect(0, 0, glyph.Width, glyph.Height);
        var area = ExportArea(glyph, cell);
        int hiWidth = (int)area.Width * TraceSupersample;
        int hiHeight = (int)area.Height * TraceSupersample;
        var hi = VectorRasterizer.Rasterize(glyph.Elements, area, cell, TraceSupersample);
        return VectorTracer.TraceOutlines(hi, hiWidth, hiHeight)
            .Where(l => l.Count >= 3)
            .Select(l => l
                .Select(p =>
                {
                    double x = p.X / (double)TraceSupersample + area.Left;
                    double y = p.Y / (double)TraceSupersample + area.Top;
                    return (X: (int)Math.Round(x * scale), Y: (int)Math.Round((m.Baseline - y) * scale));
                })
                .ToList())
            .ToList();
    }

    /// <summary>The cell widened to whole-pixel bounds that include every element that allows overflow.</summary>
    private static Rect ExportArea(Glyph glyph, Rect cell)
    {
        var area = cell;
        foreach (var element in glyph.Elements.Where(e => e.AllowOverflow))
        {
            area.Union(element.Bounds);
        }

        double left = Math.Floor(area.Left);
        double top = Math.Floor(area.Top);
        return new Rect(left, top, Math.Ceiling(area.Right) - left, Math.Ceiling(area.Bottom) - top);
    }


    /// <summary>Where a combining mark sits relative to its base letter: above it, below it, or inside it (dagesh).</summary>
    private enum MarkKind
    {
        Above = 0,
        Below = 1,
        Center = 2,
    }

    /// <summary>Hebrew points that sit under the letter. Every other combining mark sits above it.</summary>
    private static readonly HashSet<int> BelowMarks = new()
    {
        0x0596, 0x0598, 0x059A, 0x05A5, 0x05A6, 0x05AA, 0x05AD,
        0x05B0, 0x05B1, 0x05B2, 0x05B3, 0x05B4, 0x05B5, 0x05B6, 0x05B8, 0x05BB,
        0x05C5, 0x05C7,
    };

    private static bool IsMark(int code) =>
        CharUnicodeInfo.GetUnicodeCategory((char)code) == UnicodeCategory.NonSpacingMark;

    private static MarkKind ClassifyMark(int code) =>
        code == 0x05BC ? MarkKind.Center : BelowMarks.Contains(code) ? MarkKind.Below : MarkKind.Above;

    /// <summary>
    /// GPOS positioning for marks. MarkBasePos centers each mark on its base letter, above or below it.
    /// MarkMarkPos stacks a mark on an earlier mark on the same side, so a vowel and a cantillation sign do not overlap.
    /// </summary>
    private static byte[] BuildGpos(List<GlyphInfo> infos, IReadOnlyDictionary<int, MarkKind> markKinds)
    {
        var markGids = markKinds.Keys.Order().ToList();
        var baseGids = Enumerable.Range(1, infos.Count - 1)
            .Where(g => infos[g].HasContours && !markKinds.ContainsKey(g))
            .ToList();
        var stackGids = markGids.Where(g => markKinds[g] != MarkKind.Center).ToList();

        var markBaseMarks = markGids.Select(g =>
        {
            var info = infos[g];
            var kind = markKinds[g];
            int cx = (info.XMin + info.XMax) / 2;
            var point = kind switch
            {
                MarkKind.Above => (cx, info.YMin),
                MarkKind.Below => (cx, info.YMax),
                _ => (cx, (info.YMin + info.YMax) / 2),
            };
            return (Gid: g, Class: (int)kind, Point: point);
        }).ToList();

        var markBaseBases = baseGids.Select(g =>
        {
            var info = infos[g];
            int cx = (info.XMin + info.XMax) / 2;
            return (Gid: g, Points: new (int X, int Y)?[]
            {
                (cx, info.YMax),
                // Below-marks hang from the baseline, as in the source font, not from the glyph's own bottom edge.
                (cx, 0),
                (cx, (info.YMin + info.YMax) / 2),
            });
        }).ToList();

        var stackMarks = stackGids.Select(g =>
        {
            var info = infos[g];
            int cx = (info.XMin + info.XMax) / 2;
            bool above = markKinds[g] == MarkKind.Above;
            return (Gid: g, Class: above ? 0 : 1, Point: above ? (cx, info.YMin) : (cx, info.YMax));
        }).ToList();

        var stackBases = stackGids.Select(g =>
        {
            var info = infos[g];
            int cx = (info.XMin + info.XMax) / 2;
            bool above = markKinds[g] == MarkKind.Above;
            (int X, int Y)? top = above ? (cx, info.YMax) : null;
            (int X, int Y)? bottom = above ? null : (cx, info.YMin);
            return (Gid: g, Points: new[] { top, bottom });
        }).ToList();

        var lookups = new List<byte[]>
        {
            BuildLookup(4, BuildMarkAttachment(markBaseMarks, markBaseBases, 3)),
            BuildLookup(6, BuildMarkAttachment(stackMarks, stackBases, 2)),
        };

        var lookupList = new Be();
        lookupList.U16(lookups.Count);
        int lookupOffset = 2 + 2 * lookups.Count;
        foreach (var lookup in lookups)
        {
            lookupList.U16(lookupOffset);
            lookupOffset += lookup.Length;
        }

        foreach (var lookup in lookups)
        {
            lookupList.Bytes(lookup);
        }

        var features = new Be();
        features.U16(2);
        features.Bytes(Encoding.ASCII.GetBytes("mark"));
        features.U16(14);
        features.Bytes(Encoding.ASCII.GetBytes("mkmk"));
        features.U16(20);
        features.U16(0);
        features.U16(1);
        features.U16(0);
        features.U16(0);
        features.U16(1);
        features.U16(1);

        var script = new Be();
        script.U16(4);
        script.U16(0);
        script.U16(0);
        script.U16(0xFFFF);
        script.U16(2);
        script.U16(0);
        script.U16(1);
        byte[] scriptBytes = script.ToArray();

        var scripts = new Be();
        scripts.U16(2);
        scripts.Bytes(Encoding.ASCII.GetBytes("DFLT"));
        scripts.U16(14);
        scripts.Bytes(Encoding.ASCII.GetBytes("hebr"));
        scripts.U16(14 + scriptBytes.Length);
        scripts.Bytes(scriptBytes);
        scripts.Bytes(scriptBytes);

        byte[] scriptList = scripts.ToArray();
        byte[] featureList = features.ToArray();
        int featureListOffset = 10 + scriptList.Length;
        int lookupListOffset = featureListOffset + featureList.Length;

        var b = new Be();
        b.U16(1);
        b.U16(0);
        b.U16(10);
        b.U16(featureListOffset);
        b.U16(lookupListOffset);
        b.Bytes(scriptList);
        b.Bytes(featureList);
        b.Bytes(lookupList.ToArray());
        return b.ToArray();
    }

    private static byte[] BuildLookup(int type, byte[] subtable)
    {
        var b = new Be();
        b.U16(type);
        b.U16(0);
        b.U16(1);
        b.U16(8);
        b.Bytes(subtable);
        return b.ToArray();
    }

    /// <summary>MarkBasePos and MarkMarkPos format 1 share one layout: two coverages and two anchor arrays.</summary>
    private static byte[] BuildMarkAttachment(
        List<(int Gid, int Class, (int X, int Y) Point)> attachers,
        List<(int Gid, (int X, int Y)?[] Points)> bases,
        int classCount)
    {
        byte[] attachCoverage = BuildCoverage(attachers.Select(a => a.Gid).ToList());
        byte[] baseCoverage = BuildCoverage(bases.Select(x => x.Gid).ToList());
        byte[] attachArray = BuildMarkArray(attachers);
        byte[] baseArray = BuildBaseArray(bases, classCount);

        int coverage1Offset = 12;
        int coverage2Offset = coverage1Offset + attachCoverage.Length;
        int array1Offset = coverage2Offset + baseCoverage.Length;
        int array2Offset = array1Offset + attachArray.Length;

        var b = new Be();
        b.U16(1);
        b.U16(coverage1Offset);
        b.U16(coverage2Offset);
        b.U16(classCount);
        b.U16(array1Offset);
        b.U16(array2Offset);
        b.Bytes(attachCoverage);
        b.Bytes(baseCoverage);
        b.Bytes(attachArray);
        b.Bytes(baseArray);
        return b.ToArray();
    }

    private static byte[] BuildCoverage(List<int> glyphIds)
    {
        var b = new Be();
        b.U16(1);
        b.U16(glyphIds.Count);
        foreach (int gid in glyphIds)
        {
            b.U16(gid);
        }

        return b.ToArray();
    }

    private static byte[] BuildMarkArray(List<(int Gid, int Class, (int X, int Y) Point)> marks)
    {
        var b = new Be();
        b.U16(marks.Count);
        int anchorOffset = 2 + 4 * marks.Count;
        for (int i = 0; i < marks.Count; i++)
        {
            b.U16(marks[i].Class);
            b.U16(anchorOffset + 6 * i);
        }

        foreach (var mark in marks)
        {
            WriteAnchor(b, mark.Point);
        }

        return b.ToArray();
    }

    /// <summary>Each base record holds one anchor offset per class; a null offset means the base has no anchor for that class.</summary>
    private static byte[] BuildBaseArray(List<(int Gid, (int X, int Y)?[] Points)> bases, int classCount)
    {
        var offsets = new List<int>();
        var anchors = new List<(int X, int Y)>();
        int next = 2 + 2 * classCount * bases.Count;
        foreach (var (_, points) in bases)
        {
            foreach (var point in points)
            {
                if (point is { } p)
                {
                    offsets.Add(next);
                    anchors.Add(p);
                    next += 6;
                }
                else
                {
                    offsets.Add(0);
                }
            }
        }

        var b = new Be();
        b.U16(bases.Count);
        foreach (int offset in offsets)
        {
            b.U16(offset);
        }

        foreach (var anchor in anchors)
        {
            WriteAnchor(b, anchor);
        }

        return b.ToArray();
    }

    private static void WriteAnchor(Be b, (int X, int Y) point)
    {
        b.U16(1);
        b.I16(point.X);
        b.I16(point.Y);
    }

    private static byte[] BuildHead(int xMin, int yMin, int xMax, int yMax)
    {
        var b = new Be();
        b.U32(0x00010000);
        b.U32(0x00010000);
        b.U32(0);
        b.U32(HeadMagic);
        b.U16(0x000B);
        b.U16(UnitsPerEm);
        b.U32(0);
        b.U32(0);
        b.U32(0);
        b.U32(0);
        b.I16(xMin);
        b.I16(yMin);
        b.I16(xMax);
        b.I16(yMax);
        b.U16(0);
        b.U16(8);
        b.I16(2);
        b.I16(1);
        b.I16(0);
        return b.ToArray();
    }

    private static byte[] BuildHhea(int ascender, int descender, List<GlyphInfo> infos)
    {
        var contoured = infos.Where(i => i.HasContours).ToList();
        int advanceMax = infos.Max(i => i.Advance);
        int minLsb = contoured.Count == 0 ? 0 : contoured.Min(i => i.XMin);
        int minRsb = contoured.Count == 0 ? 0 : contoured.Min(i => i.Advance - i.XMax);
        int xMaxExtent = contoured.Count == 0 ? 0 : contoured.Max(i => i.XMax);

        var b = new Be();
        b.U32(0x00010000);
        b.I16(ascender);
        b.I16(descender);
        b.I16(0);
        b.U16(advanceMax);
        b.I16(minLsb);
        b.I16(minRsb);
        b.I16(xMaxExtent);
        b.I16(1);
        b.I16(0);
        b.I16(0);
        for (int i = 0; i < 4; i++)
        {
            b.I16(0);
        }

        b.I16(0);
        b.U16(infos.Count);
        return b.ToArray();
    }

    private static byte[] BuildHmtx(List<GlyphInfo> infos)
    {
        var b = new Be();
        foreach (var info in infos)
        {
            b.U16(info.Advance);
            b.I16(info.HasContours ? info.XMin : 0);
        }

        return b.ToArray();
    }

    private static byte[] BuildLoca(List<uint> loca)
    {
        var b = new Be();
        foreach (uint offset in loca)
        {
            b.U32(offset);
        }

        return b.ToArray();
    }

    private static byte[] BuildMaxp(List<GlyphInfo> infos, int numGlyphs)
    {
        var b = new Be();
        b.U32(0x00010000);
        b.U16(numGlyphs);
        b.U16(infos.Max(i => i.PointCount));
        b.U16(infos.Max(i => i.ContourCount));
        b.U16(0);
        b.U16(0);
        b.U16(1);
        for (int i = 0; i < 8; i++)
        {
            b.U16(0);
        }

        return b.ToArray();
    }

    /// <summary>Format 4 cmap with one segment per code point, which is enough for BMP characters.</summary>
    private static byte[] BuildCmap(List<int> codes)
    {
        int segCount = codes.Count + 1;
        int entrySelector = (int)Math.Floor(Math.Log2(segCount));
        int searchRange = 2 * (1 << entrySelector);

        var sub = new Be();
        sub.U16(4);
        sub.U16(16 + segCount * 8);
        sub.U16(0);
        sub.U16(segCount * 2);
        sub.U16(searchRange);
        sub.U16(entrySelector);
        sub.U16(segCount * 2 - searchRange);

        for (int i = 0; i < codes.Count; i++)
        {
            sub.U16(codes[i]);
        }

        sub.U16(0xFFFF);
        sub.U16(0);

        for (int i = 0; i < codes.Count; i++)
        {
            sub.U16(codes[i]);
        }

        sub.U16(0xFFFF);

        for (int i = 0; i < codes.Count; i++)
        {
            sub.U16((i + 1 - codes[i]) & 0xFFFF);
        }

        sub.U16(1);

        for (int i = 0; i < segCount; i++)
        {
            sub.U16(0);
        }

        var b = new Be();
        b.U16(0);
        b.U16(1);
        b.U16(3);
        b.U16(1);
        b.U32(12);
        b.Bytes(sub.ToArray());
        return b.ToArray();
    }

    private static byte[] BuildOs2(int ascender, int descender, List<int> codes)
    {
        var b = new Be();
        b.U16(0);
        b.I16(UnitsPerEm / 2);
        b.U16(400);
        b.U16(5);
        b.U16(0);
        for (int i = 0; i < 8; i++)
        {
            b.I16(0);
        }

        b.I16(50);
        b.I16(300);
        b.I16(0);
        for (int i = 0; i < 10; i++)
        {
            b.U8(0);
        }

        b.U32(1u | (1u << 11));
        b.U32(0);
        b.U32(0);
        b.U32(0);
        b.Bytes(Encoding.ASCII.GetBytes("FMKR"));
        b.U16(0x40);
        b.U16(codes.Count == 0 ? 0 : Math.Min(codes[0], 0xFFFF));
        b.U16(codes.Count == 0 ? 0 : Math.Min(codes[^1], 0xFFFF));
        b.I16(ascender);
        b.I16(descender);
        b.I16(0);
        b.U16(Math.Max(0, ascender));
        b.U16(Math.Max(0, -descender));
        return b.ToArray();
    }

    private static byte[] BuildPost()
    {
        var b = new Be();
        b.U32(0x00030000);
        b.U32(0);
        b.I16(-100);
        b.I16(50);
        b.U32(0);
        b.U32(0);
        b.U32(0);
        b.U32(0);
        b.U32(0);
        return b.ToArray();
    }

    private static byte[] BuildName(string fontName)
    {
        string postScript = new string(fontName.Where(c => c < 128 && c != ' ').ToArray());
        if (postScript.Length == 0)
        {
            postScript = "Font";
        }

        var records = new (int Id, string Text)[]
        {
            (0, "Copyright (c) FontMaker"),
            (1, fontName),
            (2, "Regular"),
            (3, fontName + " Regular;FontMaker"),
            (4, fontName + " Regular"),
            (5, "Version 1.000"),
            (6, postScript),
        };

        var storage = new Be();
        var recs = new Be();
        foreach (var (id, text) in records)
        {
            byte[] data = Encoding.BigEndianUnicode.GetBytes(text);
            recs.U16(3);
            recs.U16(1);
            recs.U16(0x0409);
            recs.U16(id);
            recs.U16(data.Length);
            recs.U16(storage.Length);
            storage.Bytes(data);
        }

        var b = new Be();
        b.U16(0);
        b.U16(records.Length);
        b.U16(6 + 12 * records.Length);
        b.Bytes(recs.ToArray());
        b.Bytes(storage.ToArray());
        b.Pad();
        return b.ToArray();
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            uint word = 0;
            for (int j = 0; j < 4; j++)
            {
                word <<= 8;
                if (i + j < data.Length)
                {
                    word |= data[i + j];
                }
            }

            sum += word;
        }

        return sum;
    }

    private static int Pad4(int length) => (length + 3) & ~3;

    private sealed record GlyphInfo(
        int Advance,
        bool HasContours,
        int XMin,
        int YMin,
        int XMax,
        int YMax,
        int PointCount,
        int ContourCount,
        byte[] Data)
    {
        public static GlyphInfo Empty(int advance) => new(advance, false, 0, 0, 0, 0, 0, 0, Array.Empty<byte>());
    }

    /// <summary>Big-endian byte buffer used for TrueType tables.</summary>
    private sealed class Be
    {
        private readonly List<byte> _bytes = new();

        public int Length => _bytes.Count;

        public void U8(int value) => _bytes.Add((byte)value);

        public void U16(int value)
        {
            _bytes.Add((byte)(value >> 8));
            _bytes.Add((byte)value);
        }

        public void I16(int value) => U16(value);

        public void U32(uint value)
        {
            U16((int)(value >> 16));
            U16((int)(value & 0xFFFF));
        }

        public void Bytes(byte[] data) => _bytes.AddRange(data);

        public void Pad()
        {
            while (_bytes.Count % 4 != 0)
            {
                _bytes.Add(0);
            }
        }

        public byte[] ToArray() => _bytes.ToArray();
    }
}
