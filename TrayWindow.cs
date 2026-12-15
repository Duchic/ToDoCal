using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using static ToDoCal.Ui;

namespace ToDoCal;

internal static class DesktopPlacement
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    public static void FillMonitor(Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var bounds = Forms.Screen.FromHandle(hwnd).Bounds;
        SetWindowPos(hwnd, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0014);
    }

    public static double PreparePopup(Window window, System.Drawing.Point cursor)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        var area = Forms.Screen.FromPoint(cursor).WorkingArea;
        SetWindowPos(hwnd, IntPtr.Zero, area.Right - 40, area.Bottom - 40, 0, 0, 0x0015);
        var scale = Math.Max(1, GetDpiForWindow(hwnd) / 96.0);
        return Math.Min(650, area.Height / scale - 18);
    }

    public static void AnchorPopup(Window window, System.Drawing.Point cursor)
    {
        var screen = Forms.Screen.FromPoint(cursor);
        var area = screen.WorkingArea;
        var bounds = screen.Bounds;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var popup)) return;
        var height = popup.Bottom - popup.Top;
        var width = popup.Right - popup.Left;
        var gap = Math.Max(6, (int)(GetDpiForWindow(hwnd) / 12));
        var taskbarLeft = area.Left > bounds.Left;
        var taskbarTop = area.Top > bounds.Top;
        var taskbarRight = area.Right < bounds.Right;
        var vertical = taskbarLeft || taskbarRight;
        var x = taskbarLeft ? area.Left + gap : vertical ? area.Right - width - gap : cursor.X - width + 30;
        var y = taskbarTop ? area.Top + gap : vertical ? cursor.Y - height / 2 : area.Bottom - height - gap;
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }
}

internal sealed class TrayWindow : Window
{
    private readonly AppState state;
    private readonly Action showMain;
    private readonly CalendarFeed feed;
    private DateTime focusDate = DateTime.Today;
    private DateTime hiddenAt;
    private DateTime? renderedDay;
    private System.Drawing.Point anchor;
    private bool shown;

    public TrayWindow(AppState state, Action showMain)
    {
        this.state = state;
        this.showMain = showMain;
        feed = new(state, Render);
        Title = "ToDoCal · Denní přehled";
        Width = 406;
        MaxHeight = 650;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Background = System.Windows.Media.Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        state.Changed += () => { if (shown) Render(); };
        state.AccountsChanged += async () => await RefreshIfOpenAsync();
        state.CalendarChanged += async () => await RefreshIfOpenAsync();
        state.EventSaved += feed.ApplyChange;
        Deactivated += (_, _) =>
        {
            if (!shown) return;
            hiddenAt = DateTime.UtcNow;
            Hide();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            shown = false;
            feed.Cancel();
        };
        SizeChanged += (_, _) => { if (shown && IsVisible) DesktopPlacement.AnchorPopup(this, anchor); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Hide();
            if (e.Key == Key.Left) Navigate(focusDate.AddDays(-1));
            if (e.Key == Key.Right) Navigate(focusDate.AddDays(1));
        };
    }

    public void Toggle()
    {
        if (shown) { Hide(); return; }
        if ((DateTime.UtcNow - hiddenAt).TotalMilliseconds < 180) return;
        anchor = Forms.Cursor.Position;
        focusDate = DateTime.Today;
        MaxHeight = DesktopPlacement.PreparePopup(this, anchor);
        shown = true;
        _ = RefreshIfOpenAsync();
        Show();
        DesktopPlacement.AnchorPopup(this, anchor);
        Activate();
    }

    public Task RefreshIfOpenAsync() => !shown ? Task.CompletedTask : feed.LoadAsync(new(focusDate, 1));
    public void UpdateClock() { if (shown && focusDate == DateTime.Today) Render(); }
    public void OnMidnight(DateTime previous)
    {
        if (shown && focusDate == previous) Navigate(DateTime.Today);
    }

    private void Navigate(DateTime day)
    {
        focusDate = day.Date;
        _ = RefreshIfOpenAsync();
    }

    private void Render()
    {
        var day = focusDate;
        var items = Agenda.ForDay(state.GetEntries(new(day, 1), feed.Events), day).ToList();
        var today = day == DateTime.Today;
        var top = Columns(Fill, GridLength.Auto);
        var caption = Stack(Text(Agenda.Capital(Agenda.Date(day, "dddd")), 11, LightSecondary, true),
            Text(Agenda.Date(day, "d. MMMM"), 23, LightText, true));
        Put(top, caption, 0);
        var navigation = Row(
            Button("‹", () => Navigate(day.AddDays(-1)), DarkPanel, LightText, "Předchozí den", 29, new(7, 0, 7, 0), 16),
            Button("Dnes", () => Navigate(DateTime.Today), DarkPanel, LightText, height: 29, padding: new(7, 0, 7, 0)),
            Button("›", () => Navigate(day.AddDays(1)), DarkPanel, LightText, "Další den", 29, new(7, 0, 7, 0), 16));
        navigation.VerticalAlignment = VerticalAlignment.Center;
        Put(top, navigation, 1);

        var events = items.Where(x => !x.IsTask).ToArray();
        var tasks = items.Where(x => x.IsTask).ToList();
        if (today)
            tasks.AddRange(state.Tasks.Where(x => x.Start is { } start && start.Date < day && !x.IsOn(day))
                .OrderBy(x => x.Start));
        var body = Stack(Section("Kalendář", events.Length));
        if (events.Length == 0)
            body.Children.Add(Empty(feed.Loading ? "Načítám události…" :
                state.HasGoogle || state.Demo ? "Žádné události" : "Google Kalendář lze připojit v hlavním okně."));
        var now = DateTime.Now;
        var nowDisplayed = false;
        foreach (var item in events)
        {
            if (today && !nowDisplayed && !item.AllDay && item.Start > now)
            {
                body.Children.Add(NowLine(now));
                nowDisplayed = true;
            }
            body.Children.Add(EventRow(item, day));
        }
        if (today && events.Length > 0 && !nowDisplayed) body.Children.Add(NowLine(now));

        var separator = Rule(DarkLine);
        separator.Margin = new(0, 10, 0, 0);
        body.Children.Add(separator);
        body.Children.Add(Section("Úkoly", tasks.Count));
        foreach (var task in tasks) body.Children.Add(TaskRow(task, day));
        if (tasks.Count == 0)
            body.Children.Add(Empty(state.LoadingTasks ? "Načítám úkoly…" :
                state.HasTodoist || state.Demo ? "Žádné úkoly" : "Todoist lze připojit v hlavním okně."));
        foreach (var error in new[] { state.ActionError, feed.Error, state.TodoistError }.OfType<string>())
            body.Children.Add(Empty(error, "#FFADBC"));
        var scroll = Scroll(body);
        var previousOffset = renderedDay == day && Content is Border { Child: DockPanel old } &&
            old.Children[^1] is ScrollViewer oldScroll
            ? oldScroll.VerticalOffset : 0;
        renderedDay = day;
        scroll.Loaded += (_, _) => scroll.ScrollToVerticalOffset(previousOffset);

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var open = Button("Otevřít ToDoCal  ↗", showMain, DarkPanel, LightText, height: 32);
        open.HorizontalContentAlignment = HorizontalAlignment.Left;
        open.Margin = new(0, 10, 0, 0);
        DockPanel.SetDock(open, Dock.Bottom);
        dock.Children.Add(open);
        dock.Children.Add(scroll);
        Content = Box(dock, Dark, 13, new(16, 13, 16, 14), DarkLine);
    }

    private static FrameworkElement Section(string title, int count)
    {
        var grid = Columns(Fill, GridLength.Auto);
        grid.Margin = new(0, 12, 0, 4);
        Put(grid, Text(title, 13, LightSecondary, true), 0);
        Put(grid, Text(count.ToString(), 11, LightSecondary, true), 1);
        return grid;
    }

    private TextBlock Empty(string message, string color = LightSecondary)
    {
        var text = Wrap(message, 12, color);
        text.Margin = new(0, 3, 0, 5);
        return text;
    }

    private static FrameworkElement NowLine(DateTime now)
    {
        var grid = Columns(GridLength.Auto, Fill);
        grid.Margin = new(0, 4, 0, 3);
        var label = Text("●  " + Agenda.Date(now, "HH:mm"), 10, "#F99BB7", true);
        label.Margin = new(0, 0, 7, 0);
        Put(grid, label, 0);
        Put(grid, Rule("#B76683"), 1);
        return grid;
    }

    private FrameworkElement EventRow(Entry item, DateTime day)
    {
        var row = Columns(new GridLength(65), GridLength.Auto, Fill);
        row.Margin = new(0, 2, 0, 0);
        var time = item.AllDay ? "Celý den" : Agenda.Time(item, day).Split('–')[0];
        Put(row, Text(time, 11, LightSecondary), 0);
        var mark = Box(background: EventColor(item), radius: 2);
        mark.Width = 4;
        mark.Margin = new(0, 4, 7, 4);
        Put(row, mark, 1);
        var title = Text(item.Title, 13, LightText, true);
        var subtitle = Text(item.AllDay ? item.Source : $"{Agenda.Time(item, day)} · {item.Source}", 10, LightSecondary);
        var info = Stack(title, subtitle);
        info.Margin = new(0, 2, 0, 3);
        info.ToolTip = ItemDetails(item, day);
        if (item.Url is { Length: > 0 } url)
        {
            var link = Button(item.Title, () => OpenLink(this, url), Dark, LightText, ItemDetails(item, day), 36, new(0));
            link.Content = info;
            link.HorizontalContentAlignment = HorizontalAlignment.Left;
            Put(row, link, 2);
        }
        else Put(row, info, 2);
        return row;
    }

    private FrameworkElement TaskRow(Entry item, DateTime day)
    {
        var row = Columns(GridLength.Auto, Fill, GridLength.Auto);
        var check = Check(item, state, true);
        check.Margin = new(0, 0, 9, 0);
        Put(row, check, 0);
        var title = Text(item.Title, 13, LightText, true);
        var group = Text(item.Source, 11, LightSecondary);
        var info = Stack(title, group);
        info.Margin = new(0, 1, 5, 1);
        info.ToolTip = ItemDetails(item, item.Start?.Date ?? day);
        Put(row, info, 1);
        if (item.Start is { } start && start.Date < day && !item.IsOn(day))
            Put(row, Text($"Po termínu · {Agenda.Date(start, "d. M.")}", 10, "#FFADBC", true), 2);
        else if (!item.AllDay)
            Put(row, Text(Agenda.Time(item, day), 11, LightSecondary), 2);
        var card = Box(row, DarkPanel, 7, new(7, 4, 7, 4));
        card.Margin = new(0, 1, 0, 3);
        return card;
    }
}
