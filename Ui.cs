using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace ToDoCal;

internal static class Ui
{
    public const string Ink = nameof(Ink), Muted = nameof(Muted), Accent = nameof(Accent),
        AccentFill = nameof(AccentFill), OnAccent = "#FFFFFF", Soft = nameof(Soft),
        Surface = nameof(Surface), Backdrop = nameof(Backdrop), SidebarFill = nameof(SidebarFill),
        Line = nameof(Line), Danger = nameof(Danger), TodayFill = nameof(TodayFill),
        TodayTimeline = nameof(TodayTimeline), WeekendFill = nameof(WeekendFill),
        OutsideMonth = nameof(OutsideMonth), CalendarCard = nameof(CalendarCard),
        CalendarText = nameof(CalendarText), CalendarList = nameof(CalendarList), TaskList = nameof(TaskList),
        DeadlineFill = nameof(DeadlineFill),
        Dark = "#232334", DarkPanel = "#2D2C40", DarkLine = "#414056",
        LightText = "#F6F4FF", LightSecondary = "#C4C1D5";

    private static readonly Dictionary<string, (string Light, string Dark)> Palette = new()
    {
        [Ink] = ("#242339", "#F2F1FA"),
        [Muted] = ("#626178", "#B6B4CA"),
        [Accent] = ("#5B49C9", "#BEAEFF"),
        [AccentFill] = ("#5B49C9", "#6950CB"),
        [Soft] = ("#ECE9FF", "#352A58"),
        [Surface] = ("#FFFFFF", "#232332"),
        [Backdrop] = ("#F5F5FA", "#191925"),
        [SidebarFill] = ("#F0EFF6", "#20202D"),
        [Line] = ("#E8E7F0", "#38384D"),
        [Danger] = ("#A32849", "#FFABC0"),
        [TodayFill] = ("#F6F2FF", "#312749"),
        [TodayTimeline] = ("#FDFBFF", "#27233A"),
        [WeekendFill] = ("#FAFAFD", "#1F1F2D"),
        [OutsideMonth] = ("#F8F8FB", "#1C1C29"),
        [CalendarCard] = ("#EEE9FC", "#383053"),
        [CalendarText] = ("#36258A", "#E1D8FF"),
        [CalendarList] = ("#F4F0FC", "#312942"),
        [TaskList] = ("#FAF9FC", "#292837"),
        [DeadlineFill] = ("#FBEAF0", "#442739"),
        ["Priority1Text"] = ("#B62D4E", "#FFACC0"),
        ["Priority1Fill"] = ("#FADEE7", "#532B40"),
        ["Priority2Text"] = ("#9C5419", "#F8C48E"),
        ["Priority2Fill"] = ("#FBE6D0", "#4D372B"),
        ["Priority3Text"] = ("#2C59AB", "#B7CFFF"),
        ["Priority3Fill"] = ("#E0EAFF", "#2B3C5C"),
        ["Priority4Text"] = ("#605F79", "#D4D2E5"),
        ["Priority4Fill"] = ("#E9E8F0", "#424053")
    };

    private static readonly Dictionary<string, SolidColorBrush> Brushes = new(StringComparer.OrdinalIgnoreCase);
    private static bool darkMode;
    private static event Action? ThemeChanged;

    public static void ApplyTheme(bool dark)
    {
        if (darkMode == dark) return;
        darkMode = dark;
        foreach (var (role, colors) in Palette)
            if (Brushes.TryGetValue(role, out var existing))
                existing.Color = ParseColor(dark ? colors.Dark : colors.Light);
        ThemeChanged?.Invoke();
    }

    private static Color ParseColor(string value) => (Color)ColorConverter.ConvertFromString(value);

    public static SolidColorBrush Brush(string value)
    {
        if (Brushes.TryGetValue(value, out var cached)) return cached;
        var themed = Palette.TryGetValue(value, out var colors);
        var brush = new SolidColorBrush(ParseColor(themed ? darkMode ? colors.Dark : colors.Light : value));
        if (!themed) brush.Freeze();
        Brushes[value] = brush;
        return brush;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void ThemeTitleBar(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        window.SourceInitialized += (_, _) => Apply();
        ThemeChanged += Apply;
        window.Closed += (_, _) => ThemeChanged -= Apply;

        void Apply()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            Set(20, darkMode ? 1 : 0); // DWMWA_USE_IMMERSIVE_DARK_MODE
            Set(35, darkMode ? ColorRef(Brush(Surface).Color) : -1); // DWMWA_CAPTION_COLOR
            Set(36, darkMode ? ColorRef(Brush(Ink).Color) : -1); // DWMWA_TEXT_COLOR
            void Set(int attribute, int value) => DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }

        static int ColorRef(Color color) => color.R | color.G << 8 | color.B << 16;
    }

    public static TextBlock Text(string text, double size = 14, string color = Ink, bool strong = false) => new()
    {
        Text = text, FontSize = size, Foreground = Brush(color),
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static TextBlock Wrap(string text, double size = 14, string color = Ink, bool strong = false)
    {
        var block = Text(text, size, color, strong);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextTrimming = TextTrimming.None;
        return block;
    }

    public static Border Box(UIElement? content = null, string background = Surface, double radius = 0,
        Thickness padding = default, string? stroke = null) => new()
    {
        Child = content, Background = Brush(background), CornerRadius = new(radius), Padding = padding,
        BorderBrush = stroke is null ? null : Brush(stroke), BorderThickness = new(stroke is null ? 0 : 1)
    };

    public static Border Rule(string color = Line) => new() { Height = 1, Background = Brush(color) };
    public static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var row = Stack(children);
        row.Orientation = Orientation.Horizontal;
        return row;
    }

    public static Grid Columns(params GridLength[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    public static void Put(Grid grid, UIElement child, int column, int row = 0)
    {
        Grid.SetColumn(child, column);
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }

    public static readonly GridLength Fill = new(1, GridUnitType.Star);

    public static Button Button(string label, Action click, string background = Surface, string foreground = Ink,
        string? hint = null, double height = 34, Thickness? padding = null, double size = 13, string? stroke = null)
    {
        var button = new Button
        {
            Content = Text(label, size, foreground, true), Height = height, Padding = padding ?? new(11, 0, 11, 0),
            Background = Brush(background), BorderBrush = Brush(stroke ?? background), BorderThickness = new(1),
            Foreground = Brush(foreground), Cursor = Cursors.Hand, ToolTip = hint,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Template = ButtonTemplate()
        };
        AutomationProperties.SetName(button, hint ?? label);
        button.Click += (_, _) => click();
        return button;
    }

    private static ControlTemplate? buttonTemplate;
    private static ControlTemplate ButtonTemplate()
    {
        if (buttonTemplate is not null) return buttonTemplate;
        var border = new FrameworkElementFactory(typeof(Border), "Chrome");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
            new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,
            new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        AddTrigger(UIElement.IsMouseOverProperty, true, UIElement.OpacityProperty, 0.78);
        AddTrigger(UIElement.IsEnabledProperty, false, UIElement.OpacityProperty, 0.48);
        AddTrigger(UIElement.IsKeyboardFocusedProperty, true, Border.BorderBrushProperty, Brush("#8070F5"));
        return buttonTemplate = template;

        void AddTrigger(DependencyProperty property, object value, DependencyProperty target, object result)
        {
            var trigger = new Trigger { Property = property, Value = value };
            trigger.Setters.Add(new Setter(target, result, "Chrome"));
            template.Triggers.Add(trigger);
        }
    }

    public static ScrollViewer Scroll(UIElement content, bool horizontal = false) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        CanContentScroll = false
    };

    public static (string Text, string Fill, string DarkFill) Priority(int priority) => priority switch
    {
        4 => ("Priority1Text", "Priority1Fill", "#722C46"),
        3 => ("Priority2Text", "Priority2Fill", "#6F452C"),
        2 => ("Priority3Text", "Priority3Fill", "#334D7D"),
        _ => ("Priority4Text", "Priority4Fill", "#4A475C")
    };

    public static string EventColor(Entry entry)
    {
        var color = entry.Color;
        if (color is { Length: 7 } && color[0] == '#' &&
            Uri.IsHexDigit(color[1]) && Uri.IsHexDigit(color[2]) && Uri.IsHexDigit(color[3]) &&
            Uri.IsHexDigit(color[4]) && Uri.IsHexDigit(color[5]) && Uri.IsHexDigit(color[6]))
            return color;
        return Accent;
    }

    public static Button Check(Entry task, AppState state, bool dark = false)
    {
        var tone = Priority(task.Priority);
        var busy = state.IsPending(task);
        var check = Button(busy ? "…" : "", () => _ = state.CompleteAsync(task),
            dark ? tone.DarkFill : tone.Fill, dark ? LightText : tone.Text,
            $"Dokončit: {task.Title} (P{5 - task.Priority})", 20, new Thickness(0), 13,
            dark ? "#C9B9D2" : tone.Text);
        check.Width = 20;
        check.IsEnabled = !busy;
        return check;
    }

    public static string ItemDetails(Entry item, DateTime day) => string.Join("\n", new[]
    {
        item.Title, $"{Agenda.Time(item, day)} · {item.Source}", item.Location,
        item.IsTask ? $"Priorita P{5 - item.Priority}" : null,
        item.Deadline is { } date ? $"Dokončit do {Agenda.Date(date, "d. M. yyyy")}" : null
    }.WhereNotEmpty());

    private static IEnumerable<string> WhereNotEmpty(this IEnumerable<string?> lines)
    {
        foreach (var line in lines)
            if (!string.IsNullOrWhiteSpace(line)) yield return line;
    }

    public static void Details(Window owner, Entry item, DateTime day, AppState state, Action? edit = null)
    {
        var details = new Window
        {
            Title = item.IsTask ? "Detail úkolu" : "Detail události", Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 480,
            SizeToContent = SizeToContent.Height, MaxHeight = 620, ResizeMode = ResizeMode.NoResize,
            FontFamily = new FontFamily("Segoe UI"), Background = Brush(Surface)
        };
        ThemeTitleBar(details);
        var title = Wrap(item.Title, 23, Ink, true);
        var date = item.Start is null ? "" : Agenda.Date(day, "d. MMMM yyyy") + " · ";
        var meta = Wrap($"{date}{Agenda.Time(item, day)} · {item.Source}", 13, Muted);
        meta.Margin = new(0, 8, 0, 12);
        var panel = Stack(title, meta);
        if (item.Location is { Length: > 0 } location) panel.Children.Add(Wrap(location, 14));
        if (item.IsTask) panel.Children.Add(Text($"Priorita P{5 - item.Priority}", 13, Priority(item.Priority).Text, true));
        if (item.Deadline is { } deadline) panel.Children.Add(Text($"Dokončit do {Agenda.Date(deadline, "d. M. yyyy")}", 13, Muted));
        if (item.Notes is { Length: > 0 } notes)
        {
            var scroll = Scroll(Wrap(notes));
            scroll.MaxHeight = 220;
            scroll.Margin = new(0, 12, 0, 0);
            panel.Children.Add(scroll);
        }
        var buttons = Row();
        buttons.Margin = new(0, 18, 0, 0);
        if (edit is not null)
            buttons.Children.Add(Button("Upravit", () => { details.Close(); edit(); }, AccentFill, OnAccent));
        if (item.Url is { Length: > 0 } url)
        {
            var open = Button(item.IsTask ? "Otevřít v Todoistu" : "Otevřít v Kalendáři", () => OpenLink(owner, url));
            buttons.Children.Add(open);
        }
        if (item.IsTask)
            buttons.Children.Add(Button("Dokončit", () => { _ = state.CompleteAsync(item); details.Close(); }, AccentFill, OnAccent));
        buttons.Children.Add(Button("Zavřít", details.Close, Backdrop));
        panel.Children.Add(buttons);
        details.Content = Box(panel, padding: new(24));
        details.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) details.Close(); };
        details.ShowDialog();
    }

    public static void OpenLink(Window owner, string url)
    {
        try { Api.Open(url); }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(owner, "Odkaz se nepodařilo otevřít ve výchozím prohlížeči.", "ToDoCal");
        }
    }
}
