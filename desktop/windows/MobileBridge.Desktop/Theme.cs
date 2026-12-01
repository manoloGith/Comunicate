using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace MobileBridge.Desktop;

/// <summary>Colores al estilo macOS (claro/oscuro) y piezas de interfaz reutilizables.</summary>
public sealed class Palette
{
    public bool Dark { get; }
    public Color Bg, Sidebar, Card, Label, Secondary, Tertiary, Separator, Fill, Accent, Green, Red, Orange, SelText;
    public Palette(bool dark)
    {
        Dark = dark;
        Bg = dark ? Color.FromRgb(30, 30, 32) : Color.FromRgb(246, 246, 248);
        Sidebar = dark ? Color.FromRgb(38, 38, 40) : Color.FromRgb(232, 232, 236);
        Card = dark ? Color.FromRgb(44, 44, 46) : Colors.White;
        Label = dark ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(224, 0, 0, 0);
        Secondary = dark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(128, 0, 0, 0);
        Tertiary = dark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(64, 0, 0, 0);
        Separator = dark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);
        Fill = dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0);
        Accent = dark ? Color.FromRgb(10, 132, 255) : Color.FromRgb(0, 122, 255);
        Green = dark ? Color.FromRgb(48, 209, 88) : Color.FromRgb(52, 199, 89);
        Red = dark ? Color.FromRgb(255, 69, 58) : Color.FromRgb(255, 59, 48);
        Orange = dark ? Color.FromRgb(255, 159, 10) : Color.FromRgb(255, 149, 0);
        SelText = Colors.White;
    }
    public static IBrush B(Color c) => new SolidColorBrush(c);
    public static FontFamily Font { get; } = new("Segoe UI Variable Text, Segoe UI, SF Pro Text, Helvetica Neue, Inter, Cantarell, Ubuntu, Noto Sans, sans-serif");
}

public static class Kit
{
    public static TextBlock Text(string t, double size, Color color, FontWeight weight = FontWeight.Normal, bool wrap = true) =>
        new() { Text = t, FontSize = size, Foreground = Palette.B(color), FontWeight = weight, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, FontFamily = Palette.Font };

    public static TextBlock LargeTitle(Palette p, string t) => Text(t, 26, p.Label, FontWeight.Bold);
    public static TextBlock Section(Palette p, string t) { var x = Text(t, 12, p.Secondary, FontWeight.SemiBold); x.Margin = new Thickness(12, 18, 0, 6); return x; }
    public static TextBlock Footer(Palette p, string t) { var x = Text(t, 12, p.Secondary); x.Margin = new Thickness(12, 6, 12, 0); return x; }

    /// <summary>Grupo de filas en una tarjeta redondeada con separadores (como los Ajustes del Sistema de macOS).</summary>
    public static Border Group(Palette p, params Control[] rows)
    {
        var stack = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Palette.B(p.Separator), Margin = new Thickness(14, 0, 0, 0) });
            stack.Children.Add(rows[i]);
        }
        return new Border { Child = stack, Background = Palette.B(p.Card), CornerRadius = new CornerRadius(10), BorderBrush = Palette.B(p.Separator), BorderThickness = new Thickness(1), ClipToBounds = true };
    }

    /// <summary>Fila: punto de estado opcional, título, subtítulo y contenido a la derecha.</summary>
    public static Control Row(Palette p, string title, string? subtitle = null, Control? trailing = null, Color? dot = null, Color? titleColor = null, Action? onClick = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(14, 9, 12, 9), MinHeight = 24 };
        if (dot is Color d) grid.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Palette.B(d), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(Text(title, 13.5, titleColor ?? p.Label, FontWeight.Medium));
        if (subtitle != null) { var s = Text(subtitle, 12, p.Secondary); s.Margin = new Thickness(0, 2, 0, 0); col.Children.Add(s); }
        Grid.SetColumn(col, 1); grid.Children.Add(col);
        if (trailing != null) { trailing.VerticalAlignment = VerticalAlignment.Center; trailing.Margin = new Thickness(12, 0, 0, 0); Grid.SetColumn(trailing, 2); grid.Children.Add(trailing); }
        if (onClick is null) return grid;
        var b = new Button { Content = grid, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Control Value(Palette p, string v) => Text(v, 13, p.Secondary, wrap: false);

    public static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsChecked = on, OnContent = "", OffContent = "", MinWidth = 0 };
        t.IsCheckedChanged += (_, _) => changed(t.IsChecked == true);
        return t;
    }

    public static Button Primary(Palette p, string text, Func<Task> click) => Btn(text, click, p.Accent, Colors.White);
    public static Button Plain(Palette p, string text, Func<Task> click) => Btn(text, click, p.Dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0), p.Label);
    public static Button Destructive(Palette p, string text, Func<Task> click) => Btn(text, click, p.Dark ? Color.FromArgb(46, 255, 69, 58) : Color.FromArgb(22, 255, 59, 48), p.Red);

    private static Button Btn(string text, Func<Task> click, Color bg, Color fg)
    {
        var b = new Button
        {
            Content = text, Background = Palette.B(bg), Foreground = Palette.B(fg), CornerRadius = new CornerRadius(7), Padding = new Thickness(14, 6),
            FontFamily = Palette.Font, FontSize = 13, FontWeight = FontWeight.Medium, BorderThickness = new Thickness(0),
        };
        b.Click += async (_, _) => await MainWindow.Try(click);
        return b;
    }

    /// <summary>Control segmentado (NSSegmentedControl).</summary>
    public static Control Segmented(Palette p, IEnumerable<(string Id, string Label)> items, string selected, Action<string> onSelect)
    {
        var row = new WrapPanel(); // salta de línea si la ventana es estrecha
        foreach (var (id, label) in items)
        {
            bool sel = id == selected;
            var b = new Button
            {
                Content = label, FontFamily = Palette.Font, FontSize = 12.5, FontWeight = sel ? FontWeight.SemiBold : FontWeight.Normal,
                Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0),
                Background = sel ? Palette.B(p.Dark ? Color.FromRgb(99, 99, 102) : Colors.White) : Brushes.Transparent, Foreground = Palette.B(p.Label),
            };
            b.Click += (_, _) => onSelect(id);
            b.Margin = new Thickness(1);
            row.Children.Add(b);
        }
        return new Border { Child = row, Background = Palette.B(p.Fill), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left };
    }

    /// <summary>Icono multimedia dibujado (no depende de que la fuente tenga ⏮ ⏯ ⏭).</summary>
    public static Control MediaIcon(string kind, Color color, double size = 14)
    {
        var data = kind switch
        {
            "play" => "M 3,1 L 13,8 L 3,15 Z",
            "pause" => "M 3,1 H 6.5 V 15 H 3 Z M 9.5,1 H 13 V 15 H 9.5 Z",
            "next" => "M 1,1 L 9,8 L 1,15 Z M 9,1 L 15,8 L 9,15 Z",
            "previous" => "M 15,1 L 7,8 L 15,15 Z M 7,1 L 1,8 L 7,15 Z",
            "minus" => "M 2,7 H 14 V 9 H 2 Z",
            _ => "M 7,2 H 9 V 7 H 14 V 9 H 9 V 14 H 7 V 9 H 2 V 7 H 7 Z",
        };
        return new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Fill = Palette.B(color), Width = size, Height = size, Stretch = Stretch.Uniform };
    }

    public static Button IconButton(Palette p, string kind, bool primary, Func<Task> click)
    {
        var b = primary ? Primary(p, "", click) : Plain(p, "", click);
        b.Content = MediaIcon(kind, primary ? Colors.White : p.Label);
        b.MinWidth = 44; b.Height = 32; b.HorizontalContentAlignment = HorizontalAlignment.Center; b.VerticalContentAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>Iconos de línea (16×16): papelera, chincheta y prohibido. Cadenas literales: sin problemas de cultura.</summary>
    public static Control LineIcon(string kind, Color color, double size, bool filled = false)
    {
        var data = kind switch
        {
            "trash" => "M 2.5,4 H 13.5 M 6,4 V 2.2 H 10 V 4 M 4,4 L 4.8,14.2 H 11.2 L 12,4 M 6.8,6.6 V 11.6 M 9.2,6.6 V 11.6",
            "pin" => "M 5.2,1.8 H 10.8 M 6.4,1.8 V 6.4 L 3.8,9.4 H 12.2 L 9.6,6.4 V 1.8 M 8,9.4 V 14.6",
            "block" => "M 8,1.6 A 6.4,6.4 0 1 1 7.99,1.6 Z M 3.5,3.5 L 12.5,12.5",
            _ => "M 3,8 H 13",
        };
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Stroke = Palette.B(color), StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 16, Height = 16, Stretch = Stretch.None };
        if (filled && kind == "pin") path.Fill = Palette.B(color);
        return new Viewbox { Width = size, Height = size, Child = path };
    }

    /// <summary>Botón redondo con un icono de línea y una pista al pasar el ratón.</summary>
    public static Button RoundIcon(string kind, Color fg, Color bg, double size, string tip, Action click, bool filled = false)
    {
        var b = new Button { Content = LineIcon(kind, fg, size * 0.55, filled), Width = size, Height = size, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
            CornerRadius = new CornerRadius(size / 2), Background = Palette.B(bg), BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        ToolTip.SetTip(b, tip);
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    public static StackPanel HStack(double spacing, params Control[] c) { var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing }; foreach (var x in c) s.Children.Add(x); return s; }
}
