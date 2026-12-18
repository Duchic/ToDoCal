using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static ToDoCal.Localization;
using static ToDoCal.Ui;

namespace ToDoCal;

internal sealed class ProjectHoursWindow : Window
{
    private readonly AppState state;
    private readonly TextBlock caption = Text("", 18, Ink, true);
    private readonly TextBlock status = Wrap("", 12, Muted);
    private readonly StackPanel rows = Stack();
    private readonly StackPanel periods = Row();
    private DateTime focusDate;
    private AgendaView period;
    private CancellationTokenSource? request;
    private Task? activeRefresh;

    public ProjectHoursWindow(Window owner, AppState state, DateTime date, AgendaView initial)
    {
        this.state = state;
        focusDate = date.Date;
        period = initial is AgendaView.Day or AgendaView.Month ? initial : AgendaView.Week;
        Owner = owner;
        Title = Translate("TodoistStatistics");
        Width = Math.Min(960, SystemParameters.WorkArea.Width - 28);
        Height = Math.Min(800, SystemParameters.WorkArea.Height - 28);
        MinWidth = Math.Min(650, Width);
        MinHeight = Math.Min(460, Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));

        var title = Columns(Fill, GridLength.Auto);
        Put(title, Text(Title, 24, Ink, true), 0);
        Put(title, Button("↻", () => _ = RefreshAsync(refreshTasks: true), Surface, hint: Translate("RefreshShortcut"), stroke: Line), 1);
        var navigation = Columns(GridLength.Auto, GridLength.Auto, Fill, GridLength.Auto);
        Put(navigation, Button("‹", () => Step(-1), Surface, hint: Translate("PreviousPeriod"), stroke: Line), 0);
        var today = Button(Translate("Today"), () => { focusDate = DateTime.Today; _ = RefreshAsync(); }, Surface, stroke: Line);
        today.Margin = new(6, 0, 0, 0);
        Put(navigation, today, 1);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        Put(navigation, caption, 2);
        Put(navigation, Button("›", () => Step(1), Surface, hint: Translate("NextPeriod"), stroke: Line), 3);
        var heading = Stack(title, periods, navigation, Wrap(Translate("StatisticsScope"), 12, Muted), status);
        periods.Margin = new(0, 14, 0, 8);
        navigation.Margin = new(0, 0, 0, 10);
        status.Margin = new(0, 8, 0, 6);
        var layout = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var close = Button(Translate("Close"), Close, Surface, stroke: Line);
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new(0, 7, 0, 0);
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(Scroll(rows));
        Content = Box(layout, Backdrop, padding: new(18));
        Loaded += async (_, _) => await RefreshAsync(refreshTasks: true);
        Closed += (_, _) => request?.Cancel();
    }

    private DayRange Range => period switch
    {
        AgendaView.Day => new(focusDate, 1),
        AgendaView.Month => new(Agenda.MonthStart(focusDate), DateTime.DaysInMonth(focusDate.Year, focusDate.Month)),
        _ => new(Agenda.WeekStart(focusDate), 7)
    };

    private void Step(int direction)
    {
        focusDate = period switch
        {
            AgendaView.Day => focusDate.AddDays(direction),
            AgendaView.Month => focusDate.AddMonths(direction),
            _ => focusDate.AddDays(7 * direction)
        };
        _ = RefreshAsync();
    }

    private async Task RefreshAsync(bool refreshTasks = false)
    {
        request?.Cancel();
        using var current = new CancellationTokenSource();
        request = current;
        var range = Range;
        caption.Text = period == AgendaView.Month ? Agenda.Capital(Agenda.Date(range.Start, "MMMM yyyy")) :
            range.Length == 1 ? Agenda.Date(range.Start, Translate("FullWeekdayDateFormat")) :
            $"{Agenda.Date(range.Start, Translate("NumericDateFormat"))} – {Agenda.Date(range.End.AddDays(-1), Translate("NumericDateFormat"))}";
        periods.Children.Clear();
        foreach (var (value, label) in new[] { (AgendaView.Day, "DayView"), (AgendaView.Week, "WeekView"), (AgendaView.Month, "MonthView") })
        {
            var button = Button(Translate(label), () => { period = value; _ = RefreshAsync(); },
                period == value ? AccentFill : Surface, period == value ? OnAccent : Ink, height: 28);
            button.Margin = new(0, 0, 5, 0);
            periods.Children.Add(button);
        }
        rows.Children.Clear();
        SetStatus(Translate("LoadingTasks"), false);
        try
        {
            if (refreshTasks) activeRefresh = state.ReloadTasksAsync();
            if (activeRefresh is { } reload) await reload;
            if (request != current || current.IsCancellationRequested) return;
            var result = await state.LoadTodoistStatisticsAsync(range, current.Token);
            if (request != current || current.IsCancellationRequested) return;
            SetStatus(result.Warning, result.Warning is not null);
            rows.Children.Add(Summary(result));
            rows.Children.Add(CompletionChart(result));
            rows.Children.Add(ProjectTable(result));
            rows.Children.Add(PriorityChart(result));
        }
        catch (Exception ex) when (!current.IsCancellationRequested) { SetStatus(Api.UserError(ex), true); }
        catch (Exception) when (current.IsCancellationRequested) { }
        finally { if (request == current) request = null; }
    }

    private void SetStatus(string? message, bool error)
    {
        status.Text = message ?? "";
        status.Foreground = Brush(error ? Danger : Muted);
        status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static UIElement Summary(TodoistStatistics result)
    {
        var cards = new UniformGrid { Columns = 4 };
        cards.Children.Add(Metric("StatisticsCompleted", Number(result.Completed), Accent));
        cards.Children.Add(Metric("StatisticsActive", Number(result.Active), Ink));
        cards.Children.Add(Metric("StatisticsOverdue", Number(result.Overdue), result.Overdue > 0 ? Danger : Ink));
        cards.Children.Add(Metric("StatisticsUnscheduled", Number(result.Unscheduled), Ink));
        cards.Children.Add(Metric("StatisticsDueToday", Number(result.DueToday), Ink));
        cards.Children.Add(Metric("StatisticsOverdueDeadlines", Number(result.OverdueDeadlines), result.OverdueDeadlines > 0 ? Danger : Ink));
        cards.Children.Add(Metric("StatisticsScheduledPeriod", Number(result.ScheduledInPeriod), Ink));
        cards.Children.Add(Metric("TotalPlannedTime", Format(result.PlannedTime), Accent));
        cards.SizeChanged += (_, e) => { if (e.WidthChanged) cards.Columns = e.NewSize.Width >= 700 ? 4 : 2; };
        return cards;
    }

    private static Border Metric(string label, string value, string color)
    {
        var name = Wrap(Translate(label), 12, Muted, true);
        name.MinHeight = 26;
        var count = Text(value, 25, color, true);
        var card = Box(Stack(name, count), Surface, 8, new(10), Line);
        card.Margin = new(0, 0, 8, 8);
        return card;
    }

    private static Border CompletionChart(TodoistStatistics result)
    {
        var content = Stack(Text(Translate("CompletionTrend"), 16, Ink, true));
        var chart = new UniformGrid { Columns = Math.Max(1, result.Daily.Count), Margin = new(0, 12, 0, 8) };
        var maximum = Math.Max(1, result.Daily.Max(day => day.Count));
        foreach (var day in result.Daily)
        {
            var column = new Grid { Height = 122, Margin = new(2, 0, 2, 0) };
            column.RowDefinitions.Add(new RowDefinition { Height = Fill });
            column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var mark = Box(background: day.Count == 0 ? Line : AccentFill, radius: 3);
            mark.Height = Math.Max(2, 80d * day.Count / maximum);
            mark.MaxWidth = 34;
            var value = Text(day.Count == 0 ? "" : Number(day.Count), 11, Ink, true);
            value.HorizontalAlignment = HorizontalAlignment.Center;
            var bar = Stack(value, mark);
            bar.VerticalAlignment = VerticalAlignment.Bottom;
            Put(column, bar, 0);
            var label = Text(day.Day.Day.ToString(Culture), 10, Muted);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new(0, 5, 0, 0);
            Put(column, label, 0, 1);
            var description = $"{Agenda.Date(day.Day, Translate("FullWeekdayDateFormat"))} · {Translate("StatisticsCompleted")}: {Number(day.Count)}";
            column.ToolTip = description;
            AutomationProperties.SetName(column, description);
            chart.Children.Add(column);
        }
        content.Children.Add(chart);
        content.Children.Add(Wrap(Translate("StatisticsHistoryNote"), 11, Muted));
        return Section(content);
    }

    private Border ProjectTable(TodoistStatistics result)
    {
        var content = Stack(Text(Translate("StatisticsByProject"), 16, Ink, true));
        var headers = TableColumns();
        var labels = new[] { "Project", "StatisticsActive", "StatisticsCompletedShort", "StatisticsOverdue", "StatisticsUnscheduled", "TotalPlannedTime" };
        for (var index = 0; index < labels.Length; index++)
        {
            var label = Wrap(Translate(labels[index]), 11, Muted, true);
            if (index > 0) label.TextAlignment = TextAlignment.Center;
            Put(headers, label, index);
        }
        headers.Margin = new(0, 12, 0, 5);
        content.Children.Add(headers);
        foreach (var project in result.Projects)
        {
            content.Children.Add(Rule());
            var row = TableColumns();
            row.Margin = new(0, 8, 0, 8);
            var color = state.TaskProjectColor(project.ProjectId);
            var mark = Box(background: color, radius: 4);
            mark.Width = mark.Height = 8;
            mark.Margin = new(0, 0, 7, 0);
            var name = Columns(GridLength.Auto, Fill);
            Put(name, mark, 0);
            Put(name, Wrap(project.Name, 13, Ink, true), 1);
            Put(row, name, 0);
            var values = new[] { Number(project.Active), Number(project.Completed), Number(project.Overdue),
                Number(project.Unscheduled), Format(project.PlannedTime) };
            for (var index = 0; index < values.Length; index++)
            {
                var value = Text(values[index], 12, index == 2 && project.Overdue > 0 ? Danger : Ink);
                value.TextAlignment = TextAlignment.Center;
                if (index == values.Length - 1 && result.PlannedTime > TimeSpan.Zero)
                {
                    var fraction = project.PlannedTime.TotalMinutes / result.PlannedTime.TotalMinutes;
                    var bar = Columns(new GridLength(fraction, GridUnitType.Star), new GridLength(1 - fraction, GridUnitType.Star));
                    bar.Height = 4;
                    bar.Margin = new(8, 4, 8, 0);
                    Put(bar, Box(background: color, radius: 2), 0);
                    Put(bar, Box(background: Line, radius: 2), 1);
                    Put(row, Stack(value, bar), index + 1);
                }
                else Put(row, value, index + 1);
            }
            content.Children.Add(row);
        }
        if (result.Projects.Count == 0)
        {
            var empty = Wrap(Translate("NoStatisticsProjects"), 12, Muted);
            empty.Margin = new(0, 8, 0, 0);
            content.Children.Add(empty);
        }
        return Section(content);

        static Grid TableColumns() => Columns(new(2.2, GridUnitType.Star), new(1, GridUnitType.Star),
            new(1, GridUnitType.Star), new(1, GridUnitType.Star), new(1.1, GridUnitType.Star), new(1.35, GridUnitType.Star));
    }

    private static Border PriorityChart(TodoistStatistics result)
    {
        var content = Stack(Text(Translate("StatisticsPriorityTitle"), 16, Ink, true));
        for (var index = 0; index < result.Priorities.Count; index++)
        {
            var count = result.Priorities[index];
            var fraction = result.Active == 0 ? 0 : (double)count / result.Active;
            var row = Columns(new GridLength(46), Fill, new GridLength(50));
            row.Margin = new(0, 12, 0, 0);
            Put(row, Text($"P{index + 1}", 13, Priority(4 - index).Text, true), 0);
            var bar = Columns(new GridLength(fraction, GridUnitType.Star), new GridLength(1 - fraction, GridUnitType.Star));
            bar.Height = 7;
            bar.Margin = new(0, 0, 10, 0);
            Put(bar, Box(background: Priority(4 - index).Text, radius: 3), 0);
            Put(bar, Box(background: Line, radius: 3), 1);
            Put(row, bar, 1);
            Put(row, Text(Number(count), 13, Ink, true), 2);
            content.Children.Add(row);
        }
        return Section(content);
    }

    private static Border Section(UIElement content)
    {
        var section = Box(content, Surface, 8, new(14), Line);
        section.Margin = new(0, 0, 8, 8);
        return section;
    }

    private static string Number(int value) => value.ToString("N0", Culture);
    private static string Format(TimeSpan value) => $"{(int)value.TotalHours} h {value.Minutes:D2} min";
}
