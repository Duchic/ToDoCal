using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using static ToDoCal.Ui;

using static ToDoCal.Localization;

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
    private readonly Action openAccounts;
    private readonly CalendarFeed feed;
    private readonly EntryActions entryActions;
    private readonly DockPanel dock = new();
    private readonly ContentControl heading = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl composer = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock quickStatus = Wrap("", 12, LightSecondary);
    private readonly Button addTask;
    private readonly Grid footerActions;
    private ScrollViewer? overview;
    private Button? cancelDraft;
    private TextBox? quickTitle;
    private DateTime focusDate = DateTime.Today;
    private DateTime hiddenAt;
    private DateTime? renderedDay;
    private System.Drawing.Point anchor;
    private bool shown;
    private bool quickOnly;

    public TrayWindow(AppState state, Action showMain, Action openAccounts)
    {
        this.state = state;
        this.openAccounts = openAccounts;
        entryActions = new(this, state, dark: true);
        feed = new(state, Render);
        Title = Translate("TrayTitle");
        Language = WindowLanguage;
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
        DockPanel.SetDock(heading, Dock.Top);
        dock.Children.Add(heading);
        var actions = Columns(Fill, GridLength.Auto);
        footerActions = actions;
        var open = Button(Translate("OpenToDoCalShortcut"), () => { Hide(); showMain(); }, DarkPanel, LightText, height: 32);
        open.HorizontalAlignment = HorizontalAlignment.Left;
        Put(actions, open, 0);
        addTask = Button(Translate("AddTask"), () => _ = OpenQuickAddAsync(), AccentFill, OnAccent,
            Translate("AddTodoistTask"), height: 32);
        Put(actions, addTask, 1);
        quickStatus.Margin = new(0, 0, 0, 7);
        quickStatus.Visibility = Visibility.Collapsed;
        var footer = Stack(composer, quickStatus, actions);
        footer.Margin = new(0, 10, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        Content = Box(dock, Dark, 13, new(16, 13, 16, 14), DarkLine);
        state.Changed += () => { if (shown) Render(); };
        state.LanguageChanged += () =>
        {
            Title = Translate("TrayTitle");
            Language = WindowLanguage;
            open.Content = Text(Translate("OpenToDoCalShortcut"), 13, LightText, true);
            AutomationProperties.SetName(open, Translate("OpenToDoCalShortcut"));
            addTask.Content = Text(Translate("AddTask"), 13, OnAccent, true);
            addTask.ToolTip = Translate("AddTodoistTask");
            AutomationProperties.SetName(addTask, Translate("AddTodoistTask"));
            feed.ClearError();
            CloseQuickAdd();
            SetQuickStatus(null);
        };
        state.AccountsChanged += async () =>
        {
            CloseQuickAdd();
            SetQuickStatus(null);
            await RefreshIfOpenAsync();
        };
        state.CalendarChanged += async () => await RefreshIfOpenAsync();
        state.EventSaved += feed.ApplyChange;
        Deactivated += (_, _) =>
        {
            if (!shown || entryActions.InDialog || entryActions.IsMenuOpen) return;
            hiddenAt = DateTime.UtcNow;
            Hide();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            shown = false;
            feed.Cancel();
            if (quickOnly) CloseQuickAdd();
        };
        SizeChanged += (_, _) => { if (shown && IsVisible) DesktopPlacement.AnchorPopup(this, anchor); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (composer.Content is null) Hide();
                else if (cancelDraft?.IsEnabled == true) CancelQuickAdd();
                e.Handled = true;
                return;
            }
            if (composer.Content is not null) return;
            if (e.Key == Key.Left) Navigate(focusDate.AddDays(-1));
            if (e.Key == Key.Right) Navigate(focusDate.AddDays(1));
        };
    }

    public void Toggle()
    {
        if (shown) { Hide(); return; }
        if ((DateTime.UtcNow - hiddenAt).TotalMilliseconds < 180) return;
        OpenPopup(quick: false);
    }

    public void ShowQuickEntry()
    {
        if (!shown) OpenPopup(quick: true);
        else
        {
            ConfigurePopup(quick: true);
            feed.Cancel();
            Activate();
        }
        if (quickTitle is not null) quickTitle.Focus();
        else _ = OpenQuickAddAsync();
    }

    private void ConfigurePopup(bool quick)
    {
        quickOnly = quick;
        Title = Translate(quick ? "QuickAddTask" : "TrayTitle");
        heading.Visibility = footerActions.Visibility = quick ? Visibility.Collapsed : Visibility.Visible;
        if (overview is not null) overview.Visibility = heading.Visibility;
    }

    private void OpenPopup(bool quick)
    {
        ConfigurePopup(quick);
        anchor = Forms.Cursor.Position;
        focusDate = DateTime.Today;
        MaxHeight = DesktopPlacement.PreparePopup(this, anchor);
        shown = true;
        if (!quick) _ = RefreshIfOpenAsync();
        Show();
        DesktopPlacement.AnchorPopup(this, anchor);
        Activate();
    }

    public Task RefreshIfOpenAsync() => !shown || quickOnly ? Task.CompletedTask : feed.LoadAsync(new(focusDate, 1));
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
        if (entryActions.IsMenuOpen || quickOnly) return;
        var day = focusDate;
        var items = Agenda.ForDay(state.CalendarItems(new(day, 1), feed.Events), day).ToList();
        var today = day == DateTime.Today;
        var top = Columns(Fill, GridLength.Auto);
        var caption = Stack(Text(Agenda.Capital(Agenda.Date(day, "dddd")), 11, LightSecondary, true),
            Text(Agenda.Date(day, Translate("DayMonthFormat")), 23, LightText, true));
        Put(top, caption, 0);
        var navigation = Row(
            Button("‹", () => Navigate(day.AddDays(-1)), DarkPanel, LightText, Translate("PreviousDay"), 29, new(7, 0, 7, 0), 16),
            Button(Translate("Today"), () => Navigate(DateTime.Today), DarkPanel, LightText, height: 29, padding: new(7, 0, 7, 0)),
            Button("›", () => Navigate(day.AddDays(1)), DarkPanel, LightText, Translate("NextDay"), 29, new(7, 0, 7, 0), 16));
        navigation.VerticalAlignment = VerticalAlignment.Center;
        Put(top, navigation, 1);

        var events = items.Where(x => !x.IsTask).ToArray();
        var tasks = items.Where(x => x.IsTask).ToList();
        if (today)
            tasks.AddRange(state.Tasks.Where(x => x.Start is { } start && start.Date < day && !x.IsOn(day) &&
                !tasks.Any(scheduled => scheduled.Id == x.Id))
                .OrderBy(x => x.Start));
        var body = Stack(Section(Translate("Calendar"), events.Length));
        if (events.Length == 0)
            body.Children.Add(Empty(feed.Loading ? Translate("LoadingEvents") :
                state.HasGoogle || state.Demo ? Translate("NoEvents") : Translate("ConnectGoogleFromMainWindow")));
        var now = DateTime.Now;
        var nowDisplayed = false;
        foreach (var item in events)
        {
            if (today && !nowDisplayed && !item.AllDay && item.Start > now)
            {
                body.Children.Add(NowLine(now));
                nowDisplayed = true;
            }
            body.Children.Add(EventRow(item, day, now));
        }
        if (today && events.Length > 0 && !nowDisplayed) body.Children.Add(NowLine(now));

        var separator = Rule(DarkLine);
        separator.Margin = new(0, 10, 0, 0);
        body.Children.Add(separator);
        body.Children.Add(Section(Translate("Tasks"), tasks.Count));
        foreach (var task in tasks) body.Children.Add(TaskRow(task, day));
        if (tasks.Count == 0)
            body.Children.Add(Empty(state.LoadingTasks ? Translate("LoadingTasks") :
                state.HasTodoist || state.Demo ? Translate("NoTasks") : Translate("ConnectTodoistFromMainWindow")));
        if (state.LastCompletedTask is { } last && state.CanReopen(last))
        {
            var undo = Button(Translate("UndoCompletion"), () => _ = state.ReopenAsync(last), DarkPanel, LightText,
                Translate("ReopenNamedTask", last.Title), height: 27, stroke: DarkLine);
            undo.HorizontalAlignment = HorizontalAlignment.Left;
            undo.Margin = new(0, 4, 0, 3);
            undo.IsEnabled = !state.IsPending(last);
            body.Children.Add(undo);
        }
        foreach (var error in new[] { state.ActionError, feed.Error, state.TodoistError }.OfType<string>())
            body.Children.Add(Empty(error, "#FFADBC"));
        var scroll = Scroll(body);
        var previousOffset = renderedDay == day ? overview?.VerticalOffset ?? 0 : 0;
        renderedDay = day;
        scroll.Loaded += (_, _) => scroll.ScrollToVerticalOffset(previousOffset);

        heading.Content = top;
        if (overview is not null) dock.Children.Remove(overview);
        overview = scroll;
        dock.Children.Add(scroll);
    }

    private async Task OpenQuickAddAsync()
    {
        if (composer.Content is not null || !addTask.IsEnabled) return;
        if (!state.Demo && !state.HasTodoist)
        {
            Hide();
            openAccounts();
            return;
        }

        var projects = state.Projects.Where(project => project.Writable).ToArray();
        if (projects.Length == 0)
        {
            addTask.IsEnabled = false;
            SetQuickStatus(Translate("LoadingTodoistProjects"));
            await state.ReloadTasksAsync();
            addTask.IsEnabled = true;
            if (!shown) return;
            projects = state.Projects.Where(project => project.Writable).ToArray();
            if (projects.Length == 0)
            {
                SetQuickStatus(state.TodoistError ?? Translate("NoTodoistProjects"), error: true);
                return;
            }
        }

        var id = Guid.NewGuid().ToString("N");
        var title = QuickInput(Translate("TaskName"));
        quickTitle = title;
        var due = QuickInput(Translate("OptionalDate"));
        due.ToolTip = Translate("OptionalDateHint");
        var project = new ComboBox
        {
            ItemsSource = projects, SelectedItem = projects.FirstOrDefault(x => x.Primary)
                ?? projects.FirstOrDefault(x => state.IsVisible(x, task: true)) ?? projects[0],
            FontSize = 13, MinHeight = 30, Background = Brush(Dark), Foreground = Brush(LightText),
            BorderBrush = Brush(DarkLine)
        };
        AutomationProperties.SetName(project, Translate("TodoistProject"));
        var fields = Columns(Fill, new GridLength(8), new GridLength(133));
        fields.Margin = new(0, 8, 0, 0);
        Put(fields, Stack(QuickLabel(Translate("TodoistProject")), project), 0);
        Put(fields, Stack(QuickLabel(Translate("OptionalDateLabel")), due), 2);
        var section = new TaskSectionPicker(state, project, dark: true);
        var save = Button(Translate("AddTaskButton"), () => _ = SaveAsync(), AccentFill, OnAccent, height: 30);
        save.IsDefault = true;
        var cancel = Button(Translate("Cancel"), CancelQuickAdd, Dark, LightText, height: 30);
        cancelDraft = cancel;
        cancel.Margin = new(5, 0, 0, 0);
        var useDay = Button(Translate("SelectedDay"), () => due.Text = Agenda.Date(focusDate, Translate("NumericDateFormat")), Dark, LightText,
            Translate("UseSelectedDayAsDate"), height: 30);
        var buttons = Columns(Fill, GridLength.Auto);
        buttons.Margin = new(0, 9, 0, 0);
        Put(buttons, Row(save, cancel), 0);
        Put(buttons, useDay, 1);
        var form = Box(Stack(QuickLabel(Translate("TaskName")), title, fields, section, buttons), DarkPanel, 8, new(9), DarkLine);
        form.Margin = new(0, 0, 0, 8);
        form.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml")
        });
        title.Loaded += (_, _) => { if (IsActive) title.Focus(); };
        title.TextChanged += (_, _) => SetQuickStatus(null);
        due.TextChanged += (_, _) => SetQuickStatus(null);
        project.SelectionChanged += (_, _) => SetQuickStatus(null);
        SetQuickStatus(null);
        addTask.Visibility = Visibility.Collapsed;
        composer.Content = form;

        async Task SaveAsync()
        {
            if (composer.Content is not Border currentForm || !currentForm.IsEnabled) return;
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                SetQuickStatus(Translate("EnterTaskName"), error: true);
                title.Focus();
                return;
            }
            if (project.SelectedItem is not AgendaGroup target) return;

            DateTime? start = null;
            if (!string.IsNullOrWhiteSpace(due.Text))
            {
                if (!DateOnly.TryParseExact(due.Text, [Translate("FlexibleNumericDateFormat"), "yyyy-MM-dd"], Localization.Culture,
                    DateTimeStyles.AllowWhiteSpaces, out var date))
                {
                    SetQuickStatus(Translate("EnterOptionalDate"), error: true);
                    due.Focus();
                    return;
                }
                start = date.ToDateTime(TimeOnly.MinValue);
            }

            currentForm.IsEnabled = false;
            SetQuickStatus(Translate("SavingTask"));
            var problem = await state.SaveAsync(new(id, title.Text.Trim(), target.Name, start, null,
                AllDay: start is not null, Priority: 1, GroupId: target.Id, SectionId: section.SelectedSectionId), null);
            if (composer.Content != currentForm) return;
            if (problem is not null)
            {
                currentForm.IsEnabled = true;
                SetQuickStatus(problem, error: true);
                return;
            }
            CloseQuickAdd();
            if (quickOnly) { Hide(); return; }
            SetQuickStatus(start is { } day ? Translate("TaskAddedWithDate", Agenda.Date(day, Translate("NumericDateFormat"))) : Translate("TaskAddedWithoutDate"));
        }
    }

    private static TextBlock QuickLabel(string label)
    {
        var text = Text(label, 12, LightSecondary, true);
        text.Margin = new(0, 0, 0, 3);
        return text;
    }

    private static TextBox QuickInput(string label)
    {
        var input = new TextBox
        {
            FontSize = 13, MinHeight = 30, Padding = new(6, 4, 6, 4), Background = Brush(Dark),
            Foreground = Brush(LightText), CaretBrush = Brush(LightText), BorderBrush = Brush(DarkLine)
        };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private void CloseQuickAdd()
    {
        cancelDraft = null;
        quickTitle = null;
        composer.Content = null;
        addTask.Visibility = Visibility.Visible;
        SetQuickStatus(null);
    }

    private void CancelQuickAdd()
    {
        if (quickOnly) Hide();
        else CloseQuickAdd();
    }

    private void SetQuickStatus(string? message, bool error = false)
    {
        quickStatus.Text = message ?? "";
        quickStatus.Foreground = Brush(error ? "#FFADBC" : LightSecondary);
        quickStatus.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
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

    private FrameworkElement EventRow(Entry item, DateTime day, DateTime now)
    {
        var past = item.IsPastEvent(now);
        var foreground = past ? LightSecondary : LightText;
        var row = Columns(new GridLength(65), GridLength.Auto, Fill);
        row.Margin = new(0, 2, 0, 0);
        var time = item.AllDay ? Translate("AllDay") : Agenda.Time(item, day).Split('–')[0];
        Put(row, Text(time, 11, LightSecondary), 0);
        var mark = Box(background: EventColor(item), radius: 2);
        mark.Width = 4;
        mark.Margin = new(0, 4, 7, 4);
        Put(row, mark, 1);
        var title = Text(item.Title, 13, foreground, true);
        var subtitle = Text(item.AllDay ? item.Source : $"{Agenda.Time(item, day)} · {item.Source}", 10, LightSecondary);
        var info = Stack(title, subtitle);
        info.Margin = new(0, 2, 0, 3);
        info.ToolTip = ItemDetails(item, day);
        if (item.Url is { Length: > 0 } url)
        {
            var link = Button(item.Title, () => OpenLink(this, url), Dark, foreground, ItemDetails(item, day), 36, new(0));
            link.Content = info;
            link.HorizontalContentAlignment = HorizontalAlignment.Left;
            Put(row, link, 2);
        }
        else Put(row, info, 2);
        row.Background = System.Windows.Media.Brushes.Transparent;
        entryActions.Attach(row, item);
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
            Put(row, Text(Translate("OverdueSince", Agenda.Date(start, Translate("ShortDateFormat"))), 10, "#FFADBC", true), 2);
        else if (!item.AllDay)
            Put(row, Text(Agenda.Time(item, day), 11, LightSecondary), 2);
        var projectColor = state.TaskProjectColor(item.GroupId);
        var card = Box(row, TaskFill(projectColor, item.Completed, dark: true), 7, new(7, 4, 7, 4));
        card.Margin = new(0, 1, 0, 3);
        entryActions.Attach(card, item);
        return card;
    }
}
