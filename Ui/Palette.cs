using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Notitas
{
    public sealed class NoteColor
    {
        private readonly SolidColorBrush _lightPaper;
        private readonly SolidColorBrush _lightBand;
        private readonly SolidColorBrush _darkPaper;
        private readonly SolidColorBrush _darkBand;

        public NoteColor(string key, string name, string paper, string band, string darkPaper, string darkBand)
        {
            Key = key;
            Name = name;
            _lightPaper = Freeze(paper);
            _lightBand = Freeze(band);
            _darkPaper = Freeze(darkPaper);
            _darkBand = Freeze(darkBand);
        }

        public string Key { get; }
        public string Name { get; }
        public SolidColorBrush Paper => Palette.IsDark ? _darkPaper : _lightPaper;
        public SolidColorBrush Band => Palette.IsDark ? _darkBand : _lightBand;

        private static SolidColorBrush Freeze(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }

    public static class Palette
    {
        public const string DefaultKey = "yellow";

        public static bool IsDark { get; set; }

        public static IReadOnlyList<NoteColor> All { get; } = new[]
        {
            new NoteColor("yellow", "Amarillo", "#FFF3B0", "#FBE68B", "#3F3822", "#4E4529"),
            new NoteColor("peach",  "Durazno",  "#FFE0C2", "#FCCFA3", "#443025", "#543B2D"),
            new NoteColor("pink",   "Rosa",     "#FFD9DE", "#FBC4CC", "#442930", "#55333C"),
            new NoteColor("lilac",  "Lila",     "#E7DFFB", "#D8CDF6", "#342E46", "#423A58"),
            new NoteColor("sky",    "Cielo",    "#D5E9FA", "#BFDCF5", "#243544", "#2E4356"),
            new NoteColor("mint",   "Menta",    "#D3F0DC", "#BCE6C9", "#243A2E", "#2E4B3B"),
            new NoteColor("paper",  "Papel",    "#F1EDE4", "#E5DFD2", "#2D2C29", "#3A3834"),
        };

        public static NoteColor Get(string key) => All.FirstOrDefault(c => c.Key == key) ?? All[0];
    }

    /// <summary>Applies Light or Dark theme tokens to Application resources at runtime.</summary>
    public static class ThemeManager
    {
        public static bool ResolveDark(string mode) =>
            mode == "dark" || (mode != "light" && Native.IsSystemDarkMode());

        public static bool Apply(string mode)
        {
            var dark = ResolveDark(mode);
            Palette.IsDark = dark;

            var res = Application.Current?.Resources;
            if (res == null) return dark;

            if (dark)
            {
                Set(res, "Ink", "#F0EDE6");
                Set(res, "Muted", "#A6A095");
                Set(res, "Line", "#3C3A35");
                Set(res, "Canvas", "#1B1A18");
                Set(res, "Sidebar", "#23221F");
                Set(res, "Surface", "#2A2926");
                Set(res, "Selected", "#36342F");
                Set(res, "Hover", "#1CFFFFFF");
                Set(res, "Pressed", "#2EFFFFFF");
                Set(res, "Chip", "#24FFFFFF");
                Set(res, "CardBorder", "#26FFFFFF");
                Set(res, "PrimaryFg", "#1B1A18");
                Set(res, "ScrollThumb", "#44FFFFFF");
                Set(res, "ScrollThumbHover", "#66FFFFFF");
            }
            else
            {
                Set(res, "Ink", "#2C2A26");
                Set(res, "Muted", "#6F6A60");
                Set(res, "Line", "#E2DCCF");
                Set(res, "Canvas", "#FAF8F3");
                Set(res, "Sidebar", "#F1EDE4");
                Set(res, "Surface", "#FFFDF8");
                Set(res, "Selected", "#E4DDCE");
                Set(res, "Hover", "#14000000");
                Set(res, "Pressed", "#26000000");
                Set(res, "Chip", "#16000000");
                Set(res, "CardBorder", "#1A000000");
                Set(res, "PrimaryFg", "#FFFDF8");
                Set(res, "ScrollThumb", "#33000000");
                Set(res, "ScrollThumbHover", "#55000000");
            }
            return dark;
        }

        private static void Set(ResourceDictionary res, string key, string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            res[key] = brush;
        }
    }

    /// <summary>Note color key to its active paper brush.</summary>
    public sealed class PaperBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            Palette.Get(value as string).Paper;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
