using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static ToDoCal.Ui;

using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed class MainWindow : Window
{
    private const double BaseHourHeight = 54;
    private readonly AppState state;
    private readonly CalendarFeed feed;
    private readonly EntryActions entryActions;
    private readonly ContentControl frame = new();
    private readonly DispatcherTimer monthDayNavigation = new(DispatcherPriority.Input);
    private DateTime focusDate = DateTime.Today;
    private AgendaView view = AgendaView.ThreeDays;
    private DayRange renderedRange;
    private ScrollViewer? timeScroll;
    private ScrollViewer? agendaScroll;
    private ScrollViewer? monthScroll;
    private ScrollViewer? sourcesScroll;
    private ScrollViewer? planningScroll;
    private Border? planningHost;
    private double sourcesOffset;
    private double planningOffset;
    private double planningWidth;
    private double? drawerAnimationStart;
    private DateTime lastDragScroll;
    private FrameworkElement? dropPreviewTarget;
    private Action? clearDropPreview;
    private Thumb? activeResizeGrip;
    private Action? cancelTimeSelection;
    private bool creatingFromCalendar;
    private bool dragging;
    private bool renderAfterDrag;
    private double desiredOffset;
    private double agendaOffset;
    private double monthOffset;
    private Border? clockLine;
    private DateTime? nextEventEnd;
    private SettingsWindow? settings;
    private bool fullscreen;
    private WindowState lastWindowedState = WindowState.Normal;
    private WindowState previousWindowState;
    private Rect previousBounds;
    private bool calendarsExpanded;
    private bool projectsExpanded;
    private bool planningOpen;
    private bool selectingTasks;
    private bool movingTasks;
    private readonly HashSet<string> selectedTasks = [];
    private readonly HashSet<(string Id, Guid? Block)> timelineSelection = [];
    private readonly Dictionary<DateTime, Canvas> timelineFields = [];
    private readonly List<(Canvas Field, Border Card)> groupPreviews = [];
    private DateTime? groupPreviewStart;
    private Entry[] timelineEntries = [];
    private string? timelineMoveStatus;
    private bool timelineMoveError;
    private string? batchStatus;
    private bool batchError;
    private string? zoomError;
    private PlanningTab planningTab;
    private enum PlanningTab { Undated, Untimed, Overdue }
    private enum MonthClickTarget { Outside, Background, Date, Item }
    private sealed record DraggedEntry(Entry Item, DateTime Day, Entry[]? Group = null);
    private delegate void DrawTimelinePreview(Entry draft, DateTime slot, Border? resizingCard = null);
    public event Action? RefreshRequested;
    public event Action? TrayRequested;

    private DayRange CurrentRange => Agenda.Range(focusDate, view, state.Preferences.HideWeekends);
    private double HourHeight => BaseHourHeight * state.Preferences.TimelineZoom / 100;
    private double WorkStartOffset => state.Preferences.WorkStartMinutes * HourHeight / 60;
    private double TimelineFontScale => state.Preferences.TimelineFontPercent / 100.0;
    private double MonthFontScale => state.Preferences.MonthFontPercent / 100.0;
    private double TimelineFont(double size) => size * TimelineFontScale;
    private bool IsTimeline => view is not (AgendaView.Month or AgendaView.List);

    public MainWindow(AppState state)
    {
        this.state = state;
        entryActions = new(this, state);
        desiredOffset = WorkStartOffset;
        if (state.Preferences.Layout is { } layout)
        {
            view = layout.View;
            focusDate = layout.FocusedDate ?? DateTime.Today;
            calendarsExpanded = layout.CalendarsExpanded;
            projectsExpanded = layout.ProjectsExpanded;
            planningOpen = layout.PlanningOpen;
            planningTab = (PlanningTab)layout.PlanningTab;
            planningWidth = layout.PlanningWidth;
            desiredOffset = layout.TimelineOffset ?? desiredOffset;
        }
        feed = new(state, Render);
        Title = "ToDoCal";
        Width = 1280;
        Height = 840;
        MinWidth = 850;
        MinHeight = 550;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (state.Preferences.WindowSize is { } size && size.IsValid())
        {
            var workArea = SystemParameters.WorkArea;
            Width = Math.Clamp(size.Width, MinWidth, Math.Max(MinWidth, workArea.Width));
            Height = Math.Clamp(size.Height, MinHeight, Math.Max(MinHeight, workArea.Height));
            WindowState = lastWindowedState = size.Maximized ? WindowState.Maximized : WindowState.Normal;
        }
        StateChanged += (_, _) =>
        {
            if (!fullscreen && WindowState != WindowState.Minimized) lastWindowedState = WindowState;
        };
        Closing += (_, _) => SaveWindowSize();
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        UseLayoutRounding = true;
        Content = frame;
        frame.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        frame.VerticalContentAlignment = VerticalAlignment.Stretch;
        monthDayNavigation.Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
        monthDayNavigation.Tick += (_, _) =>
        {
            monthDayNavigation.Stop();
            if (view == AgendaView.Month && monthDayNavigation.Tag is DateTime day) Navigate(day, AgendaView.Day);
        };
        state.Changed += () => { if (IsVisible) Render(); };
        state.LanguageChanged += () =>
        {
            Language = WindowLanguage;
            feed.ClearError();
            zoomError = batchStatus = null;
        };
        state.AccountsChanged += async () => await RefreshAsync();
        state.CompletedVisibilityChanged += async () => await state.LoadCompletedAsync(CurrentRange);
        state.CalendarChanged += async () => await feed.LoadAsync(CurrentRange);
        state.WorkHoursChanged += () =>
        {
            desiredOffset = WorkStartOffset;
            if (CurrentRange != renderedRange) _ = RefreshAsync();
            else Render();
        };
        state.EventSaved += feed.ApplyChange;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && cancelTimeSelection is { } cancelSelection)
            {
                cancelSelection();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && activeResizeGrip is { } grip)
            {
                grip.CancelDrag();
                e.Handled = true;
                return;
            }
            if (dragging) return;
            if (e.Key == Key.Escape && timelineSelection.Count > 0)
            {
                timelineSelection.Clear();
                Render();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                OpenSearch();
                return;
            }
            if (e.Key == Key.Escape && planningOpen)
            {
                TogglePlanning();
                e.Handled = true;
                return;
            }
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
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Render();
            else monthDayNavigation.Stop();
        };
        Render();
    }

    public Task RefreshAsync()
    {
        var range = CurrentRange;
        return Task.WhenAll(feed.LoadAsync(range), state.LoadCompletedAsync(range));
    }

    public void OnMidnight(DateTime previous)
    {
        if (focusDate == previous) Navigate(DateTime.Today);
        else Render();
    }

    public void UpdateClock()
    {
        var now = DateTime.Now;
        if (clockLine is not null) System.Windows.Controls.Canvas.SetTop(clockLine, now.TimeOfDay.TotalHours * HourHeight);
        if (IsVisible && !entryActions.IsMenuOpen && nextEventEnd <= now) Render();
    }

    public void SaveWindowSize()
    {
        var bounds = fullscreen ? previousBounds : RestoreBounds;
        if (bounds.IsEmpty) return;
        state.SaveWindowSize(new(bounds.Width, bounds.Height, lastWindowedState == WindowState.Maximized),
            new(view, calendarsExpanded, projectsExpanded, planningOpen, (int)planningTab, planningWidth,
                desiredOffset, focusDate == DateTime.Today ? null : focusDate));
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

    private void OpenSearch()
    {
        var dialog = new SearchWindow(this, state, focusDate, feed.Events);
        if (dialog.ShowDialog() != true || dialog.Result is not { } item) return;
        if (dialog.GoToDay && item.Start is { } start)
            Navigate(start, AgendaView.Day, item.AllDay ? null : start.TimeOfDay);
        else
            OpenItem(item, item.Start?.Date ?? focusDate, this);
    }

    private void Navigate(DateTime date, AgendaView? mode = null, TimeSpan? at = null)
    {
        monthDayNavigation.Stop();
        if (date.Date != focusDate || mode is { } changed && changed != view)
        {
            timelineSelection.Clear();
            timelineMoveStatus = null;
            timelineMoveError = false;
        }
        if (date.Date != focusDate || mode is { } next && next != view) agendaOffset = monthOffset = 0;
        focusDate = date.Date;
        view = mode ?? view;
        desiredOffset = at is { } time ? Math.Max(0, time.TotalHours - 0.5) * HourHeight : WorkStartOffset;
        _ = RefreshAsync();
    }

    private void ChangeZoom(int step)
    {
        if (dragging || !IsTimeline) return;
        var zoom = state.Preferences.TimelineZoom;
        var levels = UserSettings.TimelineZoomLevels;
        var current = levels.TakeWhile(level => level < zoom).Count();
        var next = step == 0 ? UserSettings.DefaultZoom : levels[Math.Clamp(current + step, 0, levels.Count - 1)];
        if (next == zoom) return;
        var topHour = (timeScroll is { IsLoaded: true } scroll ? scroll.VerticalOffset : desiredOffset) / HourHeight;
        zoomError = state.SetTimelineZoom(next);
        if (zoomError is null) desiredOffset = topHour * HourHeight;
        Render();
    }

    private void Step(int direction)
    {
        Navigate(view switch
        {
            AgendaView.Month => focusDate.AddMonths(direction),
            AgendaView.Week => focusDate.AddDays(direction * 7),
            AgendaView.ThreeDays => focusDate.AddDays(direction * 3),
            AgendaView.List => focusDate.AddDays(direction * CurrentRange.Length),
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
        if (dragging)
        {
            renderAfterDrag = true;
            return;
        }
        clockLine = null;
        timelineFields.Clear();
        var range = CurrentRange;
        renderedRange = range;
        var openItems = state.GetEntries(range, feed.Events).ToArray();
        var completed = state.CompletedTasks(range).ToArray();
        var items = DisplayItems(range, completed);
        timelineEntries = items.Where(item => !item.AllDay && item.Start is not null && state.CanEdit(item)).ToArray();
        if (!feed.Loading && !state.LoadingTasks)
            timelineSelection.IntersectWith(timelineEntries.Select(SelectionKey));
        var now = DateTime.Now;
        nextEventEnd = items.Select(item => item.CalendarEventEnd).Where(end => end > now).Min();
        var deadlines = DeadlinesIn(range, completed);
        var planning = PlanningTasks(openItems);
        var shell = Columns(new GridLength(204), Fill);
        Put(shell, Sidebar(), 0);

        var workspace = new DockPanel();
        var header = Header(range);
        DockPanel.SetDock(header, Dock.Top);
        workspace.Children.Add(header);
        var footer = Footer(items, planning.Where(group => group.Key.HasValue).Sum(group => group.Count()));
        DockPanel.SetDock(footer, Dock.Bottom);
        workspace.Children.Add(footer);
        timeScroll = null;
        agendaScroll = null;
        monthScroll = null;
        var content = view switch
        {
            AgendaView.Month => Month(range, items, deadlines),
            AgendaView.List => AgendaList(range, items, deadlines),
            _ => Timeline(range, items, deadlines, desiredOffset)
        };
        var card = Box(content, radius: 11, stroke: Line);
        card.ClipToBounds = true;
        var agendaBody = Columns(Fill, GridLength.Auto);
        agendaBody.Margin = new(20, 0, 20, 0);
        AddPlanningDrawer(agendaBody, planning);
        Put(agendaBody, card, 0);
        workspace.Children.Add(agendaBody);
        Put(shell, workspace, 1);
        frame.Content = shell;
    }

    private Entry[] DisplayItems(DayRange range, IEnumerable<Entry> completed) => state.CalendarItems(range, feed.Events)
        .Concat(completed.SelectMany(item => state.ScheduledCards(item, range))).ToArray();

    private ILookup<DateTime, Entry> DeadlinesIn(DayRange range, IEnumerable<Entry> completed) => state.Tasks.Concat(completed)
        .Where(task => task.Deadline is { } date && date.Date >= range.Start && date.Date < range.End)
        .OrderByDescending(task => task.Priority).ThenBy(task => task.Title, StringComparer.CurrentCultureIgnoreCase)
        .ToLookup(task => task.Deadline!.Value.Date);

    private FrameworkElement Sidebar()
    {
        var panel = new DockPanel();
        var top = Stack();
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        var logo = Box(Text("✓", 19, OnAccent, true), AccentFill, 9, new(9, 1, 9, 2));
        var brand = Text("ToDoCal", 22, Ink, true);
        brand.Margin = new(9, 0, 0, 0);
        var gear = Button(Translate("Settings"), () => OpenSettings(SettingsPage.Appearance), SidebarFill, Muted,
            Translate("Settings"), 31, new Thickness(0), stroke: Line);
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

        var search = Button(Translate("Search"), OpenSearch, Surface, Ink, Translate("SearchShortcut"), stroke: Line);
        search.Margin = new(0, 12, 0, 0);
        search.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var searchLabel = Columns(Fill, GridLength.Auto);
        Put(searchLabel, Text(Translate("Search"), 13, Ink, true), 0);
        Put(searchLabel, Text("Ctrl+K", 11, Muted), 1);
        search.Content = searchLabel;
        top.Children.Add(search);

        var monthly = Columns(Fill, GridLength.Auto, GridLength.Auto);
        monthly.Margin = new(0, 16, 0, 8);
        Put(monthly, Text(Agenda.Capital(Agenda.Date(focusDate, "MMMM yyyy")), 13, Ink, true), 0);
        Put(monthly, Button("‹", () => Navigate(focusDate.AddMonths(-1)), SidebarFill, hint: Translate("PreviousMonth"),
            height: 24, padding: new(6, 0, 6, 0), size: 16), 1);
        Put(monthly, Button("›", () => Navigate(focusDate.AddMonths(1)), SidebarFill, hint: Translate("NextMonth"),
            height: 24, padding: new(6, 0, 6, 0), size: 16), 2);
        top.Children.Add(monthly);

        var mini = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7 };
        foreach (var label in new[] { Translate("MondayShort"), Translate("TuesdayShort"), Translate("WednesdayShort"), Translate("ThursdayShort"), Translate("FridayShort"), Translate("SaturdayShort"), Translate("SundayShort") })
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
                Agenda.Date(day, Translate("FullWeekdayDateFormat")), 25, new(0), 11));
        }
        top.Children.Add(mini);

        var rule = Rule();
        rule.Margin = new(0, 22, 0, 16);
        top.Children.Add(rule);
        var bottom = Stack();
        DockPanel.SetDock(bottom, Dock.Bottom);
        panel.Children.Add(bottom);
        if (state.Demo)
        {
            var demo = Box(Text(Translate("SampleData"), 12, Accent, true), Soft, 6, new(10, 7, 10, 7));
            demo.Margin = new(0, 0, 0, 7);
            bottom.Children.Add(demo);
        }
        var overview = Button(Translate("DailyOverview"), () => TrayRequested?.Invoke(), Surface, stroke: Line);
        overview.HorizontalContentAlignment = HorizontalAlignment.Left;
        overview.Margin = new(0, 0, 0, 5);
        bottom.Children.Add(overview);
        var accounts = Button(Translate("Accounts"), () => OpenSettings(SettingsPage.Accounts), Surface, stroke: Line);
        accounts.HorizontalContentAlignment = HorizontalAlignment.Left;
        bottom.Children.Add(accounts);
        var sources = Stack(
            SavedViewPanel.Create(this, state),
            Source(Translate("GoogleCalendar"), Accent, state.Calendars, calendarsExpanded, false),
            Source("Todoist", "#BB4D62", state.Projects, projectsExpanded, true));
        sources.Margin = new(0, 0, 0, 8);
        var viewer = Scroll(sources);
        sourcesScroll = viewer;
        viewer.Loaded += (_, _) => viewer.ScrollToVerticalOffset(sourcesOffset);
        viewer.ScrollChanged += (_, e) =>
        {
            if (sourcesScroll == viewer && e.VerticalChange != 0) sourcesOffset = e.VerticalOffset;
        };
        panel.Children.Add(viewer);
        return Box(panel, SidebarFill, padding: new(17, 24, 17, 18));
    }

    private UIElement Source(string label, string color, IReadOnlyList<AgendaGroup> groups, bool expanded, bool tasks)
    {
        var mark = Box(background: color, radius: 4);
        mark.Width = mark.Height = 8;
        mark.Margin = new(0, 0, 7, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        var button = Button(label, () =>
        {
            if (tasks) projectsExpanded = !projectsExpanded;
            else calendarsExpanded = !calendarsExpanded;
            Render();
        }, SidebarFill, Ink, expanded ? Translate("CollapseSource", label) : Translate("ExpandSource", label), padding: new(5, 0, 5, 0));
        var header = Columns(GridLength.Auto, Fill, GridLength.Auto);
        Put(header, mark, 0);
        Put(header, Text(label, 12, Ink, true), 1);
        Put(header, Text(expanded ? "⌄" : "›", 15, Muted), 2);
        button.Content = header;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, expanded ? Translate("Expanded") : Translate("Collapsed"));
        var section = Stack(button);
        if (!expanded) return section;
        if (!(state.Demo || (tasks ? state.HasTodoist : state.HasGoogle)))
        {
            section.Children.Add(Button(Translate("ConnectAccount"), () => OpenSettings(SettingsPage.Accounts), SidebarFill, Accent));
            return section;
        }
        if (groups.Count == 0)
        {
            var empty = Wrap(tasks ? Translate("NoProjectsLoaded") : Translate("NoCalendarsLoaded"), 11, Muted);
            empty.Margin = new(12, 3, 0, 3);
            section.Children.Add(empty);
        }
        foreach (var group in groups.OrderByDescending(g => g.Primary).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var check = new CheckBox
            {
                Content = Text(group.Name, 12, Muted), IsChecked = state.IsVisible(group, tasks),
                Margin = new(12, 3, 4, 3), Padding = new(4, 0, 0, 0), ToolTip = group.Name
            };
            System.Windows.Automation.AutomationProperties.SetName(check, group.Name);
            check.Checked += (_, _) => state.SetGroupVisibility(group, tasks, true);
            check.Unchecked += (_, _) => state.SetGroupVisibility(group, tasks, false);
            section.Children.Add(check);
        }
        return section;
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
            AgendaView.Day => Agenda.Date(focusDate, Translate("WeekdayDateFormat")),
            _ when range.Start.Month == range.End.AddDays(-1).Month =>
                $"{Agenda.Date(range.Start, Translate("DayNumberFormat"))}–{Agenda.Date(range.End.AddDays(-1), Translate("DayMonthFormat"))}",
            _ => $"{Agenda.Date(range.Start, Translate("DayMonthFormat"))} – {Agenda.Date(range.End.AddDays(-1), Translate("DayMonthFormat"))}"
        };
        var heading = Text(Agenda.Capital(title), 29, Ink, true);
        var top = Stack();
        if (view != AgendaView.Month) top.Children.Add(Text(focusDate.Year.ToString(), 12, Muted, true));
        top.Children.Add(heading);
        Put(panel, top, 0);
        var controls = Row(
            Button(Translate("AddEvent"), () => _ = EditAsync(false, this), AccentFill, OnAccent),
            Button(Translate("AddTask"), () => _ = EditAsync(true, this), Surface, stroke: Line),
            Button("↻", () => RefreshRequested?.Invoke(), Surface, hint: Translate("RefreshShortcut"), size: 16, stroke: Line),
            Button(fullscreen ? Translate("ExitFullScreen") : Translate("FullScreen"), ToggleFullscreen,
                Surface, hint: Translate("ToggleFullScreenShortcut"), stroke: Line));
        controls.VerticalAlignment = VerticalAlignment.Top;
        foreach (var control in controls.Children.OfType<FrameworkElement>().Skip(1))
            control.Margin = new(6, 0, 0, 0);
        Put(panel, controls, 1);

        var navigation = Row(
            Button("‹", () => Step(-1), Surface, hint: Translate("PreviousPeriod"), size: 17, stroke: Line),
            Button(Translate("Today"), () => Navigate(DateTime.Today), Surface, stroke: Line),
            Button("›", () => Step(1), Surface, hint: Translate("NextPeriod"), size: 17, stroke: Line));
        navigation.Margin = new(0, 12, 0, 0);
        Put(panel, navigation, 0, 1);
        var switcher = Row();
        foreach (var (mode, label) in new[]
        {
            (AgendaView.Day, Translate("DayView")), (AgendaView.ThreeDays, Translate("ThreeDayView")), (AgendaView.Week, Translate("WeekView")),
            (AgendaView.Month, Translate("MonthView")), (AgendaView.List, Translate("AgendaView"))
        })
            switcher.Children.Add(Button(label, () => Navigate(focusDate, mode),
                mode == view ? AccentFill : Surface, mode == view ? OnAccent : Muted, height: 29));
        var segment = Box(switcher, Surface, 8, new(3), Line);
        segment.VerticalAlignment = VerticalAlignment.Bottom;
        segment.HorizontalAlignment = HorizontalAlignment.Right;
        var viewControls = Row();
        viewControls.HorizontalAlignment = HorizontalAlignment.Right;
        viewControls.VerticalAlignment = VerticalAlignment.Bottom;
        if (IsTimeline)
        {
            var zoom = state.Preferences.TimelineZoom;
            var levels = UserSettings.TimelineZoomLevels;
            var smaller = Button("−", () => ChangeZoom(-1), Surface, hint: Translate("ZoomOut"), height: 29, padding: new(7, 0, 7, 0));
            var reset = Button($"{zoom} %", () => ChangeZoom(0), Surface, hint: Translate("ResetZoom"), height: 29, padding: new(5, 0, 5, 0));
            var larger = Button("+", () => ChangeZoom(1), Surface, hint: Translate("ZoomIn"), height: 29, padding: new(7, 0, 7, 0));
            smaller.IsEnabled = zoom > levels[0];
            larger.IsEnabled = zoom < levels[^1];
            var zoomControl = Box(Row(smaller, reset, larger), Surface, 8, new(3), Line);
            zoomControl.Margin = new(0, 0, 7, 0);
            viewControls.Children.Add(zoomControl);
        }
        viewControls.Children.Add(segment);
        Put(panel, viewControls, 1, 1);
        return panel;
    }

    private ILookup<PlanningTab?, Entry> PlanningTasks(Entry[] items)
    {
        var today = DateTime.Today;
        var tasks = state.Tasks;
        if (state.Demo)
        {
            var recent = state.GetEntries(new(today.AddDays(-7), 7), []);
            tasks = tasks.Concat(items).Concat(recent).Where(x => x.IsTask).DistinctBy(x => x.Id);
        }
        return tasks.ToLookup<Entry, PlanningTab?>(task => task.Start switch
        {
            { } start when start.Date < today => PlanningTab.Overdue,
            _ when state.WorkBlocksFor(task).Count > 0 => null,
            null => PlanningTab.Undated,
            _ when task.AllDay => PlanningTab.Untimed,
            _ => null
        });
    }

    private FrameworkElement Footer(Entry[] items, int planningCount)
    {
        var errors = new[] { state.ActionError, feed.Error, state.TodoistError, state.StorageError, zoomError }
            .OfType<string>().ToArray();
        var count = Translate("AgendaCounts", items.Count(x => !x.IsTask), items.Where(x => x.IsTask && !x.Completed).DistinctBy(x => x.Id).Count());
        var completed = items.Where(x => x.Completed).DistinctBy(x => x.Id).Count();
        if (completed > 0) count += Translate("CompletedCountSuffix", completed);
        var grid = Columns(Fill, GridLength.Auto, GridLength.Auto, GridLength.Auto);
        grid.Margin = new(21, 5, 21, 7);
        var status = errors.Length > 0 ? string.Join("  •  ", errors)
            : feed.Loading || state.LoadingTasks ? Translate("LoadingAgenda") : count;
        if (timelineMoveStatus is { } feedback) status += "  ·  " + feedback;
        if (timelineSelection.Count > 0) status += "  ·  " + Translate("TimelineSelectionCount", timelineSelection.Count);
        var label = Wrap(status, 12, errors.Length > 0 || timelineMoveError ? Danger : Muted);
        label.MinHeight = 27;
        Put(grid, label, 0);
        if (state.LastCompletedTask is { } last && state.CanReopen(last) &&
            !items.Any(item => item.Completed && CompletionHistory.Key(item) == CompletionHistory.Key(last)))
        {
            var undo = Button(Translate("UndoCompletion"), () => _ = state.ReopenAsync(last), Surface, Accent,
                Translate("ReopenNamedTask", last.Title), height: 28, stroke: Line);
            undo.Margin = new(8, 0, 0, 0);
            undo.IsEnabled = !state.IsPending(last);
            Put(grid, undo, 1);
        }
        if (state.HasTodoist || state.Demo || planningOpen)
        {
            var drawerButton = Button(Translate("TaskPlanningCount", planningCount), TogglePlanning,
                planningOpen ? Soft : Backdrop, planningOpen ? Accent : Muted, Translate("TaskPlanningPanel"), height: 28);
            AutomationProperties.SetItemStatus(drawerButton, planningOpen ? Translate("PanelOpen") : Translate("PanelClosed"));
            Put(grid, drawerButton, 2);
        }
        var statistics = Button(Translate("TodoistStatistics"), () =>
            new ProjectHoursWindow(this, state, focusDate, view).ShowDialog(), Surface, Accent, height: 28, stroke: Line);
        statistics.Margin = new(7, 0, 0, 0);
        Put(grid, statistics, 3);
        return grid;
    }

    private void TogglePlanning()
    {
        drawerAnimationStart = planningHost?.ActualWidth ?? 0;
        planningOpen = !planningOpen;
        if (!planningOpen && !movingTasks) ResetTaskSelection();
        Render();
    }

    private void ResetTaskSelection()
    {
        selectingTasks = false;
        selectedTasks.Clear();
        batchStatus = null;
    }

    private async Task MoveSelectedTasksAsync(Entry[] selected, Func<Entry, Entry> change, bool moveProject)
    {
        if (movingTasks || selected.Length == 0) return;
        movingTasks = true;
        batchStatus = Translate("MovingSelectedTasks");
        batchError = false;
        Render();
        try
        {
            var result = await state.MoveTasksAsync(selected, change, moveProject);
            selectedTasks.ExceptWith(result.Moved);
            batchStatus = result.Error is null ? Translate("BatchMoveComplete", result.Moved.Count)
                : Translate("BatchMovePartial", result.Moved.Count, selected.Length, result.Error);
            batchError = result.Error is not null;
        }
        finally
        {
            movingTasks = false;
            Render();
        }
    }

    private void AddPlanningDrawer(Grid agendaBody, ILookup<PlanningTab?, Entry> tasks)
    {
        var animationStart = drawerAnimationStart;
        drawerAnimationStart = null;
        if (!planningOpen && animationStart is null)
        {
            planningHost = null;
            planningScroll = null;
            return;
        }
        planningHost = null;
        planningScroll = null;
        if (!planningOpen && animationStart is not > 0) return;

        var heading = Columns(Fill, GridLength.Auto);
        Put(heading, Text(Translate("TaskPlanning"), 16, Ink, true), 0);
        Put(heading, Button("×", TogglePlanning, Backdrop, Muted, Translate("CloseTaskPlanning"),
            27, new Thickness(7, 0, 7, 0), 16), 1);
        var hint = Wrap(selectingTasks ? Translate("SelectTasksForBatchMove")
            : !IsTimeline ? Translate("DragTaskToCalendarDay")
            : Translate("DragTaskToTime"), 12, Muted);
        hint.Margin = new(0, 5, 0, 8);
        var tabs = new WrapPanel { Margin = new(0, 0, 0, 5) };
        foreach (var (tab, label) in new[]
        {
            (PlanningTab.Undated, Translate("NoDate")), (PlanningTab.Untimed, Translate("NoTime")), (PlanningTab.Overdue, Translate("Overdue"))
        })
        {
            var selected = tab == planningTab;
            var button = Button($"{label} {tasks[tab].Count()}", () =>
            {
                if (planningTab == tab) return;
                planningTab = tab;
                planningOffset = 0;
                selectedTasks.Clear();
                batchStatus = null;
                Render();
            }, selected ? Soft : Backdrop, selected ? Accent : Muted, label, 25, new(5, 0, 5, 0), 11);
            button.IsEnabled = !movingTasks;
            button.Margin = new(0, 0, 3, 3);
            AutomationProperties.SetItemStatus(button, selected ? Translate("Selected") : "");
            tabs.Children.Add(button);
        }
        var entries = Agenda.OrderPlanningTasks(tasks[planningTab], state.Preferences.TaskOrder).ToArray();
        if (!movingTasks) selectedTasks.IntersectWith(entries.Select(item => item.Id));
        var select = Button(selectingTasks ? Translate("ClearSelection") : Translate("SelectMultiple"), () =>
        {
            if (selectingTasks) ResetTaskSelection();
            else selectingTasks = true;
            Render();
        }, Backdrop, Ink, height: 26, padding: new(6, 0, 6, 0), size: 11);
        select.IsEnabled = !movingTasks && (selectingTasks || entries.Length > 0);
        var selectionBar = new WrapPanel { Margin = new(0, 0, 0, 6) };
        selectionBar.Children.Add(select);
        Button? actionsButton = null;
        var actionsCaption = Text("", 11, OnAccent, true);
        if (selectingTasks)
        {
            actionsButton = Button(Translate("Move"), () =>
            {
                var chosen = entries.Where(item => selectedTasks.Contains(item.Id) && state.CanEdit(item) && !state.IsPending(item)).ToArray();
                if (chosen.Length == 0) return;
                entryActions.OpenBatchMenu(actionsButton!, chosen,
                    day => _ = MoveSelectedTasksAsync(chosen, item => entryActions.ScheduleFor(item, day), moveProject: false),
                    (project, section) => _ = MoveSelectedTasksAsync(chosen,
                        item => EntryActions.DestinationFor(item, project, section), moveProject: true));
            }, AccentFill, OnAccent, Translate("MoveSelectedTasks"), 26, new(6, 0, 6, 0), 11);
            actionsButton.Content = actionsCaption;
            actionsButton.Margin = new(3, 0, 0, 0);
            selectionBar.Children.Add(actionsButton);
            UpdateActions();
        }
        var header = Stack(heading, hint, tabs, PlanningOrderControls(), selectionBar);
        if (batchStatus is { } status)
        {
            var feedback = Wrap(status, 12, batchError ? Danger : Muted);
            feedback.Margin = new(0, 0, 0, 6);
            header.Children.Add(feedback);
        }
        header.Children.Add(Rule());
        header.Margin = new(3, 0, 3, 5);
        var content = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        var panel = Stack();
        if (state.Preferences.GroupTasksByProject)
        {
            foreach (var group in entries.GroupBy(task => (task.GroupId, task.Source))
                .OrderBy(group => group.Key.Source, StringComparer.Create(Localization.Culture, true)))
            {
                var name = Text(group.Key.Source, 11, Muted, true);
                name.Margin = new(4, 7, 0, 3);
                panel.Children.Add(name);
                foreach (var task in group) AddTask(task);
            }
        }
        else foreach (var task in entries) AddTask(task);

        void AddTask(Entry task)
        {
            CheckBox? selection = null;
            if (selectingTasks)
            {
                selection = new CheckBox
                {
                    IsChecked = selectedTasks.Contains(task.Id), IsEnabled = !movingTasks && state.CanEdit(task) && !state.IsPending(task),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new(5, 0, 4, 0)
                };
                AutomationProperties.SetName(selection, Translate("SelectTask", task.Title));
                selection.Checked += (_, _) => { selectedTasks.Add(task.Id); UpdateActions(); };
                selection.Unchecked += (_, _) => { selectedTasks.Remove(task.Id); UpdateActions(); };
            }
            panel.Children.Add(ItemRow(task, task.Start?.Date ?? focusDate, true, showSchedule: true, selection: selection));
        }
        if (entries.Length == 0)
        {
            var empty = Wrap(state.LoadingTasks ? Translate("LoadingTasks") : Translate("NoTasksInTab"), 12, Muted);
            empty.Margin = new(3, 7, 3, 7);
            panel.Children.Add(empty);
        }
        var list = Scroll(panel);
        planningScroll = list;
        list.Loaded += (_, _) => list.ScrollToVerticalOffset(planningOffset);
        list.ScrollChanged += (_, e) =>
        {
            if (planningScroll == list && e.VerticalChange != 0) planningOffset = e.VerticalOffset;
        };
        content.Children.Add(list);

        const double gap = 10;
        double DrawerWidth(double available) => Math.Clamp(planningWidth > 0 ? planningWidth : Math.Clamp(available * .28, 180, 277),
            180, Math.Max(180, Math.Min(700, available - 350)));
        var width = DrawerWidth(Math.Max(0, (ActualWidth > 0 ? ActualWidth : Width) - 244));
        var open = planningOpen;
        var slide = new TranslateTransform();
        var drawer = Box(content, radius: 11, padding: new(10), stroke: Line);
        drawer.Width = width - gap;
        drawer.HorizontalAlignment = HorizontalAlignment.Right;
        drawer.RenderTransform = slide;
        var host = new Border
        {
            Child = drawer, ClipToBounds = true, Width = open ? width : 0,
            IsEnabled = open, IsHitTestVisible = open
        };
        AutomationProperties.SetName(host, Translate("TodoistTaskPlanning"));
        planningHost = host;
        Put(agendaBody, host, 1);
        var splitter = new Thumb { Width = 8, Background = Brushes.Transparent, Cursor = Cursors.SizeWE,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, IsEnabled = open,
            ToolTip = Translate("ResizePlanningPanel") };
        AutomationProperties.SetName(splitter, Translate("ResizePlanningPanel"));
        Put(agendaBody, splitter, 1);
        Panel.SetZIndex(splitter, 2);
        splitter.DragDelta += (_, e) =>
        {
            planningWidth = Math.Clamp(host.Width - e.HorizontalChange, 180, Math.Max(180, Math.Min(700, agendaBody.ActualWidth - 350)));
            SizeDrawer(agendaBody.ActualWidth);
        };
        if (!open) splitter.Visibility = Visibility.Collapsed;
        var animating = animationStart is { } from && from != host.Width && SystemParameters.ClientAreaAnimation;
        if (animating)
        {
            var target = host.Width;
            var curve = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation Motion(double begin, double end) => new(begin, end, TimeSpan.FromMilliseconds(205))
                { EasingFunction = curve, FillBehavior = FillBehavior.Stop };
            var resize = Motion(animationStart!.Value, target);
            resize.Completed += (_, _) =>
            {
                animating = false;
                if (!open) host.Visibility = Visibility.Collapsed;
                else SizeDrawer(agendaBody.ActualWidth);
            };
            host.BeginAnimation(WidthProperty, resize);
            slide.BeginAnimation(TranslateTransform.XProperty,
                Motion(width - animationStart.Value, width - target));
        }
        else if (!open) host.Visibility = Visibility.Collapsed;
        agendaBody.SizeChanged += (_, e) => { if (open && !animating) SizeDrawer(e.NewSize.Width); };

        void SizeDrawer(double available)
        {
            var fitted = DrawerWidth(available);
            drawer.Width = fitted - gap;
            host.Width = fitted;
        }

        void UpdateActions()
        {
            if (actionsButton is null) return;
            var count = selectedTasks.Count;
            actionsCaption.Text = Translate("MoveCount", count);
            actionsButton.IsEnabled = !movingTasks && count > 0;
        }
    }

    private FrameworkElement PlanningOrderControls()
    {
        var order = new ComboBox
        {
            ItemsSource = new[] { Translate("SortByDate"), Translate("SortByPriority"), Translate("SortByDuration") },
            SelectedIndex = (int)state.Preferences.TaskOrder, MinHeight = 25, MinWidth = 104, FontSize = 11,
            Foreground = Brush(Ink), Background = Brush(Backdrop), BorderBrush = Brush(Line), IsEnabled = !movingTasks
        };
        order.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
        AutomationProperties.SetName(order, Translate("PlanningSortLabel"));
        var group = new CheckBox
        {
            Content = Text(Translate("GroupByProject"), 11, Ink), Foreground = Brush(Ink),
            IsChecked = state.Preferences.GroupTasksByProject, IsEnabled = !movingTasks,
            Margin = new(0, 4, 0, 4)
        };
        AutomationProperties.SetName(group, Translate("GroupByProject"));
        var label = Text(Translate("PlanningSortLabel"), 11, Muted);
        label.Margin = new(0, 0, 6, 0);
        order.SelectionChanged += (_, _) =>
        {
            if (order.SelectedIndex < 0) return;
            planningOffset = 0;
            state.SetPlanningOrder((PlanningOrder)order.SelectedIndex, group.IsChecked == true);
        };
        group.Click += (_, _) =>
        {
            planningOffset = 0;
            state.SetPlanningOrder((PlanningOrder)order.SelectedIndex, group.IsChecked == true);
        };
        return Stack(Row(label, order), group);
    }

    private void OpenItem(Entry item, DateTime day, Window owner)
    {
        var original = state.OriginalTask(item);
        Action? edit = !item.Completed && original is { Editable: true } && !state.IsPending(original)
            ? () => _ = EditAsync(original.IsTask, owner, original) : null;
        Action? addBlock = state.CanPlanWorkBlocks(item) ? () =>
            (owner == this ? entryActions : new EntryActions(owner, state)).EditWorkBlock(item, day, add: true) : null;
        Details(owner, item, day, state, edit, addBlock);
    }

    private async Task EditAsync(bool task, Window owner, Entry? item = null, TimelineSlot? slot = null, DateTime? day = null)
    {
        if (!state.Demo && (task ? !state.HasTodoist : !state.CanWriteGoogle))
        {
            OpenSettings(SettingsPage.Accounts);
            if (task ? !state.HasTodoist : !state.CanWriteGoogle) return;
        }
        if ((task ? state.Projects : state.Calendars).Count == 0)
        {
            if (task) await state.ReloadTasksAsync();
            else await RefreshAsync();
        }
        var groups = (task ? state.Projects : state.Calendars).Where(x => x.Writable).ToList();
        if (item is not null && item.GroupId is { } id && groups.All(x => x.Id != id))
            groups.Add(new(id, item.Source, Color: item.Color));
        if (groups.Count == 0)
        {
            var error = task ? state.TodoistError : feed.Error;
            MessageBox.Show(owner, error ?? (task ? Translate("NoAvailableTodoistProject")
                : Translate("NoWritableCalendar")), Title);
            return;
        }
        if (item is not null && !state.CanEdit(item)) return;
        new EntryEditor(owner, state, task, day ?? focusDate, item, groups, slot).ShowDialog();
    }

    private async Task CreateFromCalendarAsync(bool task, DateTime day, TimelineSlot? slot = null)
    {
        if (creatingFromCalendar) return;
        creatingFromCalendar = true;
        try { await EditAsync(task, this, slot: slot, day: day); }
        finally { creatingFromCalendar = false; }
    }

    private static (string Id, Guid? Block) SelectionKey(Entry item) => (item.Id, item.BlockId);

    private void EnableDrag(FrameworkElement target, FrameworkElement card, Entry item, DateTime day, bool selectable = false)
    {
        if (!state.CanEdit(item) || (!item.IsTask && item.Start is null) || state.IsPending(item)) return;
        Point? start = null;
        target.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (selectable && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                var key = SelectionKey(item);
                if (!timelineSelection.Add(key)) timelineSelection.Remove(key);
                timelineMoveStatus = null;
                timelineMoveError = false;
                e.Handled = true;
                Render();
                return;
            }
            start = e.GetPosition(target);
        };
        target.PreviewMouseLeftButtonUp += (_, _) => start = null;
        target.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || start is not { } origin) return;
            var delta = e.GetPosition(target) - origin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            e.Handled = true;
            var opacity = card.Opacity;
            lastDragScroll = default;
            dragging = true;
            card.Opacity = opacity * 0.42;
            try
            {
                var group = selectable && timelineSelection.Contains(SelectionKey(item))
                    ? timelineEntries.Where(entry => timelineSelection.Contains(SelectionKey(entry)) && !state.IsPending(entry))
                        .DistinctBy(SelectionKey).ToArray() : [];
                DragDrop.DoDragDrop(target, new DataObject(typeof(DraggedEntry), new DraggedEntry(item, day,
                    group.Length > 1 ? group : null)), DragDropEffects.Move);
            }
            finally
            {
                ClearDropPreview();
                card.Opacity = opacity;
                FinishDrag();
            }
        };
    }

    private void FinishDrag()
    {
        dragging = false;
        if (!renderAfterDrag) return;
        renderAfterDrag = false;
        Render();
    }

    private void ClearDropPreview()
    {
        clearDropPreview?.Invoke();
        clearDropPreview = null;
        dropPreviewTarget = null;
        ClearGroupPreviews();
    }

    private void ClearGroupPreviews()
    {
        foreach (var (field, card) in groupPreviews) field.Children.Remove(card);
        groupPreviews.Clear();
        groupPreviewStart = null;
    }

    private void DrawGroupPreviews(DraggedEntry drag, Entry draft)
    {
        if (drag.Group is null || draft.Start is not { } target || drag.Item.Start is not { } start) return;
        if (groupPreviewStart == target) return;
        ClearGroupPreviews();
        groupPreviewStart = target;
        var shift = target - start;
        foreach (var item in drag.Group.Where(item => SelectionKey(item) != SelectionKey(drag.Item)))
        {
            var moved = Agenda.ShiftScheduled(item, shift);
            foreach (var (day, field) in timelineFields.Where(pair => moved.IsOn(pair.Key)))
            {
                var (top, bottom) = TimeBounds(moved, day);
                var preview = Box(Text(moved.Title, TimelineFont(11), Accent, true), Soft, 4, new(5, 2, 5, 2), Accent);
                preview.Width = Math.Max(0, field.ActualWidth - 4);
                preview.Height = CardHeight(top, bottom);
                preview.Opacity = .74;
                preview.IsHitTestVisible = false;
                preview.ClipToBounds = true;
                Canvas.SetLeft(preview, 2);
                Canvas.SetTop(preview, top + 1);
                Panel.SetZIndex(preview, 2);
                field.Children.Add(preview);
                groupPreviews.Add((field, preview));
            }
        }
    }

    private async Task MoveTimelineGroupAsync(DraggedEntry drag, Entry draft)
    {
        if (drag.Group is not { } group || draft.Start is not { } target || drag.Item.Start is not { } start) return;
        var shift = target - start;
        if (shift == TimeSpan.Zero) return;
        var ordered = shift > TimeSpan.Zero ? group.OrderByDescending(item => item.Start) : group.OrderBy(item => item.Start);
        var entries = ordered.Select(item => (item, Agenda.ShiftScheduled(item, shift))).ToArray();
        timelineMoveStatus = Translate("MovingSelectedEntries");
        timelineMoveError = false;
        Render();
        try
        {
            var result = await state.MoveEntriesAsync(entries);
            timelineMoveStatus = result.Error is null ? Translate("BatchEntriesMoved", result.Moved)
                : Translate("BatchEntriesPartial", result.Moved, entries.Length, result.Error);
            timelineMoveError = result.Error is not null;
            timelineSelection.Clear();
        }
        catch (Exception ex)
        {
            timelineMoveStatus = Api.UserError(ex);
            timelineMoveError = true;
        }
        finally { Render(); }
    }

    private void EnableDayDrop(Border element, DateTime day)
    {
        var fill = element.Background;
        var stroke = element.BorderBrush;
        EnableDrop(element, day, keepTime: true,
            (_, _) =>
            {
                element.Background = Brush(Soft);
                element.BorderBrush = Brush(Accent);
            },
            () =>
            {
                element.Background = fill;
                element.BorderBrush = stroke;
            });
    }

    private void EnableDrop(FrameworkElement element, DateTime day, bool keepTime,
        Action<Entry, DateTime> drawPreview, Action hidePreview)
    {
        (DraggedEntry Drag, Entry Draft, DateTime Slot)? Destination(DragEventArgs e)
        {
            if (e.Data.GetData(typeof(DraggedEntry)) is not DraggedEntry item) return null;
            var slot = keepTime ? day : Agenda.DropTime(day, e.GetPosition(element).Y, HourHeight);
            var draft = Agenda.Reschedule(item.Item, item.Day, slot, keepTime, state.Preferences.TaskDurationMinutes);
            if (item.Group is not null && item.Item.Start is { } before && draft.Start is { } after)
                draft = Agenda.ShiftScheduled(item.Item, after - before);
            return (item, draft, slot);
        }

        element.AllowDrop = true;
        void Preview(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (Destination(e) is not { } destination)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            e.Effects = DragDropEffects.Move;
            if (dropPreviewTarget != element)
            {
                ClearDropPreview();
                dropPreviewTarget = element;
                clearDropPreview = hidePreview;
            }
            drawPreview(destination.Draft, destination.Slot);
            DrawGroupPreviews(destination.Drag, destination.Draft);

            if (!keepTime && timeScroll is { } viewer) ScrollDuringDrag(viewer, e.GetPosition(viewer).Y);
        }
        element.DragEnter += Preview;
        element.DragOver += Preview;
        element.DragLeave += (_, _) =>
        {
            if (dropPreviewTarget == element) ClearDropPreview();
        };
        element.Drop += (_, e) =>
        {
            if (Destination(e) is not { } destination) return;
            ClearDropPreview();
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            Dispatcher.BeginInvoke(() => _ = destination.Drag.Group is null
                ? state.MoveAsync(destination.Drag.Item, destination.Draft) : MoveTimelineGroupAsync(destination.Drag, destination.Draft));
        };
    }

    private void ScrollDuringDrag(ScrollViewer viewer, double y)
    {
        if ((DateTime.UtcNow - lastDragScroll).TotalMilliseconds < 65) return;
        var step = y < 28 ? -22 : y > viewer.ViewportHeight - 28 ? 22 : 0;
        if (step == 0) return;
        lastDragScroll = DateTime.UtcNow;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + step);
    }

    private static Grid DaysGrid(int count, double gutterWidth = 0)
    {
        var sizes = Enumerable.Repeat(Fill, count);
        return Columns((gutterWidth > 0 ? sizes.Prepend(new GridLength(gutterWidth)) : sizes).ToArray());
    }

    private FrameworkElement Timeline(DayRange range, Entry[] items, ILookup<DateTime, Entry> deadlines, double offset)
    {
        var dock = new DockPanel();
        var gutter = 53 * TimelineFontScale;
        var header = DaysGrid(range.Length, gutter);
        var top = Stack(header, Rule());
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var all = DaysGrid(range.Length, gutter);
        var weekday = range.Days.ToArray();
        var daily = weekday.Select(day => Agenda.ForDay(items, day).ToArray()).ToArray();
        var hasAllDay = daily.Any(day => day.Any(x => x.AllDay));
        var zone = Text(Agenda.Date(DateTimeOffset.Now.LocalDateTime, "zzz"), TimelineFont(10), Muted, true);
        zone.HorizontalAlignment = HorizontalAlignment.Center;
        Put(header, zone, 0);
        if (hasAllDay) Put(all, Box(Wrap(Translate("AllDay"), TimelineFont(10), Muted), padding: new(7)), 0);
        for (var index = 0; index < weekday.Length; index++)
        {
            var day = weekday[index];
            var selected = day == DateTime.Today;
            var background = selected ? TodayFill : Surface;
            Put(header, TimelineDayHeading(day, daily[index], background), index + 1);
            if (!hasAllDay) continue;
            var strip = Stack();
            var untimed = daily[index].Where(x => x.AllDay).ToArray();
            foreach (var item in untimed) strip.Children.Add(ItemRow(item, day, true, fontScale: TimelineFontScale));
            var list = Scroll(strip);
            list.MaxHeight = 125;
            list.MinHeight = ItemRowHeight(compact: true, TimelineFontScale) + 3;
            var lane = ColumnBorder(list, background);
            EnableDayDrop(lane, day);
            Put(all, lane, index + 1);
        }
        if (hasAllDay) { top.Children.Add(all); top.Children.Add(Rule()); }
        if (deadlines.Count > 0) { top.Children.Add(DeadlineStrip(weekday, deadlines)); top.Children.Add(Rule()); }

        var body = DaysGrid(range.Length, gutter);
        var hours = new System.Windows.Controls.Canvas { Height = 24 * HourHeight, ClipToBounds = true };
        for (var hour = 0; hour < 24; hour++)
        {
            var time = Text($"{hour:00}:00", TimelineFont(10), Muted);
            System.Windows.Controls.Canvas.SetTop(time, hour * HourHeight + 4);
            System.Windows.Controls.Canvas.SetLeft(time, 13 * TimelineFontScale);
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
        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || e.Delta == 0) return;
            ChangeZoom(Math.Sign(e.Delta));
            e.Handled = true;
        };
        dock.Children.Add(viewer);
        return dock;
    }

    private FrameworkElement TimelineDayHeading(DateTime day, Entry[] entries, string background)
    {
        var from = state.Preferences.WorkStartMinutes;
        var to = state.Preferences.WorkEndMinutes;
        var available = to - from;
        var busy = Agenda.BusyDuring(day, entries, from, to).TotalMinutes;
        var caption = Agenda.Capital(Agenda.Date(day, Translate("ShortWeekdayDateFormat")));
        var hours = $"{Clock(busy)} / {Clock(available)}";
        var hint = Translate("WorkloadTooltip", Agenda.Date(day, Translate("WeekdayDateFormat")), hours, Clock(from), Clock(to));
        var heading = Button(caption, () => Navigate(day, AgendaView.Day), background,
            day == DateTime.Today ? Accent : Ink, hint, 22 + TimelineFont(32), new(3, 0, 3, 0));
        var title = Text(caption, TimelineFont(12), day == DateTime.Today ? Accent : Ink, true);
        title.TextAlignment = TextAlignment.Center;
        var amount = Text(hours, TimelineFont(10), Muted);
        amount.TextAlignment = TextAlignment.Center;
        var fraction = busy / available;
        var meter = Columns(new GridLength(fraction, GridUnitType.Star), new GridLength(1 - fraction, GridUnitType.Star));
        meter.Height = 3;
        meter.Margin = new(0, 3, 0, 0);
        Put(meter, Box(background: AccentFill, radius: 2), 0);
        Put(meter, Box(background: Line, radius: 2), 1);
        heading.Content = Stack(title, amount, meter);
        return heading;

        static string Clock(double minutes)
        {
            var wholeMinutes = (int)Math.Round(minutes);
            return $"{wholeMinutes / 60}:{wholeMinutes % 60:00}";
        }
    }

    private FrameworkElement DeadlineStrip(DateTime[] days, ILookup<DateTime, Entry> deadlines)
    {
        var row = DaysGrid(days.Length, 53 * TimelineFontScale);
        var title = Text(Translate("DeadlineRowLabel"), TimelineFont(10), Danger, true);
        title.TextAlignment = TextAlignment.Center;
        Put(row, Box(title, padding: new(3, 5, 3, 5)), 0);
        for (var index = 0; index < days.Length; index++)
        {
            var day = days[index];
            var entries = Stack();
            foreach (var task in deadlines[day]) entries.Children.Add(DeadlineRow(task, day, fontScale: TimelineFontScale));
            var list = Scroll(entries);
            list.MaxHeight = 85;
            list.MinHeight = Math.Max(29, DeadlineRowHeight(TimelineFontScale) + 3);
            Put(row, ColumnBorder(list, day == DateTime.Today ? TodayFill : Surface), index + 1);
        }
        return row;
    }

    private static double DeadlineRowHeight(double scale) => Math.Max(22, Math.Ceiling(23 * scale));

    private FrameworkElement DeadlineRow(Entry item, DateTime day, Window? owner = null, double fontScale = 1)
    {
        var description = Translate("DeadlineTooltip", Agenda.Date(day, Translate("NumericDateFormat")), item.Title, item.Source);
        var foreground = item.Completed ? Muted : Danger;
        var mark = Button(item.Title, () => OpenItem(item, item.Start?.Date ?? day, owner ?? this),
            item.Completed ? CompletedFill : DeadlineFill, foreground, description, DeadlineRowHeight(fontScale), new(5, 0, 5, 0), 11 * fontScale);
        var label = Columns(GridLength.Auto, Fill);
        var flag = Text(item.Completed ? "\uE73E" : "\uE7C1", 11 * fontScale, foreground);
        flag.FontFamily = new FontFamily("Segoe MDL2 Assets");
        flag.Margin = new(0, 0, 4, 0);
        Put(label, flag, 0);
        Put(label, Text(item.Title, 11 * fontScale, foreground, true), 1);
        mark.Content = label;
        mark.Margin = new(3, 2, 3, 1);
        mark.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (!item.Completed && owner is null) entryActions.Attach(mark, item);
        return mark;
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
        timelineFields[day] = field;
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

        var endOfWork = state.Preferences.WorkEndMinutes * HourHeight / 60;
        ShadeOutsideWork(0, WorkStartOffset);
        ShadeOutsideWork(endOfWork, field.Height);

        void ShadeOutsideWork(double start, double end)
        {
            if (start >= end) return;
            var shade = Box(background: Backdrop);
            shade.Height = end - start;
            shade.Opacity = 0.78;
            shade.IsHitTestVisible = false;
            Place(shade, start, 0);
        }

        for (var halfHour = 0; halfHour < 48; halfHour++)
        {
            var line = Rule();
            line.IsHitTestVisible = false;
            if (halfHour % 2 == 1) line.Opacity = 0.53;
            Place(line, halfHour * HourHeight / 2, 0);
        }
        var preview = AddTimelineDropPreview(field, day);
        EnableTimeSelection(field, day, preview);
        var blocks = entries.Select(item =>
        {
            var (start, end) = TimeBounds(item, day);
            return (Item: item, Start: start, End: end);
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
                var card = TimeCard(block.Item, day, CardHeight(block.Start, block.End), field, preview);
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

    private void EnableTimeSelection(Canvas field, DateTime day, (DrawTimelinePreview Draw, Action Hide) preview)
    {
        double? origin = null;
        var anchor = day;
        var selecting = false;
        var doubleClick = false;
        field.Focusable = true;
        KeyboardNavigation.SetIsTabStop(field, false);
        field.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != field || dragging || creatingFromCalendar || Keyboard.Modifiers != ModifierKeys.None ||
                !field.CaptureMouse()) return;
            field.Focus();
            origin = e.GetPosition(field).Y;
            anchor = Agenda.DropTime(day, origin.Value, HourHeight);
            selecting = false;
            doubleClick = e.ClickCount == 2;
            dragging = true;
            lastDragScroll = default;
            cancelTimeSelection = Cancel;
            e.Handled = true;
        };
        field.PreviewMouseMove += (_, e) =>
        {
            if (origin is not { } start || e.LeftButton != MouseButtonState.Pressed || doubleClick) return;
            var position = e.GetPosition(field).Y;
            if (!selecting && Math.Abs(position - start) < SystemParameters.MinimumVerticalDragDistance) return;
            selecting = true;
            Draw(Agenda.SelectTime(day, anchor, position, HourHeight));
            if (timeScroll is { } viewer) ScrollDuringDrag(viewer, e.GetPosition(viewer).Y);
            e.Handled = true;
        };
        field.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (origin is null) return;
            e.Handled = true;
            if (!selecting && !doubleClick) { Cancel(); return; }
            var slot = selecting ? Agenda.SelectTime(day, anchor, e.GetPosition(field).Y, HourHeight) : new(anchor);
            if (selecting) Draw(slot);
            Release();
            entryActions.OpenCreationMenu(slot.Start, task => _ = CreateFromCalendarAsync(task, day, slot), slot, Finish);
        };
        field.LostMouseCapture += (_, _) => { if (origin is not null) Cancel(); };

        void Draw(TimelineSlot slot) => preview.Draw(new Entry("", Translate("NewItem"), "", slot.Start, slot.End), slot.Start);

        void Release()
        {
            origin = null;
            cancelTimeSelection = null;
            if (field.IsMouseCaptured) field.ReleaseMouseCapture();
        }

        void Finish()
        {
            preview.Hide();
            FinishDrag();
        }

        void Cancel()
        {
            Release();
            Finish();
        }
    }

    private static double CardHeight(double start, double end) => Math.Max(1, end - start - 2);

    private (double Start, double End) TimeBounds(Entry item, DateTime day)
    {
        var dayHeight = 24 * HourHeight;
        var start = Math.Clamp((item.Start!.Value - day).TotalHours * HourHeight, 0, dayHeight - 1);
        var end = (Agenda.TimelineEnd(item) - day).TotalHours * HourHeight;
        return (start, Math.Clamp(end, start, dayHeight));
    }

    private (DrawTimelinePreview Draw, Action Hide) AddTimelineDropPreview(Canvas field, DateTime day)
    {
        var caption = Text("", TimelineFont(11), OnAccent, true);
        var title = Text("", TimelineFont(12), Accent, true);
        title.VerticalAlignment = VerticalAlignment.Top;
        var card = Box(title, Soft, 6, new Thickness(7, 4, 7, 3), Accent);
        card.Opacity = 0.84;
        var marker = new Border { Background = Brush(Accent), Height = 2 };
        var tag = Box(caption, AccentFill, 4, new Thickness(6, 2, 6, 2));
        foreach (var visual in new[] { card, marker, tag })
        {
            visual.IsHitTestVisible = false;
            visual.ClipToBounds = true;
            visual.Visibility = Visibility.Collapsed;
            Panel.SetZIndex(visual, 1);
            field.Children.Add(visual);
        }
        EnableDrop(field, day, keepTime: false, (draft, slot) => Draw(draft, slot), Hide);
        return (Draw, Hide);

        void Draw(Entry draft, DateTime slot, Border? resizingCard = null)
        {
            var snappedY = Math.Clamp((slot - day).TotalHours * HourHeight, 0, field.Height - marker.Height);
            var offset = timeScroll?.VerticalOffset ?? 0;
            var left = resizingCard is null ? 0 : Canvas.GetLeft(resizingCard);
            var width = resizingCard?.ActualWidth ?? field.ActualWidth;
            caption.Text = resizingCard is not null || draft.Start == slot ? Agenda.Time(draft, day) : Agenda.Date(slot, "HH:mm");
            Canvas.SetLeft(card, left + 2);
            Canvas.SetLeft(marker, left);
            Canvas.SetLeft(tag, left + 5);
            Canvas.SetTop(marker, snappedY);
            var tagHeight = TimelineFont(21);
            Canvas.SetTop(tag, snappedY - tagHeight >= offset ? snappedY - tagHeight : snappedY + 2);
            marker.Width = width;
            tag.MaxWidth = Math.Max(0, field.ActualWidth - left - 11);
            marker.Visibility = tag.Visibility = Visibility.Visible;

            card.Visibility = draft.IsOn(day) ? Visibility.Visible : Visibility.Collapsed;
            if (card.Visibility != Visibility.Visible) return;
            var (start, end) = TimeBounds(draft, day);
            card.Width = Math.Max(0, width - 4);
            card.Height = CardHeight(start, end);
            Canvas.SetTop(card, start + 1);
            title.Text = draft.Title;
            title.Visibility = card.Height >= TimelineFont(23) ? Visibility.Visible : Visibility.Collapsed;
        }

        void Hide() => card.Visibility = marker.Visibility = tag.Visibility = Visibility.Collapsed;
    }

    private FrameworkElement TimeCard(Entry item, DateTime day, double height, Canvas field,
        (DrawTimelinePreview Draw, Action Hide) preview)
    {
        var canResize = Agenda.CanResizeTaskOn(item, day) && state.CanEdit(item) && !state.IsPending(item);
        var gripHeight = canResize ? Math.Min(8, height / 3) : 0;
        var bodyHeight = Math.Max(1, height - gripHeight);
        var grid = Columns(GridLength.Auto, Fill);
        if (item.IsTask && bodyHeight >= 16)
        {
            var check = Check(item, state);
            check.Height = check.Width = Math.Min(20, bodyHeight);
            check.Margin = new(0, 0, 4, 0);
            Put(grid, check, 0);
        }
        var dimmed = item.Completed || item.IsPastEvent(DateTime.Now);
        var color = dimmed ? Muted : item.IsTask ? Ink : CalendarText;
        var title = item.Completed && bodyHeight < 16 ? "✓ " + item.Title : item.Title;
        var source = state.ItemSource(item);
        var time = Agenda.Time(item, day);
        var meta = item.IsTask ? $"{source} · {time}" : $"{time} · {source}";
        var titleSize = TimelineFont(bodyHeight < 16 ? 10 : 12);
        var availableTextHeight = Math.Max(1, bodyHeight - 2);
        if (TimelineFontScale > 1) titleSize = Math.Min(titleSize, availableTextHeight / FontFamily.LineSpacing);
        var detail = Button(title, () => OpenItem(item, day, this), "#00FFFFFF", color,
            ItemDetails(item, day, source), bodyHeight, new Thickness(0), titleSize);
        detail.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (state.CanEdit(item) && !state.IsPending(item))
            detail.ToolTip += "\n" + Translate("TimelineSelectHint");
        if (timelineSelection.Contains(SelectionKey(item)))
        {
            detail.BorderBrush = Brush(Accent);
            detail.BorderThickness = new(2);
            AutomationProperties.SetItemStatus(detail, Translate("Selected"));
        }
        if (bodyHeight >= TimelineFont(29))
        {
            var information = Stack(Text(item.Title, TimelineFont(12), color, true), Text(meta, TimelineFont(10), Muted));
            if (item.Labels is { Count: > 0 } labels && bodyHeight >= TimelineFont(44))
                information.Children.Add(TimelineLabels(labels, bodyHeight, TimelineFontScale));
            detail.Content = information;
        }
        Put(grid, detail, 1);
        var content = new DockPanel();
        var fill = item.IsTask ? TaskFill(state.TaskProjectColor(item.GroupId), item.Completed) : dimmed ? CompletedFill : CalendarCard;
        var card = Box(content, fill, 4, new(4, 0, 4, 0), item.IsTask ? null : EventColor(item));
        if (!item.IsTask) card.BorderThickness = new(3, 0, 0, 0);
        card.Height = height;
        card.ClipToBounds = true;
        if (canResize)
        {
            var grip = ResizeGrip(item, gripHeight, color);
            DockPanel.SetDock(grip, Dock.Bottom);
            content.Children.Add(grip);
            EnableTaskResize(grip, card, field, item, day, preview);
        }
        content.Children.Add(grid);
        EnableDrag(detail, card, item, day, selectable: true);
        entryActions.Attach(card, item);
        return card;
    }

    private static FrameworkElement TimelineLabels(IReadOnlyList<string> labels, double bodyHeight, double scale)
    {
        var titleAndMetaHeight = 28 * scale;
        var labelRowHeight = 16 * scale;
        var row = new WrapPanel
        {
            MaxHeight = Math.Floor((bodyHeight - titleAndMetaHeight) / labelRowHeight) * labelRowHeight,
            ClipToBounds = true
        };
        foreach (var label in labels)
        {
            var chip = Box(Text(label, 10 * scale, Ink), Surface, 4, new(5, 0, 5, 0));
            chip.Height = labelRowHeight - 2;
            chip.Margin = new(0, 1, 4, 1);
            row.Children.Add(chip);
        }
        row.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            foreach (FrameworkElement chip in row.Children)
                chip.MaxWidth = Math.Max(0, e.NewSize.Width - chip.Margin.Right);
        };
        return row;
    }

    private static Thumb ResizeGrip(Entry item, double height, string color)
    {
        var root = new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var handle = new FrameworkElementFactory(typeof(Border));
        handle.SetValue(Border.BackgroundProperty, Brush(color));
        handle.SetValue(Border.CornerRadiusProperty, new CornerRadius(1));
        handle.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        handle.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        handle.SetValue(FrameworkElement.WidthProperty, 19.0);
        handle.SetValue(FrameworkElement.HeightProperty, Math.Min(2, height));
        handle.SetValue(OpacityProperty, 0.65);
        root.AppendChild(handle);
        var grip = new Thumb
        {
            Cursor = Cursors.SizeNS, Focusable = true, Height = height,
            ToolTip = Translate("DragToResizeTask"),
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = root }
        };
        AutomationProperties.SetName(grip, Translate("ResizeTask", item.Title));
        AutomationProperties.SetHelpText(grip, Translate("ResizeTaskInstructions"));
        return grip;
    }

    private void EnableTaskResize(Thumb grip, Border card, Canvas field, Entry item, DateTime day,
        (DrawTimelinePreview Draw, Action Hide) preview)
    {
        var origin = 0.0;
        var opacity = 1.0;
        var draft = item;
        grip.DragStarted += (_, _) =>
        {
            origin = Mouse.GetPosition(field).Y;
            opacity = card.Opacity;
            draft = item;
            activeResizeGrip = grip;
            lastDragScroll = default;
            dragging = true;
            card.Opacity = opacity * 0.42;
            Draw();
        };
        grip.DragDelta += (_, _) =>
        {
            var minutes = (Mouse.GetPosition(field).Y - origin) / HourHeight * 60;
            draft = Agenda.ResizeTask(item, day, minutes);
            Draw();
            if (timeScroll is { } viewer) ScrollDuringDrag(viewer, Mouse.GetPosition(viewer).Y);
        };
        grip.DragCompleted += (_, e) =>
        {
            preview.Hide();
            card.Opacity = opacity;
            activeResizeGrip = null;
            FinishDrag();
            if (!e.Canceled && draft != item)
            {
                var resized = draft;
                Dispatcher.BeginInvoke(() => _ = state.ResizeTaskAsync(item, resized));
            }
        };
        grip.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down)) return;
            e.Handled = true;
            var updated = Agenda.ResizeTask(item, day, e.Key == Key.Up ? -Agenda.ResizeStepMinutes : Agenda.ResizeStepMinutes);
            _ = state.ResizeTaskAsync(item, updated);
        };

        void Draw()
        {
            var end = Agenda.TimelineEnd(draft);
            preview.Draw(draft with { End = end }, end, card);
        }
    }

    private static double ItemRowHeight(bool compact, double scale) => Math.Max(compact ? 27 : 23,
        Math.Ceiling((compact ? 31 : 26) * scale));

    private FrameworkElement ItemRow(Entry item, DateTime day, bool compact, bool showSchedule = false,
        CheckBox? selection = null, Window? owner = null, double fontScale = 1)
    {
        var dimmed = item.Completed || item.IsPastEvent(DateTime.Now);
        var projectColor = item.IsTask ? state.TaskProjectColor(item.GroupId) : null;
        var bg = projectColor is not null ? TaskFill(projectColor, item.Completed) : dimmed ? CompletedFill : CalendarList;
        var foreground = dimmed ? Muted : Ink;
        var row = Columns(GridLength.Auto, Fill);
        if (selection is not null) Put(row, selection, 0);
        else if (item.IsTask)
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
        var time = !showSchedule && !item.AllDay && item.Start is { } start
            ? Agenda.Date(start < day ? day : start, "HH:mm") + "  " : "";
        var schedule = showSchedule && item.Start is { } scheduled
            ? Agenda.Date(scheduled, scheduled.Year == DateTime.Today.Year ? Translate("ShortDateFormat") : Translate("NumericDateFormat"))
            : null;
        if (schedule is not null && !item.AllDay) schedule += " " + Agenda.Date(item.Start!.Value, "HH:mm");
        var hint = ItemDetails(item, day);
        if (showSchedule)
            hint += schedule is null ? Translate("UnscheduledTaskDragHint") : Translate("ScheduledTaskDragHint", schedule);
        var open = Button(time + item.Title, () =>
        {
            if (selection is null) OpenItem(item, day, owner ?? this);
            else selection.IsChecked = selection.IsChecked != true;
        }, bg, foreground,
            hint, ItemRowHeight(compact, fontScale), new(2, 0, 2, 0), 11 * fontScale);
        if (compact)
            open.Content = Stack(Text(time + item.Title, 11 * fontScale, foreground, true),
                Text(schedule is null ? item.Source : $"{schedule} · {item.Source}", 10 * fontScale, Muted));
        open.HorizontalContentAlignment = HorizontalAlignment.Left;
        Put(row, open, 1);
        var box = Box(row, bg, 5);
        box.Margin = new(3, 2, 3, 1);
        if (selection is not null) open.IsEnabled = selection.IsEnabled;
        else if (owner is null) EnableDrag(open, box, item, day);
        (owner is null ? entryActions : new EntryActions(owner, state)).Attach(box, item);
        return box;
    }

    private FrameworkElement AgendaList(DayRange range, Entry[] items, ILookup<DateTime, Entry> deadlines)
    {
        var days = Stack();
        days.Margin = new(12, 8, 12, 8);
        foreach (var day in range.Days)
        {
            var today = day == DateTime.Today;
            var title = Agenda.Capital(Agenda.Date(day, Translate("FullWeekdayDateFormat")));
            var header = Button(title, () => Navigate(day, AgendaView.Day), today ? TodayFill : Backdrop,
                today ? Accent : Ink, height: 33);
            header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var rows = DayRows(day, items, deadlines[day]);
            var section = Box(Stack(header, rows), Surface, 7, new(5), Line);
            section.Margin = new(0, 0, 0, 7);
            EnableDayDrop(section, day);
            days.Children.Add(section);
        }
        var scroll = Scroll(days);
        scroll.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
        agendaScroll = scroll;
        scroll.Loaded += (_, _) => scroll.ScrollToVerticalOffset(agendaOffset);
        scroll.ScrollChanged += (_, e) =>
        {
            if (agendaScroll == scroll && e.VerticalChange != 0) agendaOffset = scroll.VerticalOffset;
        };
        return scroll;
    }

    private StackPanel DayRows(DateTime day, IEnumerable<Entry> items, IEnumerable<Entry> deadlines, Window? owner = null,
        double fontScale = 1)
    {
        var rows = Stack();
        foreach (var item in deadlines) rows.Children.Add(DeadlineRow(item, day, owner, fontScale));
        foreach (var item in Agenda.ForDay(items, day)) rows.Children.Add(ItemRow(item, day, compact: true, owner: owner, fontScale: fontScale));
        if (rows.Children.Count == 0)
        {
            var empty = Text(Translate("EmptyAgendaDay"), 12, Muted);
            empty.Margin = new(8, 5, 0, 5);
            rows.Children.Add(empty);
        }
        return rows;
    }

    private void OpenMonthDay(DateTime day)
    {
        var title = Agenda.Capital(Agenda.Date(day, Translate("FullWeekdayDateFormat")));
        var dialog = new Window
        {
            Title = title, Owner = this, ShowInTaskbar = false, Width = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Background = Brush(Backdrop), FontFamily = FontFamily,
            MaxHeight = Math.Min(630, SystemParameters.WorkArea.Height - 28)
        };
        StyleWindow(dialog);
        dialog.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
        var list = new ContentControl();
        var close = Button(Translate("Close"), dialog.Close, Surface, stroke: Line);
        close.IsCancel = true;
        var openDay = Button(Translate("GoToDay"), () => { dialog.Close(); Navigate(day, AgendaView.Day); }, AccentFill, OnAccent);
        openDay.Margin = new(6, 0, 0, 0);
        var buttons = Row(close, openDay);
        buttons.Margin = new(0, 8, 0, 0);
        var layout = new DockPanel();
        var heading = Text(title, 20, Ink, true);
        heading.Margin = new(0, 0, 0, 8);
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(heading);
        layout.Children.Add(buttons);
        layout.Children.Add(Scroll(list));
        dialog.Content = Box(layout, Backdrop, padding: new(17));
        state.Changed += RenderDay;
        dialog.Closed += (_, _) => state.Changed -= RenderDay;
        RenderDay();
        dialog.ShowDialog();

        void RenderDay()
        {
            var range = new DayRange(day, 1);
            var completed = state.CompletedTasks(range).ToArray();
            list.Content = DayRows(day, DisplayItems(range, completed), DeadlinesIn(range, completed)[day], dialog, MonthFontScale);
        }
    }

    private FrameworkElement Month(DayRange range, Entry[] items, ILookup<DateTime, Entry> deadlines)
    {
        var scale = MonthFontScale;
        var headerHeight = Math.Max(20, Math.Ceiling(23 * scale));
        var footerHeight = headerHeight;
        var minimumRowHeight = Math.Max(54, 2 * headerHeight + 3);
        var weeks = range.Length / 7;
        var dock = new DockPanel();
        var labels = DaysGrid(7);
        foreach (var (day, index) in range.Days.Take(7).Select((day, index) => (day, index)))
        {
            var label = Text(Agenda.Capital(Agenda.Date(day, "dddd")), 11 * scale, Muted, true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            Put(labels, Box(label, Backdrop, padding: new(3, 9, 3, 9)), index);
        }
        DockPanel.SetDock(labels, Dock.Top);
        dock.Children.Add(labels);
        var month = DaysGrid(7);
        for (var row = 0; row < weeks; row++)
            month.RowDefinitions.Add(new RowDefinition { Height = Fill, MinHeight = minimumRowHeight });
        foreach (var (day, index) in range.Days.Select((day, index) => (day, index)))
        {
            var selected = day == DateTime.Today;
            var inMonth = day.Month == focusDate.Month;
            var bg = selected ? TodayFill : inMonth ? Surface : OutsideMonth;
            var cell = new DockPanel();
            var header = Button(day.Day.ToString(), () => Navigate(day, AgendaView.Day),
                selected ? AccentFill : bg, selected ? OnAccent : inMonth ? Ink : Muted,
                Agenda.Date(day, Translate("FullWeekdayDateFormat")), headerHeight, new(7, 0, 7, 0), 11 * scale);
            var createHint = Translate("MonthDayCreateHint");
            header.ToolTip = $"{header.ToolTip}\n{createHint}";
            AutomationProperties.SetHelpText(header, createHint);
            header.HorizontalAlignment = HorizontalAlignment.Left;
            header.Margin = new(3, 2, 0, 0);
            DockPanel.SetDock(header, Dock.Top);
            cell.Children.Add(header);
            var entries = deadlines[day].Select(item => (Item: item, Deadline: true))
                .Concat(Agenda.ForDay(items, day).Select(item => (Item: item, Deadline: false))).ToArray();
            var agenda = new Grid { Background = Brushes.Transparent, ClipToBounds = true };
            var rows = Stack();
            agenda.Children.Add(rows);
            var visible = -1;
            agenda.SizeChanged += (_, _) =>
            {
                double RowHeight(bool deadline) => 3 + (deadline ? DeadlineRowHeight(scale) : ItemRowHeight(false, scale));
                var room = agenda.ActualHeight;
                if (entries.Sum(entry => RowHeight(entry.Deadline)) > room) room -= footerHeight;
                var fit = 0;
                while (fit < entries.Length && (room -= RowHeight(entries[fit].Deadline)) >= 0) fit++;
                if (fit == visible) return;
                visible = fit;
                rows.Children.Clear();
                foreach (var (item, deadline) in entries.Take(fit))
                    rows.Children.Add(deadline ? DeadlineRow(item, day, fontScale: scale) : ItemRow(item, day, false, fontScale: scale));
                if (fit == entries.Length) return;
                var hidden = entries.Length - fit;
                var more = Button(Translate("MoreDayItems", hidden), () => OpenMonthDay(day), bg, Accent,
                    Translate("OpenFullDayList", hidden, Agenda.Date(day, Translate("NumericDateFormat"))),
                    height: footerHeight, padding: new(5, 0, 5, 0), size: 11 * scale);
                more.HorizontalContentAlignment = HorizontalAlignment.Left;
                more.HorizontalAlignment = HorizontalAlignment.Stretch;
                rows.Children.Add(more);
            };
            cell.Children.Add(agenda);
            var border = Box(cell, bg, stroke: Line);
            border.BorderThickness = new(1, 1, 0, 0);
            EnableMonthDayClick(border, header, day);
            EnableDayDrop(border, day);
            Put(month, border, index % 7, index / 7);
        }
        dock.Children.Add(month);
        var viewer = Scroll(dock);
        viewer.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
        monthScroll = viewer;
        viewer.Loaded += (_, _) =>
        {
            SizeMonth();
            viewer.ScrollToVerticalOffset(monthOffset);
        };
        viewer.SizeChanged += (_, _) => SizeMonth();
        labels.SizeChanged += (_, _) => SizeMonth();
        viewer.ScrollChanged += (_, e) =>
        {
            if (monthScroll == viewer && e.VerticalChange != 0) monthOffset = e.VerticalOffset;
        };
        SizeMonth();
        return viewer;

        void SizeMonth() => month.Height = Math.Max(weeks * minimumRowHeight, viewer.ActualHeight - labels.ActualHeight);
    }

    private void EnableMonthDayClick(Border cell, Button date, DateTime day)
    {
        var doubleClick = false;
        cell.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (dragging || creatingFromCalendar || Keyboard.Modifiers != ModifierKeys.None) return;
            var target = Target(e.OriginalSource as DependencyObject);
            var create = e.ClickCount == 2 && target is (MonthClickTarget.Date or MonthClickTarget.Background);
            if ((!create && target != MonthClickTarget.Date) || !cell.CaptureMouse()) return;
            doubleClick = create;
            if (doubleClick) monthDayNavigation.Stop();
            e.Handled = true;
        };
        cell.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!cell.IsMouseCaptured) return;
            var target = Target(cell.InputHitTest(e.GetPosition(cell)) as DependencyObject);
            cell.ReleaseMouseCapture();
            e.Handled = true;
            if (doubleClick && target is (MonthClickTarget.Date or MonthClickTarget.Background))
                entryActions.OpenCreationMenu(day, task => _ = CreateFromCalendarAsync(task, day));
            else if (!doubleClick && target == MonthClickTarget.Date)
            {
                monthDayNavigation.Stop();
                monthDayNavigation.Tag = day;
                monthDayNavigation.Start();
            }
        };

        MonthClickTarget Target(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element == date) return MonthClickTarget.Date;
                if (element == cell) return MonthClickTarget.Background;
                if (element is ButtonBase) return MonthClickTarget.Item;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
            return MonthClickTarget.Outside;
        }
    }
}
