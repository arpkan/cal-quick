using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CalQuick
{
    public sealed class ThemeBrushSet
    {
        public SolidColorBrush CardBg { get; init; } = null!;
        public SolidColorBrush CardBorder { get; init; } = null!;
        public SolidColorBrush SectionBg { get; init; } = null!;
        public SolidColorBrush SystemSectionBg { get; init; } = null!;
        public SolidColorBrush SectionBorder { get; init; } = null!;
        public SolidColorBrush ControlBg { get; init; } = null!;
        public SolidColorBrush ControlBorder { get; init; } = null!;
        public SolidColorBrush TextPrimary { get; init; } = null!;
        public SolidColorBrush DayInk { get; init; } = null!;
        public SolidColorBrush TextSecondary { get; init; } = null!;
        public SolidColorBrush WeekendText { get; init; } = null!;
        public SolidColorBrush Accent { get; init; } = null!;
        public SolidColorBrush AccentFg { get; init; } = null!;
        public SolidColorBrush AccentBg { get; init; } = null!;
        public SolidColorBrush Success { get; init; } = null!;
        public SolidColorBrush SuccessFg { get; init; } = null!;
        public SolidColorBrush SuccessBg { get; init; } = null!;
        public SolidColorBrush Warning { get; init; } = null!;
        public SolidColorBrush WarningBg { get; init; } = null!;
        public SolidColorBrush Error { get; init; } = null!;
        public SolidColorBrush ErrorBg { get; init; } = null!;
        public SolidColorBrush HoverOverlay { get; init; } = null!;
        public SolidColorBrush PressOverlay { get; init; } = null!;
        public SolidColorBrush PopoverBg { get; init; } = null!;
        public SolidColorBrush ScrimBg { get; init; } = null!;
        public SolidColorBrush ToastBg { get; init; } = null!;
        public SolidColorBrush ToastText { get; init; } = null!;
        public SolidColorBrush ScrollThumb { get; init; } = null!;
        public SolidColorBrush ScrollThumbHover { get; init; } = null!;
        public SolidColorBrush SwitchTrackOff { get; init; } = null!;
        public SolidColorBrush SwitchBorderOff { get; init; } = null!;
        public SolidColorBrush SwitchKnobOff { get; init; } = null!;
        public SolidColorBrush FocusRing { get; init; } = null!;
        // Sign-in buttons: colors set by Google's and Microsoft's own button rules, not by CalQuick's palette
        public SolidColorBrush GoogleBtnBg { get; init; } = null!;
        public SolidColorBrush GoogleBtnBorder { get; init; } = null!;
        public SolidColorBrush GoogleBtnText { get; init; } = null!;
        public SolidColorBrush MicrosoftBtnBg { get; init; } = null!;
        public SolidColorBrush MicrosoftBtnBorder { get; init; } = null!;
        public SolidColorBrush MicrosoftBtnText { get; init; } = null!;
        public double ShadowOpacity { get; init; }
    }

    public static class ThemePalette
    {
        private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static readonly (string Hex, string Name)[] CalendarColorSwatches =
        {
            ("#60CDFF", "Cyan"),
            ("#3B82F6", "Azure"),
            ("#34D399", "Mint"),
            ("#2DD4BF", "Teal"),
            ("#A78BFA", "Violet"),
            ("#F472B6", "Berry"),
            ("#FB7185", "Coral"),
            ("#FBBF24", "Amber")
        };

        public static readonly string[] CalendarColorCycle =
        {
            "#60CDFF", // Fluent Cyan
            "#34D399", // Fluent Mint
            "#A78BFA", // Fluent Violet
            "#FB7185", // Fluent Coral
            "#FBBF24", // Fluent Amber
            "#3B82F6", // Fluent Azure
            "#2DD4BF", // Fluent Teal
            "#F472B6"  // Fluent Berry
        };

        public static readonly ThemeBrushSet Dark = new ThemeBrushSet
        {
            CardBg = Freeze(0xF5, 0x19, 0x1C, 0x24),
            CardBorder = Freeze(0x38, 0xFF, 0xFF, 0xFF),
            SectionBg = Freeze(0x14, 0xFF, 0xFF, 0xFF),
            SystemSectionBg = Freeze(0x0C, 0x60, 0xCD, 0xFF),
            SectionBorder = Freeze(0x1E, 0xFF, 0xFF, 0xFF),
            ControlBg = Freeze(0xFF, 0x20, 0x24, 0x2E),
            ControlBorder = Freeze(0xFF, 0x2C, 0x32, 0x42),
            TextPrimary = Freeze(0xFF, 0xEE, 0xF1, 0xF7),
            DayInk = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            TextSecondary = Freeze(0xFF, 0x9A, 0xA3, 0xB5),
            WeekendText = Freeze(0xFF, 0xA5, 0xB4, 0xFC),
            Accent = Freeze(0xFF, 0x60, 0xCD, 0xFF),
            AccentFg = Freeze(0xFF, 0x09, 0x13, 0x1C),
            AccentBg = Freeze(0x2A, 0x60, 0xCD, 0xFF),
            Success = Freeze(0xFF, 0x6E, 0xE7, 0xB7),
            SuccessFg = Freeze(0xFF, 0x08, 0x20, 0x18),
            SuccessBg = Freeze(0x24, 0x6E, 0xE7, 0xB7),
            Warning = Freeze(0xFF, 0xFB, 0xBF, 0x24),
            WarningBg = Freeze(0x29, 0xFB, 0xBF, 0x24),
            Error = Freeze(0xFF, 0xF8, 0x71, 0x71),
            ErrorBg = Freeze(0x2D, 0xEF, 0x44, 0x44),
            HoverOverlay = Freeze(0x1C, 0xFF, 0xFF, 0xFF),
            PressOverlay = Freeze(0x2B, 0xFF, 0xFF, 0xFF),
            PopoverBg = Freeze(0xFA, 0x1A, 0x1F, 0x2C),
            ScrimBg = Freeze(0x8F, 0x09, 0x0C, 0x12),
            ToastBg = Freeze(0xF5, 0x16, 0x2A, 0x38),
            ToastText = Freeze(0xFF, 0xEE, 0xF1, 0xF7),
            ScrollThumb = Freeze(0x44, 0xFF, 0xFF, 0xFF),
            ScrollThumbHover = Freeze(0x78, 0x60, 0xCD, 0xFF),
            SwitchTrackOff = Freeze(0xFF, 0x20, 0x24, 0x2E),
            SwitchBorderOff = Freeze(0x48, 0xFF, 0xFF, 0xFF),
            SwitchKnobOff = Freeze(0xFF, 0xB5, 0xBE, 0xCE),
            FocusRing = Freeze(0x99, 0x60, 0xCD, 0xFF),
            GoogleBtnBg = Freeze(0xFF, 0x13, 0x13, 0x14),
            GoogleBtnBorder = Freeze(0xFF, 0x8E, 0x91, 0x8F),
            GoogleBtnText = Freeze(0xFF, 0xE3, 0xE3, 0xE3),
            MicrosoftBtnBg = Freeze(0xFF, 0x2F, 0x2F, 0x2F),
            MicrosoftBtnBorder = Freeze(0xFF, 0x8C, 0x8C, 0x8C),
            MicrosoftBtnText = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.58
        };

        public static readonly ThemeBrushSet Light = new ThemeBrushSet
        {
            CardBg = Freeze(0xF7, 0xF9, 0xFA, 0xFD),
            CardBorder = Freeze(0x24, 0x16, 0x1B, 0x26),
            SectionBg = Freeze(0x0A, 0x16, 0x1B, 0x26),
            SystemSectionBg = Freeze(0x0D, 0x00, 0x67, 0xC0),
            SectionBorder = Freeze(0x1A, 0x16, 0x1B, 0x26),
            ControlBg = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            ControlBorder = Freeze(0xFF, 0xD0, 0xD7, 0xE4),
            TextPrimary = Freeze(0xFF, 0x16, 0x1B, 0x26),
            DayInk = Freeze(0xFF, 0x0F, 0x17, 0x2A),
            TextSecondary = Freeze(0xFF, 0x5A, 0x65, 0x7B),
            WeekendText = Freeze(0xFF, 0x63, 0x66, 0xF1),
            Accent = Freeze(0xFF, 0x00, 0x67, 0xC0),
            AccentFg = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            AccentBg = Freeze(0x1C, 0x00, 0x67, 0xC0),
            Success = Freeze(0xFF, 0x0F, 0x7B, 0x4C),
            SuccessFg = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            SuccessBg = Freeze(0x1C, 0x0F, 0x7B, 0x4C),
            Warning = Freeze(0xFF, 0xB4, 0x53, 0x09),
            WarningBg = Freeze(0x1C, 0xB4, 0x53, 0x09),
            Error = Freeze(0xFF, 0xC4, 0x2B, 0x1C),
            ErrorBg = Freeze(0x1C, 0xC4, 0x2B, 0x1C),
            HoverOverlay = Freeze(0x0D, 0x00, 0x00, 0x00),
            PressOverlay = Freeze(0x1A, 0x00, 0x00, 0x00),
            PopoverBg = Freeze(0xFA, 0xFF, 0xFF, 0xFF),
            ScrimBg = Freeze(0x47, 0x0F, 0x17, 0x2A),
            ToastBg = Freeze(0xF5, 0x18, 0x22, 0x30),
            ToastText = Freeze(0xFF, 0xEE, 0xF1, 0xF7),
            ScrollThumb = Freeze(0x44, 0x16, 0x1B, 0x26),
            ScrollThumbHover = Freeze(0x88, 0x00, 0x67, 0xC0),
            SwitchTrackOff = Freeze(0xFF, 0xE2, 0xE7, 0xF0),
            SwitchBorderOff = Freeze(0x66, 0x5A, 0x65, 0x7B),
            SwitchKnobOff = Freeze(0xFF, 0x5A, 0x65, 0x7B),
            FocusRing = Freeze(0x99, 0x00, 0x67, 0xC0),
            GoogleBtnBg = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            GoogleBtnBorder = Freeze(0xFF, 0x74, 0x77, 0x75),
            GoogleBtnText = Freeze(0xFF, 0x1F, 0x1F, 0x1F),
            MicrosoftBtnBg = Freeze(0xFF, 0xFF, 0xFF, 0xFF),
            MicrosoftBtnBorder = Freeze(0xFF, 0x8C, 0x8C, 0x8C),
            MicrosoftBtnText = Freeze(0xFF, 0x5E, 0x5E, 0x5E),
            ShadowOpacity = 0.22
        };

        public static bool IsSystemLightTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, false);
                object? val = key?.GetValue("AppsUseLightTheme");
                if (val is int i) return i == 1;
                if (val != null && int.TryParse(val.ToString(), out int parsed)) return parsed == 1;
            }
            catch { }
            return false;
        }

        public static bool ResolveIsLight(string? preference)
        {
            if (string.Equals(preference, "Light", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(preference, "Dark", StringComparison.OrdinalIgnoreCase)) return false;
            return IsSystemLightTheme();
        }

        public static ThemeBrushSet ApplyToResources(ResourceDictionary resources, bool isLight)
        {
            var p = isLight ? Light : Dark;
            resources["BrushCardBg"] = p.CardBg;
            resources["BrushCardBorder"] = p.CardBorder;
            resources["BrushSectionBg"] = p.SectionBg;
            resources["BrushSystemSectionBg"] = p.SystemSectionBg;
            resources["BrushSectionBorder"] = p.SectionBorder;
            resources["BrushControlBg"] = p.ControlBg;
            resources["BrushControlBorder"] = p.ControlBorder;
            resources["BrushTextPrimary"] = p.TextPrimary;
            resources["BrushDayInk"] = p.DayInk;
            resources["BrushTextSecondary"] = p.TextSecondary;
            resources["BrushWeekendText"] = p.WeekendText;
            resources["BrushAccent"] = p.Accent;
            resources["BrushAccentFg"] = p.AccentFg;
            resources["BrushAccentBg"] = p.AccentBg;
            resources["BrushSuccess"] = p.Success;
            resources["BrushSuccessFg"] = p.SuccessFg;
            resources["BrushSuccessBg"] = p.SuccessBg;
            resources["BrushWarning"] = p.Warning;
            resources["BrushWarningBg"] = p.WarningBg;
            resources["BrushError"] = p.Error;
            resources["BrushErrorBg"] = p.ErrorBg;
            resources["BrushHoverOverlay"] = p.HoverOverlay;
            resources["BrushPressOverlay"] = p.PressOverlay;
            resources["BrushPopoverBg"] = p.PopoverBg;
            resources["BrushScrimBg"] = p.ScrimBg;
            resources["BrushToastBg"] = p.ToastBg;
            resources["BrushToastText"] = p.ToastText;
            resources["BrushScrollThumb"] = p.ScrollThumb;
            resources["BrushScrollThumbHover"] = p.ScrollThumbHover;
            resources["BrushSwitchTrackOff"] = p.SwitchTrackOff;
            resources["BrushSwitchBorderOff"] = p.SwitchBorderOff;
            resources["BrushSwitchKnobOff"] = p.SwitchKnobOff;
            resources["BrushFocusRing"] = p.FocusRing;
            resources["BrushGoogleBtnBg"] = p.GoogleBtnBg;
            resources["BrushGoogleBtnBorder"] = p.GoogleBtnBorder;
            resources["BrushGoogleBtnText"] = p.GoogleBtnText;
            resources["BrushMicrosoftBtnBg"] = p.MicrosoftBtnBg;
            resources["BrushMicrosoftBtnBorder"] = p.MicrosoftBtnBorder;
            resources["BrushMicrosoftBtnText"] = p.MicrosoftBtnText;
            return p;
        }

        public static SolidColorBrush BrushFromHex(string? hex, byte alpha = 255, string fallback = "#60CDFF")
        {
            string h = (hex ?? fallback).Trim().TrimStart('#');
            if (h.Length != 6) h = fallback.TrimStart('#');
            try
            {
                byte r = Convert.ToByte(h.Substring(0, 2), 16);
                byte g = Convert.ToByte(h.Substring(2, 2), 16);
                byte b = Convert.ToByte(h.Substring(4, 2), 16);
                var br = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
                br.Freeze();
                return br;
            }
            catch
            {
                var br = new SolidColorBrush(Color.FromArgb(alpha, 0x60, 0xCD, 0xFF));
                br.Freeze();
                return br;
            }
        }

        public static (SolidColorBrush Accent, SolidColorBrush Foreground) GetWeekdayTileBrushes(DayOfWeek dow, bool isLight)
        {
            string accentHex;
            string fgHex;
            if (isLight)
            {
                (accentHex, fgHex) = dow switch
                {
                    DayOfWeek.Sunday    => ("#DC2626", "#FFFFFF"),
                    DayOfWeek.Monday    => ("#EAB308", "#161B26"),
                    DayOfWeek.Tuesday   => ("#DB2777", "#FFFFFF"),
                    DayOfWeek.Wednesday => ("#0F7B4C", "#FFFFFF"),
                    DayOfWeek.Thursday  => ("#EA580C", "#FFFFFF"),
                    DayOfWeek.Friday    => ("#0284C7", "#FFFFFF"),
                    _                   => ("#7C3AED", "#FFFFFF") // Saturday
                };
            }
            else
            {
                (accentHex, fgHex) = dow switch
                {
                    DayOfWeek.Sunday    => ("#F87171", "#09131C"),
                    DayOfWeek.Monday    => ("#FACC15", "#09131C"),
                    DayOfWeek.Tuesday   => ("#F472B6", "#09131C"),
                    DayOfWeek.Wednesday => ("#34D399", "#09131C"),
                    DayOfWeek.Thursday  => ("#FB923C", "#09131C"),
                    DayOfWeek.Friday    => ("#60CDFF", "#09131C"),
                    _                   => ("#A78BFA", "#09131C") // Saturday
                };
            }
            return (BrushFromHex(accentHex), BrushFromHex(fgHex));
        }

        private static SolidColorBrush Freeze(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
