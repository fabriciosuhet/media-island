using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfColor = System.Windows.Media.Color;

namespace MediaIsland.Services;

public static class ColorExtractor
{
    public static readonly WpfColor DefaultAccent = WpfColor.FromRgb(110, 128, 255);

    public static WpfColor ExtractAccentColor(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return DefaultAccent;

        try
        {
            using var ms = new MemoryStream(imageBytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 32;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();

            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            if (width <= 0 || height <= 0)
                return DefaultAccent;

            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            // Bucket pixels by hue (24 bins) weighted by chroma & mid-brightness
            const int bins = 24;
            double[] binWeight = new double[bins];
            double[] binR = new double[bins];
            double[] binG = new double[bins];
            double[] binB = new double[bins];

            double fallbackWeight = 0;
            double fallbackR = 0, fallbackG = 0, fallbackB = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];
                if (a < 128) continue;

                RgbToHsv(r, g, b, out double h, out double s, out double v);

                fallbackR += r;
                fallbackG += g;
                fallbackB += b;
                fallbackWeight += 1;

                // Skip near-black, near-white, or dull gray pixels for vibrant accent selection
                if (s < 0.22 || v < 0.20 || v > 0.96)
                    continue;

                double weight = Math.Pow(s, 1.6) * (1.0 - Math.Abs(v - 0.62));
                int bin = (int)(h / 360.0 * bins) % bins;
                binWeight[bin] += weight;
                binR[bin] += r * weight;
                binG[bin] += g * weight;
                binB[bin] += b * weight;
            }

            int bestBin = -1;
            double maxWeight = 0;
            for (int i = 0; i < bins; i++)
            {
                if (binWeight[i] > maxWeight)
                {
                    maxWeight = binWeight[i];
                    bestBin = i;
                }
            }

            byte finalR, finalG, finalB;
            if (bestBin >= 0 && maxWeight > 0.5)
            {
                finalR = (byte)Math.Clamp(binR[bestBin] / binWeight[bestBin], 0, 255);
                finalG = (byte)Math.Clamp(binG[bestBin] / binWeight[bestBin], 0, 255);
                finalB = (byte)Math.Clamp(binB[bestBin] / binWeight[bestBin], 0, 255);
            }
            else if (fallbackWeight > 0)
            {
                finalR = (byte)Math.Clamp(fallbackR / fallbackWeight, 0, 255);
                finalG = (byte)Math.Clamp(fallbackG / fallbackWeight, 0, 255);
                finalB = (byte)Math.Clamp(fallbackB / fallbackWeight, 0, 255);
            }
            else
            {
                return DefaultAccent;
            }

            // Lift brightness & saturation slightly so it reads well on a dark glass surface
            RgbToHsv(finalR, finalG, finalB, out double fh, out double fs, out double fv);
            if (fs < 0.12)
                return DefaultAccent;

            fs = Math.Clamp(fs * 1.15, 0.42, 0.90);
            fv = Math.Clamp(fv, 0.68, 0.96);
            HsvToRgb(fh, fs, fv, out byte nr, out byte ng, out byte nb);
            return WpfColor.FromRgb(nr, ng, nb);
        }
        catch
        {
            return DefaultAccent;
        }
    }

    private static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
    {
        double rd = r / 255.0;
        double gd = g / 255.0;
        double bd = b / 255.0;

        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double delta = max - min;

        v = max;
        s = max <= 0.0001 ? 0 : delta / max;

        if (delta <= 0.0001)
        {
            h = 0;
        }
        else if (Math.Abs(max - rd) < 0.0001)
        {
            h = 60.0 * (((gd - bd) / delta) % 6.0);
        }
        else if (Math.Abs(max - gd) < 0.0001)
        {
            h = 60.0 * (((bd - rd) / delta) + 2.0);
        }
        else
        {
            h = 60.0 * (((rd - gd) / delta) + 4.0);
        }

        if (h < 0) h += 360.0;
    }

    private static void HsvToRgb(double h, double s, double v, out byte r, out byte g, out byte b)
    {
        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;

        double rd, gd, bd;
        if (h < 60) { rd = c; gd = x; bd = 0; }
        else if (h < 120) { rd = x; gd = c; bd = 0; }
        else if (h < 180) { rd = 0; gd = c; bd = x; }
        else if (h < 240) { rd = 0; gd = x; bd = c; }
        else if (h < 300) { rd = x; gd = 0; bd = c; }
        else { rd = c; gd = 0; bd = x; }

        r = (byte)Math.Clamp((rd + m) * 255.0, 0, 255);
        g = (byte)Math.Clamp((gd + m) * 255.0, 0, 255);
        b = (byte)Math.Clamp((bd + m) * 255.0, 0, 255);
    }
}
