using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static ToDoCal.Localization;
using static ToDoCal.Ui;

namespace ToDoCal;

internal sealed class ProjectHoursWindow : Window
{
    private readonly AppState state;
    private readonly TextBlock caption = Text("", 18, Ink, true);
    private readonly TextBlock total = Text("", 26, Ink, true);
    private readonly TextBlock status = Wrap("", 12, Muted);
    private readonly StackPanel rows = Stack();
    private readonly StackPanel periods = Row();
    private DateTime focusDate;
    private AgendaView period;
    private CancellationTokenSource? request;

    public ProjectHoursWindow(Window owner, AppState state, DateTime date, AgendaView initial)
    {
        this.state = state;
        focusDate = date.Date;
        period = initial is AgendaView.Day or AgendaView.Month ? initial : AgendaView.Week;
        Owner = owner;
        Title = Translate("ProjectWorkload");
        Width = 530;
        Height = 510;
        MaxHeight = SystemParameters.WorkArea.Height - 28;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));

        var navigation = Columns(GridLength.Auto, Fill, GridLength.Auto);
        Put(navigation, Button("‹", () => Step(-1), Surface, hint: Translate("PreviousPeriod"), stroke: Line), 0);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        Put(navigation, caption, 1);
        Put(navigation, Button("›", () => Step(1), Surface, hint: Translate("NextPeriod"), stroke: Line), 2);
        var heading = Stack(Text(Title, 23, Ink, true), periods, navigation,
            Wrap(Translate("ProjectWorkloadExplanation"), 12, Muted), Text(Translate("TotalPlannedTime"), 12, Muted), total, status);
        periods.Margin = new(0, 12, 0, 8);
        navigation.Margin = new(0, 0, 0, 12);
        total.Margin = new(0, 3, 0, 9);
        status.Margin = new(0, 0, 0, 6);
        var layout = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var close = Button(Translate("Close"), Close, Surface, stroke: Line);
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(close, Dock.Bottom);
        layout.Children.Add(close);
        layout.Children.Add(Scroll(rows));
        Content = Box(layout, Backdrop, padding: new(18));
        Loaded += async (_, _) => await RefreshAsync();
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

    private async Task RefreshAsync()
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
        total.Text = "…";
        status.Text = Translate("LoadingTasks");
        status.Foreground = Brush(Muted);
        try
        {
            var result = await state.LoadProjectHoursAsync(range, current.Token);
            if (request != current || current.IsCancellationRequested) return;
            var duration = TimeSpan.FromTicks(result.Projects.Sum(project => project.Duration.Ticks));
            total.Text = Format(duration);
            status.Text = result.Warning ?? (result.Projects.Count == 0 ? Translate("NoProjectHours") : "");
            status.Foreground = Brush(result.Warning is null ? Muted : Danger);
            foreach (var project in result.Projects)
            {
                var heading = Columns(Fill, GridLength.Auto);
                Put(heading, Text(project.Name, 14, Ink, true), 0);
                Put(heading, Text(Format(project.Duration), 13, Ink, true), 1);
                var fraction = project.Duration.TotalMinutes / duration.TotalMinutes;
                var bar = Columns(new GridLength(fraction, GridUnitType.Star), new GridLength(1 - fraction, GridUnitType.Star));
                bar.Height = 6;
                bar.Margin = new(0, 7, 0, 0);
                Put(bar, Box(background: state.TaskProjectColor(project.ProjectId), radius: 3), 0);
                Put(bar, Box(background: Line, radius: 3), 1);
                var card = Box(Stack(heading, bar), Surface, 6, new(9), Line);
                card.Margin = new(0, 0, 0, 7);
                rows.Children.Add(card);
            }
        }
        catch (Exception ex) when (!current.IsCancellationRequested)
        {
            status.Text = Api.UserError(ex);
            status.Foreground = Brush(Danger);
            total.Text = "—";
        }
        catch (Exception) when (current.IsCancellationRequested) { }
        finally { if (request == current) request = null; }
    }

    private static string Format(TimeSpan value) => $"{(int)value.TotalHours} h {value.Minutes:D2} min";
}
