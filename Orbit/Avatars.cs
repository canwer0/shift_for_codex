using System.Windows;
using System.Windows.Media;

namespace Orbit;

static class Avatars
{
    static readonly ImageSource[] scenes =
    [
        Mountains("#70D1C8", "#E1F7D8", "#76C7B4", "#329D92", "#116863"),
        Moonrise("#504488", "#D7BCFA", "#9E83CF", "#7256AE", "#42347C"),
        Sunset(),
        Mountains("#79BFFF", "#E8F7FF", "#84BAE9", "#4184C3", "#214D86"),
        Moonrise("#843F70", "#FFD3DB", "#E292AD", "#BE6289", "#81395F")
    ];

    public static ImageSource For(int index) => scenes[index % scenes.Length];

    static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    static void Shape(DrawingContext dc, string color, string path) =>
        dc.DrawGeometry(new SolidColorBrush(Rgb(color)), null, Geometry.Parse(path));

    static ImageSource Scene(string sky, string horizon, Action<DrawingContext> draw)
    {
        var group = new DrawingGroup { ClipGeometry = new EllipseGeometry(new Point(24, 24), 24, 24) };
        using (var dc = group.Open())
        {
            var gradient = new LinearGradientBrush(Rgb(sky), Rgb(horizon), new Point(0, 0), new Point(0, .62));
            dc.DrawRectangle(gradient, null, new Rect(0, 0, 48, 48));
            draw(dc);
        }
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    static ImageSource Mountains(string sky, string horizon, string far, string middle, string near) =>
        Scene(sky, horizon, dc =>
        {
            dc.DrawEllipse(Brushes.Ivory, null, new Point(30, 13), 5.5, 5.5);
            Shape(dc, far, "M0,24 L10,19 19,25 25,20 30,23 40,14 48,20 V48 H0 Z");
            Shape(dc, middle, "M0,28 L14,14 26,26 31,28 48,40 V48 H0 Z");
            Shape(dc, near, "M0,31 Q11,31 18,36 L33,27 37,26 48,19 V48 H0 Z");
        });

    static ImageSource Moonrise(string sky, string horizon, string far, string middle, string near) =>
        Scene(sky, horizon, dc =>
        {
            Shape(dc, "#FFF6DB", "M29,7 A7,7 0 1 0 37,15 A6.5,6.5 0 0 1 29,7 Z");
            Shape(dc, "#FCEDFF", "M14,9 L15,12 17,13 15,14 14,17 13,14 11,13 13,12 Z");
            dc.DrawEllipse(Brushes.White, null, new Point(20, 7), 1, 1);
            dc.DrawEllipse(Brushes.White, null, new Point(39, 20), 1, 1);
            Shape(dc, far, "M0,24 C17,15 21,35 48,21 V48 H0 Z");
            Shape(dc, middle, "M0,34 C20,37 26,19 48,26 V48 H0 Z");
            Shape(dc, near, "M0,27 C21,25 28,46 48,32 V48 H0 Z");
        });

    static ImageSource Sunset() => Scene("#FF967D", "#FFE6A5", dc =>
    {
        dc.DrawEllipse(new SolidColorBrush(Rgb("#FFF8CE")), null, new Point(25, 22), 8, 8);
        Shape(dc, "#E77961", "M0,16 Q12,20 19,26 H0 Z M32,26 Q42,23 48,19 V26 Z");
        dc.DrawRectangle(new LinearGradientBrush(Rgb("#FFAB69"), Rgb("#D85252"), 90), null, new Rect(0, 25, 48, 23));
        Shape(dc, "#FFE7A6", "M16,25 H34 L29,27 H19 Z M18,29 H30 L32,30.5 H21 Z M21,33 H29 L27,34.5 H20 Z M23,37 H28 L27,38 H23 Z");
        Shape(dc, "#B64249", "M0,31 Q10,32 17,39 L24,41 Q33,41 48,34 V48 H0 Z");
    });
}
