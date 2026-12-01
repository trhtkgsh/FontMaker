using System.Windows.Media;
using System.Windows.Media.Imaging;
using FontMaker.Models;

namespace FontMaker.Services;

public sealed record GrayScan(int Width, int Height, byte[] Gray);

public static class ImageProcessor
{
    private static readonly (int X, int Y)[] Neighbors = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    public static BitmapSource Load(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Converts to luminance, compositing transparency over white (paper).</summary>
    public static GrayScan Scan(BitmapSource source)
    {
        var src = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var bgra = new byte[w * h * 4];
        src.CopyPixels(bgra, w * 4, 0);

        var gray = new byte[w * h];
        for (int i = 0; i < gray.Length; i++)
        {
            int b = bgra[i * 4], g = bgra[i * 4 + 1], r = bgra[i * 4 + 2], a = bgra[i * 4 + 3];
            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            gray[i] = (byte)((lum * a + 255 * (255 - a)) / 255);
        }

        return new GrayScan(w, h, gray);
    }

    /// <summary>Otsu's method: picks the threshold that best separates ink from paper.</summary>
    public static int AutoThreshold(GrayScan scan)
    {
        var hist = new int[256];
        foreach (var v in scan.Gray)
        {
            hist[v]++;
        }

        int total = scan.Gray.Length;
        double sumAll = 0;
        for (int i = 0; i < 256; i++)
        {
            sumAll += i * (double)hist[i];
        }

        double sumBackground = 0;
        int weightBackground = 0;
        double bestVariance = -1;
        int threshold = 128;
        for (int t = 0; t < 256; t++)
        {
            weightBackground += hist[t];
            if (weightBackground == 0)
            {
                continue;
            }

            int weightForeground = total - weightBackground;
            if (weightForeground == 0)
            {
                break;
            }

            sumBackground += t * (double)hist[t];
            double meanB = sumBackground / weightBackground;
            double meanF = (sumAll - sumBackground) / weightForeground;
            double between = (double)weightBackground * weightForeground * (meanB - meanF) * (meanB - meanF);
            if (between > bestVariance)
            {
                bestVariance = between;
                threshold = t;
            }
        }

        return threshold;
    }

    public static bool[,] Binarize(GrayScan scan, int threshold, bool invertInk)
    {
        var ink = new bool[scan.Width, scan.Height];
        for (int y = 0; y < scan.Height; y++)
        {
            for (int x = 0; x < scan.Width; x++)
            {
                int v = scan.Gray[y * scan.Width + x];
                ink[x, y] = invertInk ? v > threshold : v <= threshold;
            }
        }

        return ink;
    }

    /// <summary>
    /// Ink amount per pixel from 0 (paper) to 1 (ink), indexed y * width + x. A pixel is ink when it is much darker than its
    /// surroundings, so uneven lighting and shadows in photos do not count. The value crosses 0.5 at the threshold, and the
    /// gray levels around it are kept so the outline can be placed sub-pixel.
    /// </summary>
    public static float[] LocalCoverage(GrayScan scan, int radius, double darkerBy)
    {
        int w = scan.Width, h = scan.Height;
        var integral = new long[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            long rowSum = 0;
            for (int x = 0; x < w; x++)
            {
                rowSum += scan.Gray[y * w + x];
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + rowSum;
            }
        }

        var coverage = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Max(0, y - radius), y1 = Math.Min(h, y + radius + 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - radius), x1 = Math.Min(w, x + radius + 1);
                long sum = integral[y1 * (w + 1) + x1] - integral[y0 * (w + 1) + x1]
                           - integral[y1 * (w + 1) + x0] + integral[y0 * (w + 1) + x0];
                double mean = sum / (double)((x1 - x0) * (y1 - y0));
                double threshold = mean * darkerBy;
                double halfBand = Math.Max(2, mean * 0.1);
                double c = 0.5 + (threshold - scan.Gray[y * w + x]) / (2 * halfBand);
                coverage[y * w + x] = (float)Math.Clamp(c, 0, 1);
            }
        }

        return coverage;
    }

    /// <summary>Clears connected ink regions (4-connected) smaller than <paramref name="minSize"/> pixels.</summary>
    public static void RemoveSpeckles(bool[,] ink, int minSize)
    {
        if (minSize <= 0)
        {
            return;
        }

        int w = ink.GetLength(0), h = ink.GetLength(1);
        var visited = new bool[w, h];
        var stack = new Stack<(int X, int Y)>();
        var component = new List<(int X, int Y)>();
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!ink[x, y] || visited[x, y])
                {
                    continue;
                }

                component.Clear();
                stack.Push((x, y));
                visited[x, y] = true;
                while (stack.Count > 0)
                {
                    var (cx, cy) = stack.Pop();
                    component.Add((cx, cy));
                    foreach (var (dx, dy) in Neighbors)
                    {
                        int nx = cx + dx, ny = cy + dy;
                        if (nx >= 0 && ny >= 0 && nx < w && ny < h && ink[nx, ny] && !visited[nx, ny])
                        {
                            visited[nx, ny] = true;
                            stack.Push((nx, ny));
                        }
                    }
                }

                if (component.Count < minSize)
                {
                    foreach (var (px, py) in component)
                    {
                        ink[px, py] = false;
                    }
                }
            }
        }
    }

    public static bool TryGetInkBounds(bool[,] ink, out (int X, int Y, int W, int H) bounds)
    {
        int w = ink.GetLength(0), h = ink.GetLength(1);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!ink[x, y])
                {
                    continue;
                }

                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        bounds = (minX, minY, maxX - minX + 1, maxY - minY + 1);
        return maxX >= 0;
    }

    public static bool[,] Crop(bool[,] source, int x, int y, int width, int height)
    {
        var result = new bool[width, height];
        int sw = source.GetLength(0), sh = source.GetLength(1);
        for (int j = 0; j < height; j++)
        {
            for (int i = 0; i < width; i++)
            {
                int sx = x + i, sy = y + j;
                if (sx < sw && sy < sh)
                {
                    result[i, j] = source[sx, sy];
                }
            }
        }

        return result;
    }

    /// <summary>Maps an ink map onto a glyph cell. A cell pixel is ink when at least half its source area is ink.</summary>
    public static Glyph ToGlyph(char character, bool[,] ink, int width, int height, bool cropToInk)
    {
        var source = ink;
        if (cropToInk && TryGetInkBounds(ink, out var b))
        {
            source = Crop(ink, b.X, b.Y, b.W, b.H);
        }

        int sw = source.GetLength(0), sh = source.GetLength(1);
        var glyph = new Glyph(character, width, height);
        var pixels = new bool[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int x0 = x * sw / width, x1 = Math.Max(x0 + 1, (x + 1) * sw / width);
                int y0 = y * sh / height, y1 = Math.Max(y0 + 1, (y + 1) * sh / height);
                int inkCount = 0, total = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    for (int sx = x0; sx < x1; sx++)
                    {
                        total++;
                        if (source[sx, sy])
                        {
                            inkCount++;
                        }
                    }
                }

                pixels[y * width + x] = inkCount * 2 >= total;
            }
        }

        glyph.SetPixels(pixels);
        return glyph;
    }
}
