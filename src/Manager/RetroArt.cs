using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace BitDo.Manager;

internal static class RetroArt
{
    internal static SolidColorBrush Paint(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    internal static LinearGradientBrush Shade(string top, string bottom)
    {
        var brush = new LinearGradientBrush(Paint(top).Color, Paint(bottom).Color, 90);
        brush.Freeze();
        return brush;
    }

    internal static readonly Brush Cream = Paint("#FFF9EB"), Ink = Paint("#322D31"), Gold = Paint("#FFBF69"),
        Red = Shade("#EC6050", "#B72D2C"), Metal = Shade("#F2EADC", "#D5CCBD");
    private static readonly Typeface Normal = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Icons = new("Segoe MDL2 Assets");

    internal static void Label(DrawingContext dc, string text, double x, double y, double size,
        Brush brush, double available = 200, bool icon = false)
    {
        if (text.Length == 0) return;
        var line = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            icon ? Icons : Normal, size, brush, 1);
        if (line.Width > available)
        {
            line.SetFontSize(Math.Max(9, size * available / line.Width));
            line.MaxTextWidth = available;
            line.MaxLineCount = 1;
            line.Trimming = TextTrimming.CharacterEllipsis;
        }
        dc.DrawText(line, new Point(x - line.Width / 2, y - line.Height / 2));
    }
}

internal sealed class KeyButton : Button
{
    private static readonly Brush[] Caps =
    [
        RetroArt.Shade("#FFFBF0", "#EAE3D6"), RetroArt.Shade("#79737D", "#5F5B67"),
        RetroArt.Paint("#403D43"), RetroArt.Red
    ];
    private static readonly Brush[] Edges =
    [
        RetroArt.Paint("#968E82"), RetroArt.Paint("#48434D"), RetroArt.Ink, RetroArt.Paint("#822629")
    ];
    private static readonly Brush Pressed = RetroArt.Paint("#6348AC");
    private static readonly Brush GoldEdge = RetroArt.Paint("#895325");
    private static readonly ControlTemplate EmptyTemplate = new(typeof(Button));
    internal KeyCap Cap { get; }
    internal bool External => Cap.Id is >= 234 and <= 241;
    internal bool Held { get; private set; }
    private bool selected, changed;
    private string? action;

    internal KeyButton(KeyCap cap)
    {
        Cap = cap;
        Style = null;
        Template = EmptyTemplate;
        FocusVisualStyle = null;
        Cursor = System.Windows.Input.Cursors.Hand;
        Width = External ? 106 : 50 * cap.Width - 4.2;
        Height = External ? 100 : 50 * cap.Height - 3;
        UseLayoutRounding = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
    }

    internal void Update(bool chosen, bool edited, string? caption, string description)
    {
        selected = chosen;
        changed = edited;
        action = caption;
        ToolTip = description;
        AutomationProperties.SetName(this, description);
        InvalidateVisual();
    }

    internal void SetHeld(bool value)
    {
        if (Held == value) return;
        Held = value;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool pressed = IsPressed || Held;
        bool highlight = IsMouseOver || IsKeyboardFocused;
        Brush color = pressed ? Pressed : selected ? RetroArt.Gold : Caps[(int)Cap.Face];
        Brush ink = !pressed && (selected || Cap.Face == Face.Ivory) ? RetroArt.Ink : RetroArt.Cream;
        double x = Width / 2, y = Height / 2 - 2;
        void Text(string s, double dy = 0, double size = 14, bool icon = false) =>
            RetroArt.Label(dc, s, x, y + dy, size, ink, Width - 5, icon);
        if (External)
        {
            var center = new Point(x, 39);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            dc.DrawEllipse(RetroArt.Ink, new Pen(selected || highlight ? RetroArt.Gold : RetroArt.Cream, 2), center, 32, 32);
            dc.DrawEllipse(Edges[3], null, center, 28, 29);
            dc.DrawEllipse(color, new Pen(RetroArt.Cream, .6), new Point(x, 37), 27, 27);
            RetroArt.Label(dc, Cap.Legend, x, 37, 17, ink);
            RetroArt.Label(dc, action ?? "—", x, 86, 14, RetroArt.Ink, 102);
        }
        else
        {
            var edge = Edges[(int)Cap.Face];
            dc.DrawRoundedRectangle(edge, selected || highlight ? new Pen(highlight ? Pressed : RetroArt.Ink, 3) : null,
                new Rect(0, 0, Width, Height), 5, 5);
            dc.DrawRoundedRectangle(color, new Pen(highlight || selected ? RetroArt.Cream : edge, 1),
                new Rect(.4, .4, Width - .8, Height - 3), 5, 5);
            if (action != null)
            {
                Text(Cap.Legend.Length > 0 ? Cap.Legend : Cap.Name, -10, 10);
                Text(action, 6, 12);
            }
            else if (Cap.Id is 232 or 233)
            {
                dc.DrawEllipse(null, new Pen(ink, 1.3), new Point(x, y), 12, 12);
                Text(Cap.Legend, size: 15);
            }
            else if (Cap.Id == 44)
                dc.DrawRectangle(Edges[0], null, new Rect(x - 25, Height - 11, 50, 2));
            else if (Cap.Id is RetroLayout.Mute or RetroLayout.Calculator or RetroLayout.Lock)
                Text(Cap.Id switch { RetroLayout.Mute => "\uE74F", RetroLayout.Calculator => "\uE8EF", _ => "\uE72E" }, 0, 17, true);
            else
            {
                string symbol = Cap.Id switch
                {
                    53 => "~", >= 30 and <= 39 => "!@#$%^&*()"[Cap.Id - 30].ToString(), 45 => "_", 46 => "+",
                    58 => "\uE722", 59 => "\uE7C8", 60 => "\uEA3A", 61 => "\uEC54",
                    66 => "\uE892", 67 => "\uE768", 68 => "\uE893", _ => ""
                };
                if (symbol.Length > 0)
                {
                    bool function = Cap.Id >= 58;
                    Text(symbol, function ? 9 : -9, 11, function);
                    Text(Cap.Legend, function ? -8 : 8, 12);
                }
                else Text(Cap.Legend, size: Cap.Legend.Length > 2 ? 12 : 14);
            }
        }
        if (changed)
            dc.DrawEllipse(RetroArt.Gold, new Pen(GoldEdge, 1), External ? new Point(x + 21, 16) : new Point(Width - 7, 7), 3.8, 3.8);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsPressedProperty || e.Property == IsMouseOverProperty || e.Property == IsKeyboardFocusedProperty)
            InvalidateVisual();
    }
}

// The knobs, badge and module housings are decorative. Key hits belong to real WPF buttons.
internal sealed class Housing(bool external) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        if (external)
        {
            for (int i = 0; i < 4; i++)
            {
                double x = i * 250;
                dc.DrawRoundedRectangle(RetroArt.Paint("#A9A093"), null, new Rect(x, 2, 238, 108), 13, 13);
                dc.DrawRoundedRectangle(RetroArt.Metal, new Pen(RetroArt.Paint("#C1B6A5"), 1),
                    new Rect(x, 0, 238, 106), 13, 13);
                foreach (double offset in new[] { 10, 228 })
                    dc.DrawEllipse(RetroArt.Paint("#A19C90"), null, new Point(x + offset, 9), 2.5, 2.5);
            }
            return;
        }
        dc.DrawRoundedRectangle(RetroArt.Paint("#AAA193"), null, new Rect(0, 1, 1182, 405), 15, 15);
        dc.DrawRoundedRectangle(RetroArt.Paint("#D2CABC"), new Pen(RetroArt.Paint("#BFB4A3"), 1),
            new Rect(1, 1, 1180, 400), 15, 15);
        var black = RetroArt.Paint("#1D2431");
        var knob = RetroArt.Shade("#46515D", "#101622");
        for (int i = 0; i < 2; i++)
        {
            int x = 44 + i * 53;
            RetroArt.Label(dc, i == 0 ? "BT  OFF  2.4" : "◢ VOL", x, 14, 8, RetroArt.Ink);
            dc.DrawEllipse(knob, new Pen(black, 2), new Point(x, 41), 19, 19);
            dc.PushTransform(new RotateTransform(i * 24, x, 41));
            dc.DrawRectangle(black, null, new Rect(x - 3, 22, 6, 38));
            dc.DrawRectangle(RetroArt.Red, null, new Rect(x - 1, 22, 2, 11));
            dc.Pop();
        }
        for (int i = 0; i < 3; i++)
        {
            int x = 148 + i * 43;
            dc.DrawEllipse(knob, new Pen(black, 1.5), new Point(x, 43), 16, 16);
            dc.DrawEllipse(Brushes.Gray, null, new Point(x, 16), 2.5, 2.5);
            RetroArt.Label(dc, new[] { "\uE701", "\uE734", "\uE006" }[i], x, 43, 15, RetroArt.Cream, icon: true);
        }
        dc.DrawRoundedRectangle(RetroArt.Paint("#39363B"), null, new Rect(275, 16, 884, 45), 6, 6);
        RetroArt.Label(dc, "8BitDo", 321, 38, 16, RetroArt.Cream);
        RetroArt.Label(dc, "R E T R O  1 0 8", 403, 38, 12, RetroArt.Cream);
        dc.PushTransform(new SkewTransform(-18, 0, 470, 38));
        for (int i = 0; i < 3; i++)
            dc.DrawRectangle(RetroArt.Paint(new[] { "#D65445", "#E79342", "#EBC254" }[i]), null,
                new Rect(465 + 13 * i, 31, 10, 14));
        dc.Pop();
        for (int i = 0; i < 16; i++)
            dc.DrawRectangle(Brushes.DimGray, null, new Rect(846 + i * 7, 16, 1, 45));
        for (int i = 0; i < 3; i++)
        {
            int x = 997 + i * 50;
            dc.DrawEllipse(Brushes.SlateGray, null, new Point(x - 16, 39), 3, 3);
            RetroArt.Label(dc, new[] { "NUM", "CAPS", "SCR" }[i], x + 3, 39, 9, RetroArt.Cream);
        }
        dc.DrawEllipse(RetroArt.Red, new Pen(black, 2), new Point(1137, 39), 7, 7);
    }
}
