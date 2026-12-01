using System.IO;
using System.Text.Json;
using System.Windows;
using FontMaker.Models;

namespace FontMaker.Services;

/// <summary>One vector object of a glyph. Each contour is a list of [x, y] points in cell units.</summary>
public sealed record ElementData(VectorKind Kind, double Width, bool Closed, bool Square, double[][][] Contours, bool AllowOverflow = false);

/// <summary>
/// Serialized project. Glyph rows use '#' for ink and '.' for paper, keyed by ASCII code.
/// <see cref="Vectors"/> keeps the exact vector objects; it is absent in older files, which fall back to the rows.
/// </summary>
public sealed record ProjectData(
    string FontName,
    int CellWidth,
    int CellHeight,
    int CapTop,
    int XHeightTop,
    int Baseline,
    int Spacing,
    Dictionary<string, string[]> Glyphs,
    Dictionary<string, ElementData[]>? Vectors = null,
    double EmPixels = 0);

public static class ProjectStorage
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static void Save(string path, ProjectData data) =>
        File.WriteAllText(path, JsonSerializer.Serialize(data, Options));

    public static ProjectData Load(string path) =>
        JsonSerializer.Deserialize<ProjectData>(File.ReadAllText(path))
        ?? throw new InvalidDataException("קובץ הפרויקט ריק או פגום.");

    public static ElementData[] ToElementData(Glyph glyph) =>
        glyph.Elements.Select(e => new ElementData(
            e.Kind, e.Width, e.Closed, e.Square,
            e.Contours.Select(c => c.Select(p => new[] { p.X, p.Y }).ToArray()).ToArray(),
            e.AllowOverflow)).ToArray();

    public static void ApplyElements(Glyph glyph, ElementData[] data) =>
        glyph.SetElements(data.Select(FromElementData).ToArray());

    private static VectorElement FromElementData(ElementData d)
    {
        var contours = d.Contours
            .Select(c => c.Select(p => new Point(p[0], p[1])).ToArray())
            .ToArray();
        if (d.Kind == VectorKind.Fill)
        {
            return VectorElement.Region(contours).WithAllowOverflow(d.AllowOverflow);
        }

        return VectorElement.Stroke(contours[0], d.Width, d.Kind == VectorKind.Erase, d.Closed, d.Square)
            .WithAllowOverflow(d.AllowOverflow);
    }

    public static string[] ToRows(Glyph glyph)
    {
        var rows = new string[glyph.Height];
        for (int y = 0; y < glyph.Height; y++)
        {
            var chars = new char[glyph.Width];
            for (int x = 0; x < glyph.Width; x++)
            {
                chars[x] = glyph.IsInk(x, y) ? '#' : '.';
            }

            rows[y] = new string(chars);
        }

        return rows;
    }

    public static void ApplyRows(Glyph glyph, string[]? rows)
    {
        var pixels = new bool[glyph.Width * glyph.Height];
        if (rows is null)
        {
            glyph.SetPixels(pixels);
            return;
        }

        for (int y = 0; y < Math.Min(rows.Length, glyph.Height); y++)
        {
            for (int x = 0; x < Math.Min(rows[y].Length, glyph.Width); x++)
            {
                pixels[y * glyph.Width + x] = rows[y][x] == '#';
            }
        }

        glyph.SetPixels(pixels);
    }
}
