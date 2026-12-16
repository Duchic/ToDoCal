using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static ToDoCal.Ui;

using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed class SearchWindow : Window
{
    private const int ResultLimit = 100;
    private const CompareOptions MatchOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
    private static readonly CompareInfo Comparison = CultureInfo.InvariantCulture.CompareInfo;
    private static StringComparer TitleOrder => StringComparer.Create(Localization.Culture, true);
    private readonly AppState state;
    private readonly CalendarFeed feed;
    private readonly EntryActions entryActions;
    private readonly Entry[] currentEvents;
    private readonly TextBox query;
    private readonly ListBox results;
    private readonly TextBlock period = Text("", 12, Muted);
    private readonly TextBlock status = Wrap("", 12, Muted);
    private readonly Button open;
    private readonly Button goTo;
    private DayRange range;
    private DayRange? requestedRange;

    public Entry? Result { get; private set; }
    public bool GoToDay { get; private set; }

    public SearchWindow(Window owner, AppState state, DateTime focusDate, IEnumerable<Entry> events)
    {
        this.state = state;
        entryActions = new(this, state);
        currentEvents = events.ToArray();
        feed = new(state, UpdateResults);
        Owner = owner;
        Title = Translate("SearchTitle");
        Width = 620;
        Height = 535;
        MinWidth = 480;
        MinHeight = 365;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent." +
                (state.Preferences.UsesDarkControls ? "Dark" : "Light") + ".xaml")
        });

        query = new TextBox
        {
            FontSize = 17, MinHeight = 38, Padding = new(8, 4, 8, 4), Margin = new(0, 5, 0, 8),
            Background = Brush(Surface), Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };
        AutomationProperties.SetName(query, Translate("SearchHint"));
        results = new ListBox
        {
            Background = Brush(Surface), BorderBrush = Brush(Line), Padding = new(4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(results, Translate("SearchResults"));
        open = Button(Translate("OpenDetails"), () => Accept(false), AccentFill, OnAccent);
        goTo = Button(Translate("GoToDay"), () => Accept(true), Surface, stroke: Line);
        open.IsEnabled = goTo.IsEnabled = false;
        goTo.Margin = new(7, 0, 0, 0);
        var actions = Row(open, goTo);
        actions.Margin = new(0, 9, 0, 0);
        status.Margin = new(0, 8, 0, 0);
        status.Visibility = Visibility.Collapsed;

        var header = Stack(Text(Translate("SearchHint"), 14, Ink, true), query);
        if (state.HasGoogle || state.Demo)
        {
            var scope = Columns(Fill, GridLength.Auto, GridLength.Auto);
            scope.Margin = new(0, 0, 0, 8);
            Put(scope, period, 0);
            Put(scope, Button("‹", () => ChangePeriod(-12), Backdrop, Ink, Translate("PreviousGoogleCalendarPeriod"),
                26, new(8, 0, 8, 0), 16), 1);
            Put(scope, Button("›", () => ChangePeriod(12), Backdrop, Ink, Translate("NextGoogleCalendarPeriod"),
                26, new(8, 0, 8, 0), 16), 2);
            header.Children.Add(scope);
        }
        var footer = Stack(status, actions);
        var layout = new DockPanel { Margin = new(18) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(footer);
        layout.Children.Add(results);
        Content = layout;
        SetPeriod(Agenda.MonthStart(focusDate).AddMonths(-6));

        query.TextChanged += (_, _) =>
        {
            results.SelectedIndex = -1;
            UpdateResults();
            LoadCalendar();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
            if (e.Key == Key.Enter && (query.IsKeyboardFocusWithin || results.IsKeyboardFocusWithin))
            {
                e.Handled = true;
                Accept(false);
            }
            if (query.IsKeyboardFocusWithin && e.Key is Key.Up or Key.Down && results.Items.Count > 0)
            {
                var step = e.Key == Key.Up ? -1 : 1;
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + step, 0, results.Items.Count - 1);
                results.ScrollIntoView(results.SelectedItem);
                e.Handled = true;
            }
        };
        results.SelectionChanged += (_, _) =>
        {
            var item = SelectedEntry;
            open.IsEnabled = item is not null;
            goTo.IsEnabled = item?.Start is not null;
        };
        results.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(results, source) is ListBoxItem) Accept(false);
        };
        Loaded += (_, _) => query.Focus();
        state.Changed += UpdateResults;
        state.EventSaved += feed.ApplyChange;
        Closed += (_, _) =>
        {
            feed.Cancel();
            state.Changed -= UpdateResults;
            state.EventSaved -= feed.ApplyChange;
        };
    }

    private Entry? SelectedEntry => (results.SelectedItem as ListBoxItem)?.Tag as Entry;

    private void Accept(bool goToDay)
    {
        if (SelectedEntry is not { } item || goToDay && item.Start is null) return;
        Result = item;
        GoToDay = goToDay;
        DialogResult = true;
    }

    private void SetPeriod(DateTime first)
    {
        range = new(first, (first.AddMonths(12) - first).Days);
        period.Text = Translate("GoogleCalendarDateRange", Agenda.Date(first, "MMM yyyy"), Agenda.Date(range.End.AddDays(-1), "MMM yyyy"));
    }

    private void ChangePeriod(int months)
    {
        SetPeriod(range.Start.AddMonths(months));
        UpdateResults();
        LoadCalendar();
    }

    private void LoadCalendar()
    {
        if (state.Calendar is null || requestedRange == range || string.IsNullOrWhiteSpace(query.Text)) return;
        requestedRange = range;
        _ = feed.LoadAsync(range);
    }

    private void UpdateResults()
    {
        var terms = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var selected = SelectedEntry;
        results.Items.Clear();
        if (terms.Length == 0)
        {
            status.Visibility = Visibility.Collapsed;
            return;
        }

        var calendarReady = requestedRange == range && !feed.Loading && feed.Error is null;
        var events = calendarReady ? feed.Events : currentEvents.Where(item => AppState.InRange(item, range));
        var today = DateTime.Today;
        var matches = state.SearchableEntries(range, events)
            .Where(item => terms.All(term => Comparison.IndexOf(item.Title, term, MatchOptions) >= 0))
            .OrderBy(item => !Comparison.IsPrefix(item.Title, terms[0], MatchOptions))
            .ThenBy(item => item.Start is { } start ? Math.Abs((start.Date - today).Days) : 0)
            .ThenBy(item => item.Title, TitleOrder)
            .Take(ResultLimit + 1).ToArray();

        foreach (var item in matches.Take(ResultLimit))
        {
            var source = item.IsTask ? "Todoist" : Translate("GoogleCalendar");
            var schedule = item.Start is { } start
                ? $"{Agenda.Date(start, Translate("NumericDateFormat"))} · {Agenda.Time(item, start.Date)}"
                : Translate("NoDate");
            var caption = $"{source} · {item.Source} · {schedule}";
            var row = new ListBoxItem
            {
                Content = Stack(Text(item.Title, 14, Ink, true), Text(caption, 12, Muted)),
                Tag = item, ToolTip = item.Title + "\n" + caption, Padding = new(9, 5, 9, 5),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(row, item.Title + ", " + caption);
            entryActions.Attach(row, item);
            results.Items.Add(row);
            if (selected is not null && item.Id == selected.Id && item.IsTask == selected.IsTask)
                results.SelectedItem = row;
        }
        if (results.SelectedIndex < 0 && results.Items.Count > 0) results.SelectedIndex = 0;
        if (results.SelectedItem is { } active) results.ScrollIntoView(active);

        var messages = new List<string>();
        if (feed.Loading || state.LoadingTasks) messages.Add(Translate("LoadingAgenda"));
        if (requestedRange == range && feed.Error is { } calendarError) messages.Add(Translate("GoogleCalendarErrorPrefix") + calendarError);
        if (state.TodoistError is { } tasksError) messages.Add("Todoist · " + tasksError);
        if (state.ActionError is { } actionError) messages.Add(actionError);
        if (matches.Length > ResultLimit) messages.Add(Translate("SearchResultsTruncated", ResultLimit));
        if (matches.Length == 0 && messages.Count == 0) messages.Add(Translate("NoSearchResults"));
        status.Text = string.Join("\n", messages);
        status.Visibility = messages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
