using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace JellyfinClient.Services;

public static class ThemeService
{
    public const string DarkTheme = "Dark";
    public const string LightTheme = "Light";
    public const string SystemTheme = "System";

    public const string ClassicSkin = "Classic";
    public const string SapphireSkin = "Sapphire";
    public const string CyanSkin = "Cyan";
    public const string AmethystSkin = "Amethyst";

    public static string NormalizeTheme(string? theme)
    {
        if (string.Equals(theme, LightTheme, StringComparison.OrdinalIgnoreCase))
            return LightTheme;
        if (string.Equals(theme, SystemTheme, StringComparison.OrdinalIgnoreCase))
            return SystemTheme;
        return DarkTheme;
    }

    public static string NormalizeSkin(string? skin)
    {
        if (string.Equals(skin, SapphireSkin, StringComparison.OrdinalIgnoreCase))
            return SapphireSkin;
        if (string.Equals(skin, CyanSkin, StringComparison.OrdinalIgnoreCase))
            return CyanSkin;
        if (string.Equals(skin, AmethystSkin, StringComparison.OrdinalIgnoreCase))
            return AmethystSkin;
        return ClassicSkin;
    }

    public static string ResolveTheme(string? theme, bool? systemPrefersLight = null)
    {
        var normalized = NormalizeTheme(theme);
        if (normalized == SystemTheme)
        {
            var isLightSystem = systemPrefersLight ?? IsWindowsLightTheme();
            return isLightSystem ? LightTheme : DarkTheme;
        }
        return normalized;
    }

    public static bool IsWindowsLightTheme()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyTheme(string? theme, Window? window = null) =>
        ApplyTheme(theme, ClassicSkin, window);

    public static void ApplyTheme(string? theme, string? skin, Window? window = null)
    {
        var resolved = ResolveTheme(theme);
        var isLight = string.Equals(resolved, LightTheme, StringComparison.OrdinalIgnoreCase);
        var normalizedSkin = NormalizeSkin(skin);
        var res = Application.Current?.Resources;
        if (res is null)
        {
            return;
        }

        // Accent & geometry per skin
        var (accent, accentHover, cardRadius, btnRadius, heroHeight, heroRadius) = normalizedSkin switch
        {
            SapphireSkin => (
                Color.FromRgb(0x00, 0x72, 0xD2),
                Color.FromRgb(0x1E, 0x8A, 0xE8),
                new CornerRadius(10),
                new CornerRadius(8),
                360.0,
                new CornerRadius(14)),
            CyanSkin => (
                Color.FromRgb(0x00, 0xA8, 0xE1),
                Color.FromRgb(0x2B, 0xC0, 0xF0),
                new CornerRadius(8),
                new CornerRadius(6),
                250.0,
                new CornerRadius(8)),
            AmethystSkin => (
                Color.FromRgb(0x0A, 0x84, 0xFF),
                Color.FromRgb(0x3B, 0x9E, 0xFF),
                new CornerRadius(12),
                new CornerRadius(20),
                350.0,
                new CornerRadius(18)),
            _ => (
                Color.FromRgb(0xE5, 0x09, 0x14),
                Color.FromRgb(0xF4, 0x06, 0x12),
                new CornerRadius(4),
                new CornerRadius(4),
                290.0,
                new CornerRadius(10))
        };

        SetBrush(res, "Accent", accent.R, accent.G, accent.B);
        SetBrush(res, "AccentHover", accentHover.R, accentHover.G, accentHover.B);
        SetBrush(res, "AccentSoft", accent.R, accent.G, accent.B, 0x44);
        res["CardCornerRadius"] = cardRadius;
        res["ButtonCornerRadius"] = btnRadius;
        res["HeroHeight"] = heroHeight;
        res["HeroCornerRadius"] = heroRadius;

        // Player OSD stays dark cinematic in every theme, tinted & shaped per skin
        var (osdRgb, popupRadius) = normalizedSkin switch
        {
            SapphireSkin => (Color.FromRgb(0x06, 0x0A, 0x18), new CornerRadius(12)),
            CyanSkin => (Color.FromRgb(0x07, 0x0E, 0x14), new CornerRadius(8)),
            AmethystSkin => (Color.FromRgb(0x09, 0x06, 0x14), new CornerRadius(14)),
            _ => (Color.FromRgb(0x00, 0x00, 0x00), new CornerRadius(8))
        };
        SetBrush(res, "PlayerOsdTopFade", Color.FromArgb(0xE0, osdRgb.R, osdRgb.G, osdRgb.B), Color.FromArgb(0x00, osdRgb.R, osdRgb.G, osdRgb.B));
        SetBrush(res, "PlayerOsdBottomFade", Color.FromArgb(0x00, osdRgb.R, osdRgb.G, osdRgb.B), Color.FromArgb(0xEE, osdRgb.R, osdRgb.G, osdRgb.B));
        res["PlayerPopupCornerRadius"] = popupRadius;

        int captionColorRef;
        if (isLight)
        {
            var (deep, chrome, card, hover, divider, navActive, navHover) = normalizedSkin switch
            {
                SapphireSkin => (
                    Color.FromRgb(0xF0, 0xF4, 0xFA),
                    Color.FromRgb(0xF8, 0xFA, 0xFE),
                    Color.FromRgb(0xFF, 0xFF, 0xFF),
                    Color.FromRgb(0xE3, 0xEB, 0xF7),
                    Color.FromRgb(0xCC, 0xD6, 0xE6),
                    Color.FromRgb(0xDF, 0xE8, 0xF6),
                    Color.FromRgb(0xE9, 0xF0, 0xFA)),
                CyanSkin => (
                    Color.FromRgb(0xF0, 0xF6, 0xF9),
                    Color.FromRgb(0xF7, 0xFB, 0xFD),
                    Color.FromRgb(0xFF, 0xFF, 0xFF),
                    Color.FromRgb(0xDF, 0xEE, 0xF5),
                    Color.FromRgb(0xC9, 0xDC, 0xE6),
                    Color.FromRgb(0xDC, 0xEE, 0xF7),
                    Color.FromRgb(0xE6, 0xF3, 0xF9)),
                AmethystSkin => (
                    Color.FromRgb(0xF5, 0xF2, 0xFA),
                    Color.FromRgb(0xFB, 0xF9, 0xFE),
                    Color.FromRgb(0xFF, 0xFF, 0xFF),
                    Color.FromRgb(0xEA, 0xE2, 0xF5),
                    Color.FromRgb(0xD7, 0xCC, 0xE8),
                    Color.FromRgb(0xE7, 0xDF, 0xF4),
                    Color.FromRgb(0xEF, 0xEA, 0xF8)),
                _ => (
                    Color.FromRgb(0xF4, 0xF5, 0xF7),
                    Color.FromRgb(0xFA, 0xFA, 0xFC),
                    Color.FromRgb(0xFF, 0xFF, 0xFF),
                    Color.FromRgb(0xE6, 0xE9, 0xEF),
                    Color.FromRgb(0xD3, 0xD7, 0xDF),
                    Color.FromRgb(0xE8, 0xEC, 0xF2),
                    Color.FromRgb(0xF0, 0xF2, 0xF5))
            };

            SetBrush(res, "BgDeep", deep.R, deep.G, deep.B);
            SetBrush(res, "BgSidebar", card.R, card.G, card.B);
            SetBrush(res, "BgCard", card.R, card.G, card.B);
            SetBrush(res, "BgCardHover", hover.R, hover.G, hover.B);
            SetBrush(res, "TextPrimary", 0x14, 0x16, 0x1A);
            SetBrush(res, "TextSecondary", 0x4E, 0x56, 0x62);
            SetBrush(res, "TextMuted", 0x6F, 0x77, 0x84);
            SetBrush(res, "Divider", divider.R, divider.G, divider.B);
            SetBrush(res, "ChromeBg", chrome.R, chrome.G, chrome.B);
            SetBrush(res, "InputBg", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "InputBorder", divider.R, divider.G, divider.B);
            SetBrush(res, "ChipBg", hover.R, hover.G, hover.B);
            SetBrush(res, "NavActiveBg", navActive.R, navActive.G, navActive.B);
            SetBrush(res, "NavHoverBg", navHover.R, navHover.G, navHover.B);
            SetBrush(res, "SecondaryBtnBg", hover.R, hover.G, hover.B);
            SetBrush(res, "SecondaryBtnHoverBg", divider.R, divider.G, divider.B);
            SetBrush(res, "SecondaryBtnFg", 0x14, 0x16, 0x1A);
            SetBrush(res, "ScrollThumb", 0x14, 0x16, 0x1A, 0x35);
            SetBrush(res, "ScrollThumbHover", 0x14, 0x16, 0x1A, 0x65);
            SetBrush(res, "SliderTrack", 0x14, 0x16, 0x1A, 0x2E);
            SetBrush(res, "SliderThumb", 0x14, 0x16, 0x1A);
            SetBrush(res, "ToastBg", 0xFF, 0xFF, 0xFF, 0xF5);
            SetBrush(res, "SurfaceSubtle", navHover.R, navHover.G, navHover.B);
            SetBrush(res, "ProgressTrack", divider.R, divider.G, divider.B);
            SetBrush(res, "DetailBackdropFade", Color.FromArgb(0x33, deep.R, deep.G, deep.B), Color.FromArgb(0xFF, deep.R, deep.G, deep.B));
            SetBrush(res, "CardPlaceholderBg", hover.R, hover.G, hover.B);
            SetBrush(res, "CardPlaceholderFg", 0x9C, 0xA3, 0xAF);
            SetBrush(res, "LoginCardBg", 0xFF, 0xFF, 0xFF, 0xF2);
            SetBrush(res, "LoginCardBorder", divider.R, divider.G, divider.B);
            SetRadialBrush(res, "LoginBackdrop",
                Color.FromArgb(0xFF, (byte)((accent.R + 255 * 6) / 7), (byte)((accent.G + 255 * 6) / 7), (byte)((accent.B + 255 * 6) / 7)),
                deep,
                hover);
            captionColorRef = (chrome.B << 16) | (chrome.G << 8) | chrome.R;
        }
        else
        {
            var (deep, chrome, sidebar, card, hover, divider, navActive, navHover, loginCenter) = normalizedSkin switch
            {
                SapphireSkin => (
                    Color.FromRgb(0x0B, 0x10, 0x20),
                    Color.FromRgb(0x08, 0x0C, 0x1A),
                    Color.FromRgb(0x09, 0x0D, 0x1C),
                    Color.FromRgb(0x13, 0x1A, 0x33),
                    Color.FromRgb(0x1B, 0x25, 0x46),
                    Color.FromRgb(0x23, 0x2E, 0x52),
                    Color.FromRgb(0x1A, 0x26, 0x4B),
                    Color.FromRgb(0x14, 0x1E, 0x3B),
                    Color.FromRgb(0x0A, 0x2A, 0x5A)),
                CyanSkin => (
                    Color.FromRgb(0x0F, 0x17, 0x1E),
                    Color.FromRgb(0x0B, 0x11, 0x17),
                    Color.FromRgb(0x0C, 0x13, 0x19),
                    Color.FromRgb(0x18, 0x22, 0x2C),
                    Color.FromRgb(0x21, 0x2F, 0x3C),
                    Color.FromRgb(0x26, 0x36, 0x45),
                    Color.FromRgb(0x1A, 0x30, 0x40),
                    Color.FromRgb(0x16, 0x26, 0x33),
                    Color.FromRgb(0x0A, 0x3A, 0x4E)),
                AmethystSkin => (
                    Color.FromRgb(0x0A, 0x0A, 0x0C),
                    Color.FromRgb(0x07, 0x07, 0x09),
                    Color.FromRgb(0x0D, 0x0D, 0x10),
                    Color.FromRgb(0x16, 0x16, 0x1A),
                    Color.FromRgb(0x24, 0x24, 0x29),
                    Color.FromRgb(0x2E, 0x2E, 0x35),
                    Color.FromRgb(0x22, 0x22, 0x28),
                    Color.FromRgb(0x1A, 0x1A, 0x1F),
                    Color.FromRgb(0x20, 0x26, 0x36)),
                _ => (
                    Color.FromRgb(0x14, 0x14, 0x14),
                    Color.FromRgb(0x0B, 0x0B, 0x0B),
                    Color.FromRgb(0x0E, 0x0E, 0x0E),
                    Color.FromRgb(0x18, 0x18, 0x18),
                    Color.FromRgb(0x23, 0x23, 0x23),
                    Color.FromRgb(0x26, 0x26, 0x26),
                    Color.FromRgb(0x20, 0x20, 0x20),
                    Color.FromRgb(0x1E, 0x1E, 0x1E),
                    Color.FromRgb(0x45, 0x0A, 0x0E))
            };

            SetBrush(res, "BgDeep", deep.R, deep.G, deep.B);
            SetBrush(res, "BgSidebar", sidebar.R, sidebar.G, sidebar.B);
            SetBrush(res, "BgCard", card.R, card.G, card.B);
            SetBrush(res, "BgCardHover", hover.R, hover.G, hover.B);
            SetBrush(res, "TextPrimary", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "TextSecondary", 0xB3, 0xB3, 0xB3);
            SetBrush(res, "TextMuted", 0x80, 0x80, 0x80);
            SetBrush(res, "Divider", divider.R, divider.G, divider.B);
            SetBrush(res, "ChromeBg", chrome.R, chrome.G, chrome.B);
            SetBrush(res, "InputBg", card.R, card.G, card.B);
            SetBrush(res, "InputBorder", divider.R, divider.G, divider.B);
            SetBrush(res, "ChipBg", hover.R, hover.G, hover.B);
            SetBrush(res, "NavActiveBg", navActive.R, navActive.G, navActive.B);
            SetBrush(res, "NavHoverBg", navHover.R, navHover.G, navHover.B);
            SetBrush(res, "SecondaryBtnBg", 0x6D, 0x6D, 0x6E, 0xB3);
            SetBrush(res, "SecondaryBtnHoverBg", 0x6D, 0x6D, 0x6E, 0x66);
            SetBrush(res, "SecondaryBtnFg", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "ScrollThumb", 0xFF, 0xFF, 0xFF, 0x38);
            SetBrush(res, "ScrollThumbHover", 0xFF, 0xFF, 0xFF, 0x77);
            SetBrush(res, "SliderTrack", 0xFF, 0xFF, 0xFF, 0x3D);
            SetBrush(res, "SliderThumb", 0xFF, 0xFF, 0xFF);
            SetBrush(res, "ToastBg", card.R, card.G, card.B, 0xEE);
            SetBrush(res, "SurfaceSubtle", sidebar.R, sidebar.G, sidebar.B);
            SetBrush(res, "ProgressTrack", divider.R, divider.G, divider.B);
            SetBrush(res, "DetailBackdropFade", Color.FromArgb(0x44, deep.R, deep.G, deep.B), Color.FromArgb(0xFF, deep.R, deep.G, deep.B));
            SetBrush(res, "CardPlaceholderBg", card.R, card.G, card.B);
            SetBrush(res, "CardPlaceholderFg", divider.R, divider.G, divider.B);
            SetBrush(res, "LoginCardBg", 0x00, 0x00, 0x00, 0xCC);
            SetBrush(res, "LoginCardBorder", divider.R, divider.G, divider.B, 0x55);
            SetRadialBrush(res, "LoginBackdrop",
                loginCenter,
                deep,
                chrome);
            captionColorRef = (chrome.B << 16) | (chrome.G << 8) | chrome.R;
        }

        if (window is not null)
        {
            ApplyWindowTitleBar(window, isLight, captionColorRef);
        }
    }

    public static void ApplyWindowTitleBar(Window window, bool isLight, int? captionColorRef = null)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var useDark = isLight ? 0 : 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));

            // COLORREF is 0x00BBGGRR
            var captionColor = captionColorRef ?? (isLight ? 0x00FCFAFA : 0x000B0B0B);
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

    private static void SetRadialBrush(ResourceDictionary res, string key, Color center, Color mid, Color edge)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.35),
            GradientOrigin = new Point(0.5, 0.35),
            RadiusX = 0.85,
            RadiusY = 0.85
        };
        brush.GradientStops.Add(new GradientStop(center, 0));
        brush.GradientStops.Add(new GradientStop(mid, 0.55));
        brush.GradientStops.Add(new GradientStop(edge, 1));
        brush.Freeze();
        res[key] = brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
