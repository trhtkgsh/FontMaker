using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FontMaker.Models;

namespace FontMaker.Services;

public static class FontExporter
{
    public const int FirstCode = 32;
    public const int LastCode = 126;
    private const int Columns = 16;

    /// <summary>Writes a BMFont-compatible .fnt descriptor and a black-on-white PNG sheet next to it.</summary>
    public static void ExportBitmapFont(string fntPath, string fontName, FontMetrics m, IReadOnlyDictionary<char, Glyph> glyphs)
    {
        string folder = Path.GetDirectoryName(fntPath)!;
        string pngName = Path.GetFileNameWithoutExtension(fntPath) + ".png";
        var codes = Enumerable.Range(FirstCode, LastCode - FirstCode + 1)
            .Concat(glyphs.Keys.Select(c => (int)c))
            .Distinct()
            .Order()
            .ToList();
        int count = codes.Count;
        int rows = (count + Columns - 1) / Columns;
        int pageW = Columns * m.Width, pageH = rows * m.Height;

        var pixels = new byte[pageW * pageH * 4];
        Array.Fill(pixels, (byte)255);

        var sb = new StringBuilder();
        sb.AppendLine($"info face=\"{fontName}\" size={m.Height} bold=0 italic=0 charset=\"\" unicode=1 stretchH=100 smooth=0 aa=1 padding=0,0,0,0 spacing=1,1");
        sb.AppendLine($"common lineHeight={m.Height} base={m.Baseline} scaleW={pageW} scaleH={pageH} pages=1 packed=0");
        sb.AppendLine($"page id=0 file=\"{pngName}\"");
        sb.AppendLine($"chars count={count}");

        for (int index = 0; index < count; index++)
        {
            int code = codes[index];
            int x0 = index % Columns * m.Width;
            int y0 = index / Columns * m.Height;
            Glyph? glyph = glyphs.TryGetValue((char)code, out var found) ? found : null;
            int advance = glyph is null ? Math.Max(1, m.Width / 2) : GlyphMath.Advance(glyph, m.Spacing);
            if (glyph is not null)
            {
                PaintGlyph(glyph, pixels, pageW, x0 - GlyphMath.InkLeft(glyph), y0);
            }

            sb.AppendLine($"char id={code} x={x0} y={y0} width={m.Width} height={m.Height} xoffset=0 yoffset=0 xadvance={advance} page=0 chnl=15");
        }

        File.WriteAllText(fntPath, sb.ToString(), new UTF8Encoding(false));

        var bitmap = BitmapSource.Create(pageW, pageH, 96, 96, PixelFormats.Bgra32, null, pixels, pageW * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(folder, pngName));
        encoder.Save(stream);
    }

    /// <summary>Writes one vector SVG per non-empty glyph, named by its ASCII code (e.g. 065.svg).</summary>
    public static void ExportSvg(string folder, IReadOnlyDictionary<char, Glyph> glyphs)
    {
        Directory.CreateDirectory(folder);
        foreach (var (character, glyph) in glyphs)
        {
            if (glyph.IsEmpty)
            {
                continue;
            }

            string path = Path.Combine(folder, $"{(int)character:D3}.svg");
            string data = VectorTracer.BuildSvgPathData(glyph);
            string svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{glyph.Width}\" height=\"{glyph.Height}\" viewBox=\"0 0 {glyph.Width} {glyph.Height}\"><path fill=\"#000000\" fill-rule=\"nonzero\" d=\"{data}\"/></svg>";
            File.WriteAllText(path, svg, new UTF8Encoding(false));
        }
    }

    private static void PaintGlyph(Glyph glyph, byte[] pixels, int pageWidth, int x0, int y0)
    {
        for (int y = 0; y < glyph.Height; y++)
        {
            for (int x = 0; x < glyph.Width; x++)
            {
                if (!glyph.IsInk(x, y))
                {
                    continue;
                }

                int i = ((y0 + y) * pageWidth + x0 + x) * 4;
                pixels[i] = 0;
                pixels[i + 1] = 0;
                pixels[i + 2] = 0;
                pixels[i + 3] = 255;
            }
        }
    }
}
