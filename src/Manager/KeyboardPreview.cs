using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BitDo.Manager;

// Decorative overview. This is not a map of live input.
internal static class KeyboardPreview
{
    internal static void Draw(Canvas canvas, bool dark)
    {
        canvas.Children.Clear();
        var body = Brush(dark ? "#424E60" : "#DCD0B9");
        var edge = Brush(dark ? "#18202C" : "#B49F82");
        var key = Brush(dark ? "#BDCBD9" : "#FFFBED");
        var alt = Brush(dark ? "#899CB0" : "#A79479");
        var accent = Brush(dark ? "#80DECA" : "#B23829");

        void Add(double x, double y, double w, double h, Brush color, double radius = 2)
        {
            var rect = new Rectangle { Width = w, Height = h, RadiusX = radius, RadiusY = radius, Fill = color };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            canvas.Children.Add(rect);
        }

        Add(0, 4, 366, 112, edge, 8);
        Add(0, 0, 366, 112, body, 8);
        for (int i = 0; i < 5; i++) Add(9 + i * 15, 6, 10, 10, i < 2 ? edge : accent, 5);
        for (int i = 0; i < 3; i++)
            Add(295 + i * 21, 9, 18, 3, Brush(new[] { "#C14838", "#DB8434", "#E1BB56" }[i]), 1);

        double[][] widths =
        [
            [1, -1, 1,1,1,1, -.5, 1,1,1,1, -.5, 1,1,1,1],
            [1,1,1,1,1,1,1,1,1,1,1,1,1,2],
            [1.5, 1,1,1,1,1,1,1,1,1,1,1,1, 1.5],
            [1.75, 1,1,1,1,1,1,1,1,1,1,1, 2.25],
            [2.25, 1,1,1,1,1,1,1,1,1,1, 2.75],
            [1.25,1.25,1.25,6.25,1.25,1.25,1.25,1.25]
        ];
        for (int row = 0; row < 6; row++)
        {
            double x = 8, y = 21 + row * 14;
            for (int i = 0; i < widths[row].Length; i++)
            {
                double width = widths[row][i];
                var fill = row == 5 && i is 5 or 6 || row == 0 && i == 0 ? accent :
                    row == 0 || width > 1.0 && width < 6.0 ? alt : key;
                if (width > 0) Add(x, y, width * 15 - 2, 12, fill);
                x += Math.Abs(width) * 15;
            }
            for (int col = 0; col < 3; col++)
                if (row is 0 or 1 or 2 or 5 || row == 4 && col == 1) Add(240 + 15 * col, y, 13, 12, alt);
            for (int col = 0; col < 4; col++)
            {
                if (col == 3 && row is 3 or 5 || row == 5 && col == 1) continue;
                Add(292 + 17 * col, y, row == 5 && col == 0 ? 32 : 15,
                    col == 3 && row is 2 or 4 ? 26 : 12, row < 2 ? alt : key);
            }
        }
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
}
