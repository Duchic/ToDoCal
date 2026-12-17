using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed record AccentOption(ThemeAccent Id, string Label, string LightFill, string DarkFill, string DarkText);

internal static class Ui
{
    public const string Ink = nameof(Ink), Muted = nameof(Muted), Accent = nameof(Accent),
        AccentFill = nameof(AccentFill), OnAccent = "#FFFFFF", Soft = nameof(Soft),
        Surface = nameof(Surface), Backdrop = nameof(Backdrop), SidebarFill = nameof(SidebarFill),
        Line = nameof(Line), Danger = nameof(Danger), TodayFill = nameof(TodayFill),
        TodayTimeline = nameof(TodayTimeline), WeekendFill = nameof(WeekendFill),
        OutsideMonth = nameof(OutsideMonth), CalendarCard = nameof(CalendarCard),
        CalendarText = nameof(CalendarText), CalendarList = nameof(CalendarList), TaskList = nameof(TaskList),
        DeadlineFill = nameof(DeadlineFill), CompletedFill = nameof(CompletedFill), FocusOutline = nameof(FocusOutline),
        Dark = nameof(Dark), DarkPanel = nameof(DarkPanel), DarkLine = nameof(DarkLine),
        LightText = nameof(LightText), LightSecondary = nameof(LightSecondary);

    public static IReadOnlyList<AccentOption> AccentOptions =>
    [
        new(ThemeAccent.Purple, Translate("Purple"), "#5B49C9", "#6950CB", "#BEAEFF"),
        new(ThemeAccent.Blue, Translate("Blue"), "#245DAA", "#2B66BB", "#9FCBFF"),
        new(ThemeAccent.Teal, Translate("Teal"), "#126D65", "#10756B", "#8ADCD1"),
        new(ThemeAccent.Green, Translate("Green"), "#3D692B", "#47722F", "#B2D895"),
        new(ThemeAccent.Orange, Translate("Orange"), "#A0460F", "#A94A13", "#FFBF91"),
        new(ThemeAccent.Rose, Translate("Rose"), "#A73264", "#AB3B70", "#FFADD0")
    ];

    private static readonly Dictionary<string, (string Light, string Dark)> DefaultPalette = new()
    {
        [Ink] = ("#242339", "#F2F1FA"),
        [Muted] = ("#626178", "#B6B4CA"),
        [Accent] = (AccentOptions[0].LightFill, AccentOptions[0].DarkText),
        [AccentFill] = (AccentOptions[0].LightFill, AccentOptions[0].DarkFill),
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
        [CompletedFill] = ("#F3F4F7", "#32343F"),
        [FocusOutline] = ("#6B55D7", "#BEAEFF"),
        [Dark] = ("#232334", "#232334"),
        [DarkPanel] = ("#2D2C40", "#2D2C40"),
        [DarkLine] = ("#414056", "#414056"),
        [LightText] = ("#F6F4FF", "#F6F4FF"),
        [LightSecondary] = ("#C4C1D5", "#C4C1D5"),
        ["Priority1Text"] = ("#B62D4E", "#FFACC0"),
        ["Priority1Fill"] = ("#FADEE7", "#532B40"),
        ["Priority2Text"] = ("#9C5419", "#F8C48E"),
        ["Priority2Fill"] = ("#FBE6D0", "#4D372B"),
        ["Priority3Text"] = ("#2C59AB", "#B7CFFF"),
        ["Priority3Fill"] = ("#E0EAFF", "#2B3C5C"),
        ["Priority4Text"] = ("#605F79", "#D4D2E5"),
        ["Priority4Fill"] = ("#E9E8F0", "#424053")
    };

    private static readonly Dictionary<string, Color> BlackPalette = new Dictionary<string, string>
    {
        [Ink] = "#F2F2F2",
        [Muted] = "#B5B5B5",
        [Soft] = "#202020",
        [Surface] = "#000000",
        [Backdrop] = "#0C0C0C",
        [SidebarFill] = "#080808",
        [Line] = "#2D2D2D",
        [TodayFill] = "#171717",
        [TodayTimeline] = "#080808",
        [WeekendFill] = "#0F0F0F",
        [OutsideMonth] = "#0D0D0D",
        [CalendarCard] = "#191919",
        [CalendarText] = "#EDEDED",
        [CalendarList] = "#171717",
        [TaskList] = "#141414",
        [DeadlineFill] = "#2C151C",
        [CompletedFill] = "#252525",
        [Dark] = "#000000",
        [DarkPanel] = "#171717",
        [DarkLine] = "#333333",
        [LightText] = "#F2F2F2",
        [LightSecondary] = "#B5B5B5",
        ["Priority1Fill"] = "#321C23",
        ["Priority2Fill"] = "#302117",
        ["Priority3Fill"] = "#182435",
        ["Priority4Text"] = "#D4D4D4",
        ["Priority4Fill"] = "#232323"
    }.ToDictionary(pair => pair.Key, pair => ParseColor(pair.Value));

    private static readonly Dictionary<string, SolidColorBrush> LiteralBrushes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (SolidColorBrush Source, SolidColorBrush Brush)> ThemeBrushes = new();
    private static Dictionary<string, (Color Light, Color Dark)> palette = BuildPalette(ThemeAccent.Purple);
    private static ThemeAccent accentColor;
    private static AppTheme themeMode;
    private static event Action? ThemeChanged;

    public static void ApplyTheme(AppTheme mode, ThemeAccent accent)
    {
        if (themeMode == mode && accentColor == accent) return;
        if (accentColor != accent) palette = BuildPalette(accent);
        accentColor = accent;
        themeMode = mode;
        foreach (var (role, brushes) in ThemeBrushes)
            brushes.Source.Color = ThemeColor(role, palette[role]);
        ThemeChanged?.Invoke();
    }

    private static Color ThemeColor(string role, (Color Light, Color Dark) colors) => themeMode switch
    {
        AppTheme.Light => colors.Light,
        AppTheme.Black when BlackPalette.TryGetValue(role, out var neutral) => neutral,
        _ => colors.Dark
    };

    private static Dictionary<string, (Color Light, Color Dark)> BuildPalette(ThemeAccent accent)
    {
        var colors = DefaultPalette.ToDictionary(pair => pair.Key,
            pair => (Light: ParseColor(pair.Value.Light), Dark: ParseColor(pair.Value.Dark)));
        if (accent == ThemeAccent.Purple) return colors;

        var option = AccentOptions.Single(value => value.Id == accent);
        var lightFill = ParseColor(option.LightFill);
        var darkFill = ParseColor(option.DarkFill);
        var darkText = ParseColor(option.DarkText);
        var charcoal = ParseColor("#1D1F24");
        Color Light(double tint) => Mix(Colors.White, lightFill, tint);
        Color DarkTint(double tint) => Mix(charcoal, darkText, tint);

        colors[Accent] = (lightFill, darkText);
        colors[AccentFill] = (lightFill, darkFill);
        colors[FocusOutline] = (lightFill, darkText);
        colors[Ink] = (Mix(charcoal, lightFill, .14), Mix(Colors.White, darkText, .12));
        colors[Muted] = (Mix(ParseColor("#646975"), lightFill, .19), DarkTint(.73));
        colors[Soft] = (Light(.12), DarkTint(.21));
        colors[Surface] = (Colors.White, DarkTint(.045));
        colors[Backdrop] = (Light(.045), charcoal);
        colors[SidebarFill] = (Light(.07), DarkTint(.072));
        colors[Line] = (Light(.15), DarkTint(.18));
        colors[TodayFill] = (Light(.091), DarkTint(.17));
        colors[TodayTimeline] = (Light(.027), DarkTint(.085));
        colors[WeekendFill] = (Light(.04), DarkTint(.026));
        colors[OutsideMonth] = (Light(.055), DarkTint(.022));
        colors[CalendarCard] = (Light(.13), DarkTint(.21));
        colors[CalendarText] = (Mix(charcoal, lightFill, .62), Mix(Colors.White, darkText, .48));
        colors[CalendarList] = (Light(.075), DarkTint(.155));
        colors[TaskList] = (Light(.031), DarkTint(.09));
        colors[Dark] = (DarkTint(.059), DarkTint(.059));
        colors[DarkPanel] = (DarkTint(.115), DarkTint(.115));
        colors[DarkLine] = (DarkTint(.23), DarkTint(.23));
        colors[LightSecondary] = (DarkTint(.79), DarkTint(.79));
        return colors;
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromRgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));

        byte Channel(byte first, byte last) => (byte)Math.Round(first + (last - first) * amount);
    }

    private static Color ParseColor(string value) => (Color)ColorConverter.ConvertFromString(value);

    public static SolidColorBrush Brush(string value)
    {
        if (ThemeBrushes.TryGetValue(value, out var themed)) return themed.Brush;
        if (palette.TryGetValue(value, out var colors))
        {
            var source = new SolidColorBrush(ThemeColor(value, colors));
            var brush = new SolidColorBrush(source.Color);
            // A bound brush stays live even when WPF seals a control template.
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty,
                new Binding(nameof(SolidColorBrush.Color)) { Source = source, Mode = BindingMode.OneWay });
            ThemeBrushes.Add(value, (source, brush));
            return brush;
        }
        if (LiteralBrushes.TryGetValue(value, out var literal)) return literal;
        literal = new SolidColorBrush(ParseColor(value));
        literal.Freeze();
        LiteralBrushes.Add(value, literal);
        return literal;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void StyleWindow(Window window)
    {
        window.Language = WindowLanguage;
        window.Icon = AppIcon.Window;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        window.SourceInitialized += (_, _) => Apply();
        ThemeChanged += Apply;
        window.Closed += (_, _) => ThemeChanged -= Apply;

        void Apply()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var dark = themeMode != AppTheme.Light;
            Set(20, dark ? 1 : 0); // DWMWA_USE_IMMERSIVE_DARK_MODE
            Set(35, dark ? ColorRef(ThemeColor(Surface, palette[Surface])) : -1); // DWMWA_CAPTION_COLOR
            Set(36, dark ? ColorRef(ThemeColor(Ink, palette[Ink])) : -1); // DWMWA_TEXT_COLOR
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
        AddTrigger(UIElement.IsKeyboardFocusedProperty, true, Border.BorderBrushProperty, Brush(FocusOutline));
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

    public static ResourceDictionary FluentTheme(bool dark) => new()
    {
        Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent." +
            (dark ? "Dark" : "Light") + ".xaml")
    };

    public static (string Text, string Fill, string DarkFill) Priority(int priority) => priority switch
    {
        4 => ("Priority1Text", "Priority1Fill", "#722C46"),
        3 => ("Priority2Text", "Priority2Fill", "#6F452C"),
        2 => ("Priority3Text", "Priority3Fill", "#334D7D"),
        _ => ("Priority4Text", "Priority4Fill", "#4A475C")
    };

    public static string TaskFill(string projectColor, bool completed, bool dark = false)
    {
        var background = completed ? CompletedFill : dark ? DarkPanel : TaskList;
        var tint = completed ? .08 : dark || themeMode != AppTheme.Light ? .30 : .19;
        return Mix(Brush(background).Color, Brush(projectColor).Color, tint).ToString();
    }

    public static string EventColor(Entry entry)
    {
        var color = entry.Color;
        if (color is { Length: 7 } && color[0] == '#' &&
            Uri.IsHexDigit(color[1]) && Uri.IsHexDigit(color[2]) && Uri.IsHexDigit(color[3]) &&
            Uri.IsHexDigit(color[4]) && Uri.IsHexDigit(color[5]) && Uri.IsHexDigit(color[6]))
            return color;
        return Accent;
    }

    public static FrameworkElement Check(Entry task, AppState state, bool dark = false)
    {
        var busy = state.IsPending(task);
        if (task.Completed)
        {
            if (state.CanReopen(task))
            {
                var reopen = Button(busy ? "…" : "✓", () => _ = state.ReopenAsync(task),
                    CompletedFill, Muted, Translate("ReopenNamedTask", task.Title), 20, new Thickness(0), 12, Line);
                reopen.Width = 20;
                reopen.IsEnabled = !busy;
                return reopen;
            }
            var tick = Text("✓", 12, Muted, true);
            tick.TextAlignment = TextAlignment.Center;
            var status = Box(tick, CompletedFill, 5, stroke: Line);
            status.Width = status.Height = 20;
            status.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(status, Translate("CompletedTask", task.Title));
            if (task.Recurring) status.ToolTip = Translate("OlderRecurringCompletion");
            return status;
        }
        var tone = Priority(task.Priority);
        var action = task.BlockId is null ? Translate("Complete") : Translate("CompleteWholeTask");
        var check = Button(busy ? "…" : "", () => _ = state.CompleteAsync(task),
            dark ? tone.DarkFill : tone.Fill, dark ? LightText : tone.Text,
            $"{action}: {task.Title} (P{5 - task.Priority})", 20, new Thickness(0), 13,
            dark ? "#C9B9D2" : tone.Text);
        check.Width = 20;
        check.IsEnabled = !busy;
        return check;
    }

    public static string ItemDetails(Entry item, DateTime day, string? source = null) => string.Join("\n", new[]
    {
        item.Title, $"{Agenda.Time(item, day)} · {source ?? item.Source}", item.Location,
        item.BlockId is not null ? Translate("WorkBlock") : null,
        item.IsTask ? Translate("TaskPriority", 5 - item.Priority) : null,
        item.Completed ? Translate("Completed") : null,
        item.Deadline is { } date ? Translate("DueBy", Agenda.Date(date, Translate("NumericDateFormat"))) : null,
        LabelsText(item)
    }.WhereNotEmpty());

    private static string? LabelsText(Entry item) => item.Labels is { Count: > 0 } labels
        ? Translate("Labels", string.Join(", ", labels)) : null;

    private static IEnumerable<string> WhereNotEmpty(this IEnumerable<string?> lines)
    {
        foreach (var line in lines)
            if (!string.IsNullOrWhiteSpace(line)) yield return line;
    }

    public static void Details(Window owner, Entry item, DateTime day, AppState state, Action? edit = null, Action? addBlock = null)
    {
        var details = new Window
        {
            Title = item.IsTask ? Translate("TaskDetails") : Translate("EventDetails"), Owner = owner, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 480,
            SizeToContent = SizeToContent.Height, MaxHeight = 620, ResizeMode = ResizeMode.NoResize,
            FontFamily = new FontFamily("Segoe UI"), Background = Brush(Surface)
        };
        StyleWindow(details);
        details.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
        var title = Wrap(item.Title, 23, Ink, true);
        var date = item.Start is null ? "" : Agenda.Date(day, Translate("LongDateFormat")) + " · ";
        var meta = Wrap($"{date}{Agenda.Time(item, day)} · {state.ItemSource(item)}", 13, Muted);
        meta.Margin = new(0, 8, 0, 12);
        var panel = Stack(title, meta);
        if (item.Location is { Length: > 0 } location) panel.Children.Add(Wrap(location, 14));
        if (item.Completed) panel.Children.Add(Text(Translate("CompletedWithTick"), 13, Muted, true));
        if (item.IsTask) panel.Children.Add(Text(Translate("TaskPriority", 5 - item.Priority), 13, Priority(item.Priority).Text, true));
        if (LabelsText(item) is { } labels) panel.Children.Add(Wrap(labels, 13, Muted));
        if (item.Deadline is { } deadline) panel.Children.Add(Text(Translate("DueBy", Agenda.Date(deadline, Translate("NumericDateFormat"))), 13, Muted));
        var blocks = state.WorkBlocksFor(item);
        if (blocks.Count > 0)
        {
            var duration = TimeSpan.FromMinutes(blocks.Sum(block => (block.End - block.Start).TotalMinutes));
            var hours = (int)duration.TotalHours;
            var time = hours == 0 ? $"{duration.Minutes} min" : duration.Minutes == 0 ? $"{hours} h" : $"{hours} h {duration.Minutes} min";
            var summary = Text(Translate("PlannedTime", time), 13, Muted, true);
            summary.Margin = new(0, 8, 0, 0);
            panel.Children.Add(summary);
        }
        if (addBlock is not null)
        {
            var add = Button(Translate("AddWorkBlock"), () => { details.Close(); addBlock(); }, Surface, Accent, stroke: Line);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new(0, 8, 0, 0);
            panel.Children.Add(add);
        }
        if (item.Notes is { Length: > 0 } notes)
        {
            var scroll = Scroll(Wrap(notes));
            scroll.MaxHeight = 220;
            scroll.Margin = new(0, 12, 0, 0);
            panel.Children.Add(scroll);
        }
        if (item.IsTask) panel.Children.Add(SubtaskPanel.Create(details, item, state));
        var buttons = Row();
        buttons.Margin = new(0, 18, 0, 0);
        if (edit is not null)
            buttons.Children.Add(Button(Translate("Edit"), () => { details.Close(); edit(); }, AccentFill, OnAccent));
        if (item.Url is { Length: > 0 } url)
        {
            var open = Button(item.IsTask ? Translate("OpenInTodoist") : Translate("OpenInCalendar"), () => OpenLink(owner, url));
            buttons.Children.Add(open);
        }
        if (item.IsTask && !item.Completed)
            buttons.Children.Add(Button(Translate("Complete"), () => { _ = state.CompleteAsync(item); details.Close(); }, AccentFill, OnAccent));
        else if (state.CanReopen(item))
            buttons.Children.Add(Button(Translate("ReopenTask"), () => { _ = state.ReopenAsync(item); details.Close(); }, AccentFill, OnAccent));
        buttons.Children.Add(Button(Translate("Close"), details.Close, Backdrop));
        var layout = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(Scroll(panel));
        details.Content = Box(layout, padding: new(24));
        details.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) details.Close(); };
        details.ShowDialog();
    }

    public static void OpenLink(Window owner, string url)
    {
        try { Api.Open(url); }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(owner, Translate("OpenLinkFailed"), "ToDoCal");
        }
    }
}
