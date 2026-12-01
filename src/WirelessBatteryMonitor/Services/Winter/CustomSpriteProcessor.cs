using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WirelessBatteryMonitor.Services.Winter;

/// <summary>
/// Loads a user-chosen photo (cat, friend, logo) for the Snowplow custom blade/vehicle
/// and optionally removes its uniform/studio/sky background automatically via border-seeded
/// BFS flood-fill + anti-aliased edge feathering + tight crop (zero external dependencies).
/// </summary>
public static class CustomSpriteProcessor
{
    public const int MaxWidth = 144;
    public const int MaxHeight = 112;

    public static BitmapSource? LoadAndProcess(string? filePath, bool removeBackground)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.UriSource = new Uri(filePath, UriKind.Absolute);
            bmp.DecodePixelWidth = MaxWidth;
            bmp.EndInit();
            bmp.Freeze();

            return ProcessBitmap(bmp, removeBackground);
        }
        catch (Exception ex)
        {
            LogService.Warn($"Custom snowplow image load warning: {ex.Message}");
            return null;
        }
    }

    public static BitmapSource ProcessBitmap(BitmapSource source, bool removeBackground)
    {
        // Scale down if still taller than MaxHeight
        BitmapSource scaled = source;
        if (source.PixelWidth > MaxWidth || source.PixelHeight > MaxHeight)
        {
            double ratio = Math.Min((double)MaxWidth / source.PixelWidth, (double)MaxHeight / source.PixelHeight);
            var tb = new TransformedBitmap(source, new ScaleTransform(ratio, ratio));
            tb.Freeze();
            scaled = tb;
        }

        // Convert to BGRA32 for uniform pixel manipulation
        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        converted.Freeze();

        int w = converted.PixelWidth;
        int h = converted.PixelHeight;
        if (w <= 2 || h <= 2)
            return converted;

        int stride = w * 4;
        var pixels = new byte[h * stride];
        converted.CopyPixels(pixels, stride, 0);

        if (removeBackground && !HasMeaningfulTransparency(pixels, w, h))
        {
            RemoveBorderBackgroundInPlace(pixels, w, h, colorTolerance: 52.0);
        }

        return CropAndCreateFrozenBitmap(pixels, w, h);
    }

    public static bool HasMeaningfulTransparency(byte[] bgraPixels, int width, int height)
    {
        int total = width * height;
        if (total == 0) return false;

        int transparent = 0;
        for (int i = 3; i < bgraPixels.Length; i += 4)
        {
            if (bgraPixels[i] < 220)
                transparent++;
        }

        return (double)transparent / total >= 0.08;
    }

    /// <summary>
    /// Removes background connected to the image edges using BFS flood-fill against sampled corner colors,
    /// then softens boundary alpha for clean anti-aliased cutouts without jagged fringes.
    /// </summary>
    public static void RemoveBorderBackgroundInPlace(byte[] bgra, int width, int height, double colorTolerance = 52.0)
    {
        // Sample 4 corner border regions to collect representative background colors
        var seeds = new List<(byte B, byte G, byte R)>(8);
        AddSample(bgra, width, height, 0, 0, seeds);
        AddSample(bgra, width, height, width - 1, 0, seeds);
        AddSample(bgra, width, height, 0, height - 1, seeds);
        AddSample(bgra, width, height, width - 1, height - 1, seeds);
        AddSample(bgra, width, height, width / 2, 0, seeds);

        var visited = new bool[width * height];
        var isBg = new bool[width * height];
        var queue = new Queue<int>(width * 2 + height * 2);

        void TrySeed(int x, int y)
        {
            int idx = y * width + x;
            if (visited[idx]) return;
            if (MinDistToSeeds(bgra, idx * 4, seeds) <= colorTolerance * 1.15)
            {
                visited[idx] = true;
                isBg[idx] = true;
                queue.Enqueue(idx);
            }
        }

        for (int x = 0; x < width; x++)
        {
            TrySeed(x, 0);
            TrySeed(x, height - 1);
        }
        for (int y = 0; y < height; y++)
        {
            TrySeed(0, y);
            TrySeed(width - 1, y);
        }

        double maxSeedDist = colorTolerance;
        const double maxNeighborJump = 34.0;

        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            int cx = cur % width;
            int cy = cur / width;
            int curOff = cur * 4;

            ReadOnlySpan<int> dx = [-1, 1, 0, 0];
            ReadOnlySpan<int> dy = [0, 0, -1, 1];

            for (int d = 0; d < 4; d++)
            {
                int nx = cx + dx[d];
                int ny = cy + dy[d];
                if ((uint)nx >= (uint)width || (uint)ny >= (uint)height)
                    continue;

                int nIdx = ny * width + nx;
                if (visited[nIdx])
                    continue;

                int nOff = nIdx * 4;
                double distToSeed = MinDistToSeeds(bgra, nOff, seeds);
                double distToPrev = ColorDistance(bgra[curOff], bgra[curOff + 1], bgra[curOff + 2],
                                                  bgra[nOff], bgra[nOff + 1], bgra[nOff + 2]);

                if (distToSeed <= maxSeedDist || (distToSeed <= maxSeedDist * 1.38 && distToPrev <= maxNeighborJump))
                {
                    visited[nIdx] = true;
                    isBg[nIdx] = true;
                    queue.Enqueue(nIdx);
                }
            }
        }

        // Guard: if flood-fill accidentally ate > 94% of the image (e.g., uniform white logo on white), abort removal
        int bgCount = 0;
        for (int i = 0; i < isBg.Length; i++)
            if (isBg[i]) bgCount++;
        if (bgCount > isBg.Length * 0.94)
            return;

        // Zero alpha on background pixels and softly feather 1px silhouette fringe
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = y * width + x;
                int off = idx * 4;
                if (isBg[idx])
                {
                    bgra[off + 3] = 0;
                }
                else
                {
                    int bgNeighbors = 0;
                    if (x > 0 && isBg[idx - 1]) bgNeighbors++;
                    if (x + 1 < width && isBg[idx + 1]) bgNeighbors++;
                    if (y > 0 && isBg[idx - width]) bgNeighbors++;
                    if (y + 1 < height && isBg[idx + width]) bgNeighbors++;

                    if (bgNeighbors > 0)
                    {
                        double dist = MinDistToSeeds(bgra, off, seeds);
                        if (dist < maxSeedDist * 1.55)
                        {
                            double factor = Math.Clamp((dist - maxSeedDist * 0.7) / (maxSeedDist * 0.85), 0.25, 0.85);
                            bgra[off + 3] = (byte)(bgra[off + 3] * factor);
                        }
                    }
                }
            }
        }
    }

    private static BitmapSource CropAndCreateFrozenBitmap(byte[] bgra, int width, int height)
    {
        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (bgra[(y * width + x) * 4 + 3] > 20)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX <= minX || maxY <= minY)
        {
            minX = 0; minY = 0; maxX = width - 1; maxY = height - 1;
        }

        int cw = maxX - minX + 1;
        int ch = maxY - minY + 1;
        int cStride = cw * 4;
        var cropped = new byte[ch * cStride];

        for (int y = 0; y < ch; y++)
        {
            int srcOff = ((minY + y) * width + minX) * 4;
            Buffer.BlockCopy(bgra, srcOff, cropped, y * cStride, cStride);
        }

        var wb = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, cropped, cStride);
        wb.Freeze();
        return wb;
    }

    private static void AddSample(byte[] bgra, int w, int h, int x, int y, List<(byte B, byte G, byte R)> seeds)
    {
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        int off = (y * w + x) * 4;
        seeds.Add((bgra[off], bgra[off + 1], bgra[off + 2]));
    }

    private static double MinDistToSeeds(byte[] bgra, int off, List<(byte B, byte G, byte R)> seeds)
    {
        byte b = bgra[off], g = bgra[off + 1], r = bgra[off + 2];
        double best = double.MaxValue;
        for (int i = 0; i < seeds.Count; i++)
        {
            double d = ColorDistance(b, g, r, seeds[i].B, seeds[i].G, seeds[i].R);
            if (d < best) best = d;
        }
        return best;
    }

    private static double ColorDistance(byte b1, byte g1, byte r1, byte b2, byte g2, byte r2)
    {
        double db = b1 - b2;
        double dg = g1 - g2;
        double dr = r1 - r2;
        return Math.Sqrt(dr * dr * 0.30 + dg * dg * 0.59 + db * db * 0.11) * 1.73;
    }
}
