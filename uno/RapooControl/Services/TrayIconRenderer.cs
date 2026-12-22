#if WINDOWS
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace RapooControl.Services;

/// <summary>What the tray icon shows; equal specs draw the same icon.</summary>
internal readonly record struct TrayIconSpec(
    bool Connected,
    bool HasBattery,
    int Percentage,
    bool Charging,
    bool Sleeping);

/// <summary>
/// Draws a crisp, transparent battery-percentage icon: large 7-segment digits with a dark halo and a colored bar along the
/// bottom. Rendering at the system small-icon size keeps the text readable.
/// </summary>
internal static class TrayIconRenderer
{
    private const int SmCxSmIcon = 49;

    private static readonly Color Outline = Color.FromArgb(245, 10, 15, 26);
    private static readonly Color BarTrack = Color.FromArgb(230, 15, 23, 42);
    private static readonly Color TextNormal = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color TextCharging = Color.FromArgb(255, 125, 211, 252);
    private static readonly Color TextWarn = Color.FromArgb(255, 253, 224, 71);
    private static readonly Color TextLow = Color.FromArgb(255, 252, 165, 165);
    private static readonly Color TextSleep = Color.FromArgb(225, 203, 213, 225);
    private static readonly Color TextOffline = Color.FromArgb(220, 148, 163, 184);
    private static readonly Color BarGood = Color.FromArgb(255, 34, 197, 94);
    private static readonly Color BarCharging = Color.FromArgb(255, 56, 189, 248);
    private static readonly Color BarWarn = Color.FromArgb(255, 250, 204, 21);
    private static readonly Color BarLow = Color.FromArgb(255, 239, 68, 68);
    private static readonly Color BarSleep = Color.FromArgb(230, 100, 116, 139);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static int GetTraySize()
    {
        var size = GetSystemMetrics(SmCxSmIcon);
        return Math.Max(16, size);
    }

    public static Icon Render(int size, TrayIconSpec spec)
    {
        using var bitmap = RenderBitmap(size, spec);
        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            _ = DestroyIcon(handle);
        }
    }

    internal static Bitmap RenderBitmap(int size, TrayIconSpec spec)
    {
        size = Math.Max(16, size);
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);

        var text = "--";
        if (spec.Connected && spec.HasBattery)
        {
            text = Math.Clamp(spec.Percentage, 0, 100).ToString(CultureInfo.InvariantCulture);
        }

        var (foreground, bar) = ChoosePalette(spec);

        var barHeight = Math.Max(2, size / 8);
        var barY = size - barHeight;
        var barPadX = Math.Max(1, size / 16);
        var barWidth = size - (2 * barPadX);

        // A dark track keeps the bar readable on light and dark taskbars.
        FillRectangle(bitmap, barPadX, barY - 1, barWidth, barHeight + 1, BarTrack);
        if (spec.Connected && spec.HasBattery)
        {
            var percentage = Math.Clamp(spec.Percentage, 0, 100);
            var fillWidth = barWidth * percentage / 100;
            if (percentage > 0 && fillWidth < 1)
            {
                fillWidth = 1;
            }
            if (fillWidth > 0)
            {
                FillRectangle(bitmap, barPadX, barY, fillWidth, barHeight, bar);
            }
        }

        DrawOutlinedDigits(bitmap, size, barY - 1, text, foreground);
        return bitmap;
    }

    private static (Color Foreground, Color Bar) ChoosePalette(TrayIconSpec spec)
    {
        if (!spec.Connected || !spec.HasBattery)
        {
            return (TextOffline, BarSleep);
        }
        if (spec.Charging)
        {
            return (TextCharging, BarCharging);
        }
        if (spec.Sleeping)
        {
            return spec.Percentage <= 15 ? (TextLow, BarLow) : (TextSleep, BarSleep);
        }
        return spec.Percentage switch
        {
            <= 15 => (TextLow, BarLow),
            <= 30 => (TextWarn, BarWarn),
            _ => (TextNormal, BarGood),
        };
    }

    /// <summary>Glyph metrics per tray size, tuned by hand for the small sizes: height, "1" width, digit width, stroke, gap.</summary>
    private static (int Height, int One, int Digit, int Stroke, int Gap) Metrics(int canvas, bool three)
    {
        var scale = canvas / 16;
        return (canvas, three) switch
        {
            (<= 17, true) => (10, 2, 4, 1, 1),
            (<= 17, false) => (10, 3, 6, 2, 1),
            (<= 21, true) => (12, 2, 5, 2, 1),
            (<= 21, false) => (12, 3, 7, 2, 2),
            (<= 26, true) => (15, 3, 6, 2, 1),
            (<= 26, false) => (15, 4, 9, 3, 2),
            (_, true) => (10 * scale, 2 * scale, (4 * scale) + 1, Math.Max(2, scale), Math.Max(1, scale)),
            _ => (10 * scale, 3 * scale, 6 * scale, 2 * scale, Math.Max(2, scale)),
        };
    }

    private static void DrawOutlinedDigits(Bitmap bitmap, int canvas, int availableHeight, string text, Color foreground)
    {
        var m = Metrics(canvas, text.Length >= 3);
        var height = Math.Min(m.Height, availableHeight - (2 * Math.Max(1, canvas > 26 ? canvas / 16 : 1)));
        int Width(char c) => c == '1' ? m.One : m.Digit;
        var x = (canvas - text.Sum(Width) - (m.Gap * (text.Length - 1))) / 2;
        var y = Math.Max(1, (availableHeight - height) / 2);

        var mask = new bool[canvas * canvas];
        foreach (var character in text)
        {
            foreach (var (bx, by, bw, bh) in Glyph(character, x, y, Width(character), height, m.Stroke))
            {
                for (var yy = Math.Max(0, by); yy < Math.Min(canvas, by + bh); yy++)
                {
                    Array.Fill(mask, true, (yy * canvas) + Math.Max(0, bx), Math.Max(0, Math.Min(canvas, bx + bw) - Math.Max(0, bx)));
                }
            }
            x += Width(character) + m.Gap;
        }

        var radius = canvas >= 32 ? 2 : 1;
        for (var py = 0; py < canvas; py++)
        {
            for (var px = 0; px < canvas; px++)
            {
                if (mask[(py * canvas) + px])
                {
                    bitmap.SetPixel(px, py, foreground);
                }
                else if (HasNeighbor(mask, canvas, px, py, radius))
                {
                    bitmap.SetPixel(px, py, Outline);
                }
            }
        }
    }

    private static bool HasNeighbor(bool[] mask, int stride, int centerX, int centerY, int radius)
    {
        for (var y = Math.Max(0, centerY - radius); y <= Math.Min(stride - 1, centerY + radius); y++)
        {
            for (var x = Math.Max(0, centerX - radius); x <= Math.Min(stride - 1, centerX + radius); x++)
            {
                if (mask[(y * stride) + x])
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Seven-segment boxes; "1" is a narrow stem with a flag, "-" the middle bar.</summary>
    private static IEnumerable<(int X, int Y, int W, int H)> Glyph(char character, int x0, int y0, int width, int height, int stroke)
    {
        if (character == '1')
        {
            return width > stroke
                ? new[] { (x0 + width - stroke, y0, stroke, height), (x0, y0 + Math.Min(1, height / 6), width - stroke, stroke) }
                : new[] { (x0, y0, width, height) };
        }
        var middle = y0 + ((height - stroke) / 2);
        var top = middle - y0 + stroke;
        var bottom = y0 + height - middle;
        var right = x0 + width - stroke;
        return Segments(character).Select(segment => segment switch
        {
            'A' => (x0, y0, width, stroke),
            'G' => (x0, middle, width, stroke),
            'D' => (x0, y0 + height - stroke, width, stroke),
            'F' => (x0, y0, stroke, top),
            'B' => (right, y0, stroke, top),
            'E' => (x0, middle, stroke, bottom),
            _ => (right, middle, stroke, bottom),
        });
    }

    private static string Segments(char character) => character switch
    {
        '0' => "ABCDEF",
        '2' => "ABGED",
        '3' => "ABGCD",
        '4' => "FGBC",
        '5' => "AFGCD",
        '6' => "AFGECD",
        '7' => "ABC",
        '8' => "ABCDEFG",
        '9' => "AFBGCD",
        '-' => "G",
        _ => string.Empty,
    };

    private static void FillRectangle(Bitmap bitmap, int x, int y, int width, int height, Color color)
    {
        var right = Math.Min(bitmap.Width, x + width);
        var bottom = Math.Min(bitmap.Height, y + height);
        for (var yy = Math.Max(0, y); yy < bottom; yy++)
        {
            for (var xx = Math.Max(0, x); xx < right; xx++)
            {
                bitmap.SetPixel(xx, yy, color);
            }
        }
    }
}

#endif
