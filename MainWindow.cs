using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ToDoCal.Ui;

namespace ToDoCal;

internal sealed class MainWindow : Window
{
    private const double HourHeight = 54;
    private readonly AppState state;
    private readonly CalendarFeed feed;
    private readonly ContentControl frame = new();
    private DateTime focusDate = DateTime.Today;
    private AgendaView view = AgendaView.ThreeDays;
    private ScrollViewer? timeScroll;
    private double desiredOffset = HourHeight * 8;
    private Border? clockLine;
    private SettingsWindow? settings;
    private bool fullscreen;
    private WindowState previousWindowState;
    private Rect previousBounds;
    public event Action? RefreshRequested;
    public event Action? TrayRequested;

    public MainWindow(AppState state)
    {
        this.state = state;
        feed = new(state, Render);
        Title = "ToDoCal";
        Width = 1280;
        Height = 840;
        MinWidth = 850;
        MinHeight = 550;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        ThemeTitleBar(this);
        UseLayoutRounding = true;
        Content = frame;
        frame.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        frame.VerticalContentAlignment = VerticalAlignment.Stretch;
        state.Changed += () => { if (IsVisible) Render(); };
        state.AccountsChanged += async () => await RefreshAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F11 || (fullscreen && e.Key == Key.Escape))
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            if (e.Key == Key.F5)
            {
                RefreshRequested?.Invoke();
                e.Handled = true;
            }
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) Render(); };
        Render();
    }

    public Task RefreshAsync() => feed.LoadAsync(Agenda.Range(focusDate, view));

    public void OnMidnight(DateTime previous)
    {
        if (focusDate == previous) Navigate(DateTime.Today);
        else Render();
    }

    public void UpdateClock()
    {
        if (clockLine is not null) System.Windows.Controls.Canvas.SetTop(clockLine, DateTime.Now.TimeOfDay.TotalHours * HourHeight);
    }

    public void OpenSettings(SettingsPage page)
    {
        if (settings is not null)
        {
            settings.ShowPage(page);
            settings.Activate();
            return;
        }
        var dialog = new SettingsWindow(state, page) { Owner = this };
        settings = dialog;
        dialog.Closed += (_, _) =>
        {
            settings = null;
            if (dialog.AccountsChanged) RefreshRequested?.Invoke();
        };
        dialog.ShowDialog();
    }

    private void Navigate(DateTime date, AgendaView? mode = null)
    {
        focusDate = date.Date;
        view = mode ?? view;
        desiredOffset = HourHeight * 8;
        _ = RefreshAsync();
    }

    private void Step(int direction)
    {
        Navigate(view switch
        {
            AgendaView.Month => focusDate.AddMonths(direction),
            AgendaView.Week => focusDate.AddDays(direction * 7),
            AgendaView.ThreeDays => focusDate.AddDays(direction * 3),
            _ => focusDate.AddDays(direction)
        });
    }

    private void ToggleFullscreen()
    {
        fullscreen = !fullscreen;
        if (fullscreen)
        {
            previousWindowState = WindowState;
            previousBounds = RestoreBounds;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            DesktopPlacement.FillMonitor(this);
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            if (!previousBounds.IsEmpty)
            {
                Left = previousBounds.Left;
                Top = previousBounds.Top;
                Width = previousBounds.Width;
                Height = previousBounds.Height;
            }
            WindowState = previousWindowState;
        }
        Render();
    }

    private void Render()
    {
        clockLine = null;
        var range = Agenda.Range(focusDate, view);
        var items = state.GetEntries(range, feed.Events).ToArray();
        var shell = Columns(new GridLength(204), Fill);
        Put(shell, Sidebar(), 0);

        var workspace = new DockPanel();
        var header = Header(range);
        DockPanel.SetDock(header, Dock.Top);
        workspace.Children.Add(header);
        var footer = Footer(items);
        DockPanel.SetDock(footer, Dock.Bottom);
        workspace.Children.Add(footer);
        var content = view == AgendaView.Month ? Month(range, items) : Timeline(range, items, desiredOffset);
        var card = Box(content, radius: 11, stroke: Line);
        card.ClipToBounds = true;
        card.Margin = new(20, 0, 20, 0);
        workspace.Children.Add(card);
        Put(shell, workspace, 1);
        frame.Content = shell;
    }

    private FrameworkElement Sidebar()
    {
        var panel = new DockPanel();
        var top = Stack();
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        var logo = Box(Text("✓", 19, OnAccent, true), AccentFill, 9, new(9, 1, 9, 2));
        var brand = Text("ToDoCal", 22, Ink, true);
        brand.Margin = new(9, 0, 0, 0);
        var gear = Button("Nastavení", () => OpenSettings(SettingsPage.Appearance), SidebarFill, Muted,
            "Nastavení", 31, new Thickness(0), stroke: Line);
        gear.Width = 31;
        var glyph = Text("\uE713", 15, Ink);
        glyph.FontFamily = new FontFamily("Segoe MDL2 Assets");
        gear.Content = glyph;
        gear.Margin = new(7, 0, 0, 0);
        var branding = Columns(GridLength.Auto, Fill, GridLength.Auto);
        logo.VerticalAlignment = VerticalAlignment.Center;
        Put(branding, logo, 0);
        Put(branding, brand, 1);
        Put(branding, gear, 2);
        top.Children.Add(branding);

        var monthly = Columns(Fill, GridLength.Auto, GridLength.Auto);
        monthly.Margin = new(0, 34, 0, 8);
        Put(monthly, Text(Agenda.Capital(Agenda.Date(focusDate, "MMMM yyyy")), 13, Ink, true), 0);
        Put(monthly, Button("‹", () => Navigate(focusDate.AddMonths(-1)), SidebarFill, hint: "Předchozí měsíc",
            height: 24, padding: new(6, 0, 6, 0), size: 16), 1);
        Put(monthly, Button("›", () => Navigate(focusDate.AddMonths(1)), SidebarFill, hint: "Další měsíc",
            height: 24, padding: new(6, 0, 6, 0), size: 16), 2);
        top.Children.Add(monthly);

        var mini = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7 };
        foreach (var label in new[] { "Po", "Út", "St", "Čt", "Pá", "So", "Ne" })
        {
            var text = Text(label, 10, Muted, true);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.Height = 22;
            mini.Children.Add(text);
        }
        foreach (var day in Agenda.Range(focusDate, AgendaView.Month).Days)
        {
            var picked = day == focusDate;
            var active = day == DateTime.Today;
            var bg = picked ? AccentFill : active ? Soft : SidebarFill;
            var fg = picked ? OnAccent : day.Month == focusDate.Month ? Ink : Muted;
            mini.Children.Add(Button(day.Day.ToString(), () => Navigate(day), bg, fg,
                Agenda.Date(day, "dddd d. MMMM yyyy"), 25, new(0), 11));
        }
        top.Children.Add(mini);

        var rule = Rule();
        rule.Margin = new(0, 22, 0, 16);
        top.Children.Add(rule);
        var googleText = state.Demo || state.HasGoogle ? "Google Kalendář" : "Google · nepřipojeno";
        var todoistText = state.Demo || state.HasTodoist ? "Todoist" : "Todoist · nepřipojeno";
        top.Children.Add(Source(googleText, Accent));
        top.Children.Add(Source(todoistText, "#BB4D62"));

        var bottom = Stack();
        DockPanel.SetDock(bottom, Dock.Bottom);
        panel.Children.Add(bottom);
        if (state.Demo)
        {
            var demo = Box(Text("Ukázková data", 12, Accent, true), Soft, 6, new(10, 7, 10, 7));
            demo.Margin = new(0, 0, 0, 7);
            bottom.Children.Add(demo);
        }
        var overview = Button("Denní přehled", () => TrayRequested?.Invoke(), Surface, stroke: Line);
        overview.HorizontalContentAlignment = HorizontalAlignment.Left;
        overview.Margin = new(0, 0, 0, 5);
        bottom.Children.Add(overview);
        var accounts = Button("Připojení účtů", () => OpenSettings(SettingsPage.Accounts), Surface, stroke: Line);
        accounts.HorizontalContentAlignment = HorizontalAlignment.Left;
        bottom.Children.Add(accounts);
        panel.Children.Add(new Border());
        return Box(panel, SidebarFill, padding: new(17, 24, 17, 18));
    }

    private static UIElement Source(string label, string color)
    {
        var mark = Box(background: color, radius: 4);
        mark.Width = mark.Height = 8;
        mark.Margin = new(0, 0, 9, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        var row = Row(mark, Text(label, 12, Muted, true));
        row.Margin = new(2, 0, 0, 9);
        return row;
    }

    private FrameworkElement Header(DayRange range)
    {
        var panel = Columns(Fill, GridLength.Auto);
        panel.Margin = new(20, 18, 20, 14);
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = view switch
        {
            AgendaView.Month => Agenda.Date(focusDate, "MMMM yyyy"),
            AgendaView.Day => Agenda.Date(focusDate, "dddd d. MMMM"),
            _ when range.Start.Month == range.End.AddDays(-1).Month =>
                $"{Agenda.Date(range.Start, "d.")}–{Agenda.Date(range.End.AddDays(-1), "d. MMMM")}",
            _ => $"{Agenda.Date(range.Start, "d. MMMM")} – {Agenda.Date(range.End.AddDays(-1), "d. MMMM")}"
        };
        var heading = Text(Agenda.Capital(title), 29, Ink, true);
        var top = Stack();
        if (view != AgendaView.Month) top.Children.Add(Text(focusDate.Year.ToString(), 12, Muted, true));
        top.Children.Add(heading);
        Put(panel, top, 0);
        var controls = Row(
            Button("↻", () => RefreshRequested?.Invoke(), Surface, hint: "Obnovit (F5)", size: 16, stroke: Line),
            Button(fullscreen ? "Ukončit celou obrazovku" : "Celá obrazovka", ToggleFullscreen,
                Surface, hint: "Přepnout režim celé obrazovky (F11)", stroke: Line));
        controls.VerticalAlignment = VerticalAlignment.Top;
        controls.Children[1].SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
        Put(panel, controls, 1);

        var navigation = Row(
            Button("‹", () => Step(-1), Surface, hint: "Předchozí období", size: 17, stroke: Line),
            Button("Dnes", () => Navigate(DateTime.Today), Surface, stroke: Line),
            Button("›", () => Step(1), Surface, hint: "Další období", size: 17, stroke: Line));
        navigation.Margin = new(0, 12, 0, 0);
        Put(panel, navigation, 0, 1);
        var switcher = Row();
        foreach (var (mode, label) in new[]
        {
            (AgendaView.Day, "Den"), (AgendaView.ThreeDays, "3 dny"), (AgendaView.Week, "Týden"),
            (AgendaView.Month, "Měsíc")
        })
            switcher.Children.Add(Button(label, () => Navigate(focusDate, mode),
                mode == view ? AccentFill : Surface, mode == view ? OnAccent : Muted, height: 29));
        var segment = Box(switcher, Surface, 8, new(3), Line);
        segment.VerticalAlignment = VerticalAlignment.Bottom;
        Put(panel, segment, 1, 1);
        return panel;
    }

    private FrameworkElement Footer(Entry[] items)
    {
        var errors = new[] { state.ActionError, feed.Error, state.TodoistError, state.StorageError }
            .OfType<string>().ToArray();
        var count = $"{items.Count(x => !x.IsTask)} událostí · {items.Count(x => x.IsTask)} úkolů";
        var unscheduled = state.Tasks.Count(x => x.Start is null);
        var grid = Columns(Fill, GridLength.Auto);
        grid.Margin = new(21, 5, 21, 7);
        var status = errors.Length > 0 ? string.Join("  •  ", errors)
            : feed.Loading || state.LoadingTasks ? "Načítám přehled…" : count;
        var label = Wrap(status, 12, errors.Length > 0 ? Danger : Muted);
        label.MinHeight = 27;
        Put(grid, label, 0);
        if (unscheduled > 0)
            Put(grid, Button($"Bez termínu ({unscheduled})", ShowUnscheduled, Backdrop, Muted, height: 28), 1);
        return grid;
    }

    private void ShowUnscheduled()
    {
        var dialog = new Window
        {
            Owner = this, Title = "Úkoly bez termínu", Width = 470, Height = 485, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush(Surface)
        };
        ThemeTitleBar(dialog);
        var panel = Stack();
        panel.Margin = new(18);
        void Load()
        {
            panel.Children.Clear();
            panel.Children.Add(Text("Úkoly bez termínu", 22, Ink, true));
            foreach (var task in state.Tasks.Where(x => x.Start is null).OrderByDescending(x => x.Priority))
                panel.Children.Add(ItemRow(task, DateTime.Today, true));
            if (state.ActionError is { } error) panel.Children.Add(Wrap(error, 12, Danger));
        }
        Load();
        state.Changed += Load;
        dialog.Closed += (_, _) => state.Changed -= Load;
        dialog.Content = Scroll(panel);
        dialog.ShowDialog();
    }

    private static Grid DaysGrid(int count, bool gutter = false)
    {
        var sizes = Enumerable.Repeat(Fill, count);
        return Columns((gutter ? sizes.Prepend(new GridLength(53)) : sizes).ToArray());
    }

    private FrameworkElement Timeline(DayRange range, Entry[] items, double offset)
    {
        var dock = new DockPanel();
        var header = DaysGrid(range.Length, true);
        var top = Stack(header, Rule());
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var all = DaysGrid(range.Length, true);
        var weekday = range.Days.ToArray();
        var daily = weekday.Select(day => Agenda.ForDay(items, day).ToArray()).ToArray();
        var hasAllDay = daily.Any(day => day.Any(x => x.AllDay));
        var zone = Text(Agenda.Date(DateTimeOffset.Now.LocalDateTime, "zzz"), 10, Muted, true);
        zone.HorizontalAlignment = HorizontalAlignment.Center;
        Put(header, zone, 0);
        if (hasAllDay) Put(all, Box(Wrap("Celý den", 10, Muted), padding: new(7)), 0);
        for (var index = 0; index < weekday.Length; index++)
        {
            var day = weekday[index];
            var selected = day == DateTime.Today;
            var background = selected ? TodayFill : Surface;
            Put(header, Button(Agenda.Capital(Agenda.Date(day, "ddd d. M.")), () => Navigate(day, AgendaView.Day),
                background, selected ? Accent : Ink, Agenda.Date(day, "dddd d. MMMM"), height: 45), index + 1);
            if (!hasAllDay) continue;
            var strip = Stack();
            var untimed = daily[index].Where(x => x.AllDay).ToArray();
            foreach (var item in untimed) strip.Children.Add(ItemRow(item, day, true));
            var list = Scroll(strip);
            list.MaxHeight = 125;
            list.MinHeight = 32;
            Put(all, ColumnBorder(list, background), index + 1);
        }
        if (hasAllDay) { top.Children.Add(all); top.Children.Add(Rule()); }

        var body = DaysGrid(range.Length, true);
        var hours = new System.Windows.Controls.Canvas { Height = 24 * HourHeight, ClipToBounds = true };
        for (var hour = 0; hour < 24; hour++)
        {
            var time = Text($"{hour:00}:00", 10, Muted);
            System.Windows.Controls.Canvas.SetTop(time, hour * HourHeight + 4);
            System.Windows.Controls.Canvas.SetLeft(time, 13);
            hours.Children.Add(time);
        }
        Put(body, hours, 0);
        for (var index = 0; index < weekday.Length; index++)
            Put(body, TimeColumn(weekday[index], daily[index].Where(x => !x.AllDay)), index + 1);
        timeScroll = Scroll(body);
        var viewer = timeScroll;
        viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        viewer.Loaded += (_, _) => viewer.ScrollToVerticalOffset(offset);
        viewer.ScrollChanged += (_, e) =>
        {
            if (viewer == timeScroll && e.VerticalChange != 0) desiredOffset = e.VerticalOffset;
        };
        dock.Children.Add(viewer);
        return dock;
    }

    private static Border ColumnBorder(UIElement content, string color = Surface)
    {
        var border = Box(content, color, stroke: Line);
        border.BorderThickness = new(1, 0, 0, 0);
        return border;
    }

    private FrameworkElement TimeColumn(DateTime day, IEnumerable<Entry> entries)
    {
        var field = new System.Windows.Controls.Canvas
        {
            Height = 24 * HourHeight, ClipToBounds = true,
            Background = Brush(day == DateTime.Today ? TodayTimeline :
                day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? WeekendFill : Surface)
        };
        void Place(FrameworkElement element, double start, double inset, double leftFraction = 0, double widthFraction = 1)
        {
            void Adjust()
            {
                System.Windows.Controls.Canvas.SetLeft(element, field.ActualWidth * leftFraction + inset);
                element.Width = Math.Max(0, field.ActualWidth * widthFraction - inset * 2);
            }
            System.Windows.Controls.Canvas.SetTop(element, start);
            field.Children.Add(element);
            field.SizeChanged += (_, _) => Adjust();
            Adjust();
        }

        for (var hour = 0; hour < 24; hour++)
            Place(Rule(), hour * HourHeight, 0);
        var blocks = entries.Select(item =>
        {
            var start = Math.Clamp((item.Start!.Value - day).TotalHours * HourHeight, 0, field.Height - 1);
            var end = item.End is { } finish ? (finish - day).TotalHours * HourHeight : start + 46;
            return (Item: item, Start: start, End: Math.Min(field.Height, Math.Max(start + 35, end)));
        }).OrderBy(x => x.Start).ThenByDescending(x => x.End).ToArray();

        for (var first = 0; first < blocks.Length;)
        {
            var endOfGroup = blocks[first].End;
            var next = first + 1;
            while (next < blocks.Length && blocks[next].Start < endOfGroup)
            {
                endOfGroup = Math.Max(endOfGroup, blocks[next].End);
                next++;
            }
            List<double> laneEnds = [];
            var positions = new int[next - first];
            for (var i = first; i < next; i++)
            {
                var lane = laneEnds.FindIndex(end => end <= blocks[i].Start);
                if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(blocks[i].End); }
                else laneEnds[lane] = blocks[i].End;
                positions[i - first] = lane;
            }
            for (var i = first; i < next; i++)
            {
                var block = blocks[i];
                var card = TimeCard(block.Item, day, Math.Max(1, block.End - block.Start - 2));
                Place(card, block.Start + 1, 2, (double)positions[i - first] / laneEnds.Count, 1.0 / laneEnds.Count);
            }
            first = next;
        }
        if (day == DateTime.Today)
        {
            clockLine = new Border { Background = Brush("#DB5076"), Height = 2, IsHitTestVisible = false };
            Place(clockLine, DateTime.Now.TimeOfDay.TotalHours * HourHeight, 0);
        }
        return ColumnBorder(field);
    }

    private FrameworkElement TimeCard(Entry item, DateTime day, double height)
    {
        var grid = Columns(GridLength.Auto, Fill);
        if (item.IsTask)
        {
            var check = Check(item, state);
            check.Margin = new(0, 0, 4, 0);
            Put(grid, check, 0);
        }
        var color = item.IsTask ? Priority(item.Priority).Text : CalendarText;
        var meta = $"{Agenda.Time(item, day)} · {item.Source}";
        var detail = Button(item.Title, () => Details(this, item, day, state), "#00FFFFFF", color,
            ItemDetails(item, day), Math.Max(1, height - 2), new Thickness(0), 12);
        detail.HorizontalContentAlignment = HorizontalAlignment.Left;
        if (height >= 32)
            detail.Content = Stack(Text(item.Title, 12, color, true), Text(meta, 10, Muted));
        Put(grid, detail, 1);
        var card = Box(grid, item.IsTask ? Priority(item.Priority).Fill : CalendarCard, 4, new(4, 0, 4, 0),
            item.IsTask ? Priority(item.Priority).Text : EventColor(item));
        card.BorderThickness = new(3, 0, 0, 0);
        card.Height = height;
        card.ClipToBounds = true;
        return card;
    }

    private FrameworkElement ItemRow(Entry item, DateTime day, bool compact)
    {
        var bg = item.IsTask ? TaskList : CalendarList;
        var row = Columns(GridLength.Auto, Fill);
        if (item.IsTask)
        {
            var check = Check(item, state);
            check.Margin = new(3, 1, 3, 1);
            Put(row, check, 0);
        }
        else
        {
            var mark = Box(background: EventColor(item), radius: 2);
            mark.Width = 3;
            mark.Margin = new(3, 4, 3, 4);
            Put(row, mark, 0);
        }
        var time = !item.AllDay && item.Start is { } start ? Agenda.Date(start < day ? day : start, "HH:mm") + "  " : "";
        var open = Button(time + item.Title, () => Details(this, item, day, state), bg, Ink,
            ItemDetails(item, day), compact ? 31 : 26, new(2, 0, 2, 0), 11);
        if (compact)
            open.Content = Stack(Text(time + item.Title, 11, Ink, true), Text(item.Source, 10, Muted));
        open.HorizontalContentAlignment = HorizontalAlignment.Left;
        Put(row, open, 1);
        var box = Box(row, bg, 5);
        box.Margin = new(3, 2, 3, 1);
        return box;
    }

    private FrameworkElement Month(DayRange range, Entry[] items)
    {
        var dock = new DockPanel();
        var labels = DaysGrid(7);
        foreach (var (day, index) in range.Days.Take(7).Select((day, index) => (day, index)))
        {
            var label = Text(Agenda.Capital(Agenda.Date(day, "dddd")), 11, Muted, true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            Put(labels, Box(label, Backdrop, padding: new(3, 9, 3, 9)), index);
        }
        DockPanel.SetDock(labels, Dock.Top);
        dock.Children.Add(labels);
        var month = DaysGrid(7);
        for (var row = 0; row < range.Length / 7; row++)
            month.RowDefinitions.Add(new RowDefinition { Height = Fill, MinHeight = 54 });
        foreach (var (day, index) in range.Days.Select((day, index) => (day, index)))
        {
            var selected = day == DateTime.Today;
            var inMonth = day.Month == focusDate.Month;
            var bg = selected ? TodayFill : inMonth ? Surface : OutsideMonth;
            var cell = new DockPanel();
            var header = Button(day.Day.ToString(), () => Navigate(day, AgendaView.Day),
                selected ? AccentFill : bg, selected ? OnAccent : inMonth ? Ink : Muted,
                Agenda.Date(day, "dddd d. MMMM yyyy"), 23, new(7, 0, 7, 0), 11);
            header.HorizontalAlignment = HorizontalAlignment.Left;
            header.Margin = new(3, 2, 0, 0);
            DockPanel.SetDock(header, Dock.Top);
            cell.Children.Add(header);
            var agenda = Stack();
            foreach (var item in Agenda.ForDay(items, day)) agenda.Children.Add(ItemRow(item, day, false));
            var scroll = Scroll(agenda);
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            cell.Children.Add(scroll);
            var border = Box(cell, bg, stroke: Line);
            border.BorderThickness = new(1, 1, 0, 0);
            Put(month, border, index % 7, index / 7);
        }
        dock.Children.Add(month);
        return dock;
    }
}
