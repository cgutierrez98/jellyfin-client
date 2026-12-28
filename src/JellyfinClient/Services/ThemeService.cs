using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace JellyfinClient.Services;

public static class ThemeService
{
    public const string DarkTheme = "Dark";
    public const string LightTheme = "Light";

    public static void ApplyTheme(string? theme, Window? window = null)
    {
        var isLight = string.Equals(theme, LightTheme, StringComparison.OrdinalIgnoreCase);
        var res = Application.Current?.Resources;
        if (res is null)
        {
            return;
        }

        if (isLight)
        {
            SetBrush(res, "BgDeep", 0xF4, 0xF5, 0xF7);
            SetBrush(res, "BgSidebar", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "BgCard", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "BgCardHover", 0xEC, 0xEE, 0xF2);
            SetBrush(res, "TextPrimary", 0x14, 0x16, 0x1A);
            SetBrush(res, "TextSecondary", 0x4E, 0x56, 0x62);
            SetBrush(res, "TextMuted", 0x6F, 0x77, 0x84);
            SetBrush(res, "Divider", 0xDC, 0xDF, 0xE5);
            SetBrush(res, "ChromeBg", 0xFA, 0xFA, 0xFC);
            SetBrush(res, "InputBg", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "InputBorder", 0xCF, 0xD4, 0xDC);
            SetBrush(res, "ChipBg", 0xE8, 0xEA, 0xEF);
            SetBrush(res, "NavActiveBg", 0xE8, 0xEC, 0xF2);
            SetBrush(res, "NavHoverBg", 0xF0, 0xF2, 0xF5);
            SetBrush(res, "SecondaryBtnBg", 0xE4, 0xE7, 0xEC);
            SetBrush(res, "SecondaryBtnHoverBg", 0xD6, 0xDB, 0xE2);
            SetBrush(res, "SecondaryBtnFg", 0x14, 0x16, 0x1A);
            SetBrush(res, "ScrollThumb", 0x14, 0x16, 0x1A, 0x35);
            SetBrush(res, "ScrollThumbHover", 0x14, 0x16, 0x1A, 0x65);
            SetBrush(res, "SliderTrack", 0x14, 0x16, 0x1A, 0x2E);
            SetBrush(res, "SliderThumb", 0x14, 0x16, 0x1A);
            SetBrush(res, "ToastBg", 0xFF, 0xFF, 0xFF, 0xF5);
            SetBrush(res, "SurfaceSubtle", 0xEB, 0xED, 0xF1);
            SetBrush(res, "ProgressTrack", 0xD4, 0xD8, 0xE0);
            SetBrush(res, "DetailBackdropFade", Color.FromArgb(0x33, 0xF4, 0xF5, 0xF7), Color.FromArgb(0xFF, 0xF4, 0xF5, 0xF7));
            SetBrush(res, "CardPlaceholderBg", 0xE2, 0xE5, 0xEB);
            SetBrush(res, "CardPlaceholderFg", 0x9C, 0xA3, 0xAF);
        }
        else
        {
            SetBrush(res, "BgDeep", 0x14, 0x14, 0x14);
            SetBrush(res, "BgSidebar", 0x0E, 0x0E, 0x0E);
            SetBrush(res, "BgCard", 0x18, 0x18, 0x18);
            SetBrush(res, "BgCardHover", 0x23, 0x23, 0x23);
            SetBrush(res, "TextPrimary", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "TextSecondary", 0xB3, 0xB3, 0xB3);
            SetBrush(res, "TextMuted", 0x80, 0x80, 0x80);
            SetBrush(res, "Divider", 0x26, 0x26, 0x26);
            SetBrush(res, "ChromeBg", 0x0B, 0x0B, 0x0B);
            SetBrush(res, "InputBg", 0x1C, 0x1C, 0x1C);
            SetBrush(res, "InputBorder", 0x33, 0x33, 0x33);
            SetBrush(res, "ChipBg", 0x22, 0x22, 0x22);
            SetBrush(res, "NavActiveBg", 0x20, 0x20, 0x20);
            SetBrush(res, "NavHoverBg", 0x1E, 0x1E, 0x1E);
            SetBrush(res, "SecondaryBtnBg", 0x6D, 0x6D, 0x6E, 0xB3);
            SetBrush(res, "SecondaryBtnHoverBg", 0x6D, 0x6D, 0x6E, 0x66);
            SetBrush(res, "SecondaryBtnFg", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "ScrollThumb", 0xFF, 0xFF, 0xFF, 0x38);
            SetBrush(res, "ScrollThumbHover", 0xFF, 0xFF, 0xFF, 0x77);
            SetBrush(res, "SliderTrack", 0xFF, 0xFF, 0xFF, 0x3D);
            SetBrush(res, "SliderThumb", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "ToastBg", 0x1A, 0x1A, 0x1A, 0xEE);
            SetBrush(res, "SurfaceSubtle", 0x12, 0x12, 0x12);
            SetBrush(res, "ProgressTrack", 0x33, 0x33, 0x33);
            SetBrush(res, "DetailBackdropFade", Color.FromArgb(0x44, 0x14, 0x14, 0x14), Color.FromArgb(0xFF, 0x14, 0x14, 0x14));
            SetBrush(res, "CardPlaceholderBg", 0x1A, 0x1A, 0x1A);
            SetBrush(res, "CardPlaceholderFg", 0x33, 0x33, 0x33);
        }

        if (window is not null)
        {
            ApplyWindowTitleBar(window, isLight);
        }
    }

    public static void ApplyWindowTitleBar(Window window, bool isLight)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var useDark = isLight ? 0 : 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));

            // COLORREF is 0x00BBGGRR
            var captionColor = isLight ? 0x00FCFAFA : 0x000B0B0B;
            _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions.
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        res[key] = brush;
    }

    private static void SetBrush(ResourceDictionary res, string key, Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        res[key] = brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
