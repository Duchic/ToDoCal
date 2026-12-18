using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static ToDoCal.Ui;

using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed class EntryEditor : Window
{
    private readonly AppState state;
    private readonly Entry? original;
    private readonly Entry? template;
    private readonly bool task;
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly TextBox title;
    private readonly TextBox notes;
    private readonly TextBox location;
    private readonly TextBox startTime;
    private readonly TextBox endTime;
    private readonly TextBox duration;
    private readonly DatePicker startDay;
    private readonly DatePicker endDay;
    private readonly CheckBox allDay;
    private readonly CheckBox noDate;
    private readonly ComboBox group;
    private readonly ComboBox priority;
    private readonly ComboBox section;
    private readonly TextBox labels;
    private readonly DatePicker deadline;
    private readonly TextBox recurrence;
    private bool invalidDeadline;
    private readonly TextBlock durationLabel = Text("", 12, Muted, true);
    private readonly TextBlock error = Wrap("", 13, Danger);
    private readonly StackPanel inputs;
    private readonly Button save;
    private readonly Button close;
    private bool saving;

    public EntryEditor(Window owner, AppState state, bool task, DateTime focusDate, Entry? original,
        IReadOnlyList<AgendaGroup> groups, TimelineSlot? slot = null, Entry? template = null)
    {
        this.state = state;
        this.original = original;
        this.template = template;
        this.task = task;
        Owner = owner;
        Title = template is not null ? Translate(task ? "DuplicateTask" : "DuplicateEvent") :
            original is null ? task ? Translate("NewTask") : Translate("NewEvent") : task ? Translate("EditTask") : Translate("EditEvent");
        Width = 505;
        MaxHeight = SystemParameters.WorkArea.Height - 28;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        var theme = state.Preferences.UsesDarkControls ? "Dark" : "Light";
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{theme}.xaml")
        });

        var source = original ?? template;
        var start = source?.Start ?? slot?.Start ?? focusDate.Date.AddHours(9);
        var end = source?.End ?? slot?.End ?? start.AddMinutes(task && slot is not null ? state.Preferences.TaskDurationMinutes : 60);
        var hasAllDay = source?.AllDay ?? (task && slot is null);
        title = Input(source?.Title ?? "");
        notes = Input(source?.Notes ?? "");
        notes.AcceptsReturn = true;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        notes.Height = 88;
        location = Input(source?.Location ?? "");
        startDay = DateInput(start);
        endDay = DateInput(hasAllDay && !task ? end.AddDays(-1) : end);
        startTime = Input(Agenda.Date(start, "HH:mm"));
        endTime = Input(Agenda.Date(end, "HH:mm"));
        var plannedDuration = slot is not null ? end - start : source?.End - source?.Start;
        duration = Input(plannedDuration is { } span
            ? (hasAllDay ? (int)span.TotalDays : (int)span.TotalMinutes).ToString(CultureInfo.InvariantCulture) : "");
        allDay = Choice(task ? Translate("NoSpecificTime") : Translate("AllDay"), hasAllDay);
        noDate = Choice(Translate("NoDate"), task && source is { Start: null });
        group = new ComboBox
        {
            ItemsSource = groups, FontSize = 14, MinHeight = 32, IsEnabled = original is null,
            Foreground = Brush(Ink), Background = Brush(Surface), BorderBrush = Brush(Line)
        };
        group.ItemTemplate = ChoiceTemplate();
        group.SelectedItem = groups.FirstOrDefault(x => x.Id == source?.GroupId)
            ?? groups.FirstOrDefault(x => x.Primary && state.IsVisible(x, task))
            ?? groups.FirstOrDefault(x => state.IsVisible(x, task)) ?? groups.FirstOrDefault();
        priority = new ComboBox
        {
            ItemsSource = new[] { Translate("PriorityHighest"), Translate("PriorityHigh"), Translate("PriorityMedium"), Translate("PriorityNormal") },
            SelectedIndex = 4 - (source?.Priority ?? 1), FontSize = 14, MinHeight = 32,
            Foreground = Brush(Ink), Background = Brush(Surface), BorderBrush = Brush(Line)
        };
        priority.ItemTemplate = ChoiceTemplate();
        section = new ComboBox { MinHeight = 32, FontSize = 14, IsEnabled = false };
        labels = Input(string.Join(", ", source?.Labels ?? []));
        deadline = DateInput(start);
        deadline.SelectedDate = source?.Deadline;
        deadline.DateValidationError += (_, e) => { invalidDeadline = true; e.ThrowException = false; };
        deadline.SelectedDateChanged += (_, _) => invalidDeadline = false;
        recurrence = Input(source?.RecurrenceRule ?? "");

        inputs = Stack(Field(Translate("Name"), title), Field(task ? Translate("TodoistProject") : Translate("GoogleCalendarField"), group));
        if (task)
        {
            inputs.Children.Add(Field(Translate("Section"), section));
            if (original?.ParentId is not null) inputs.Children.Add(Wrap(Translate("SubtaskSectionHint"), 11, Muted));
            inputs.Children.Add(Field(Translate("TaskLabelsField"), labels));
        }
        if (original?.Recurring == true)
        {
            var hint = Wrap(Translate("RescheduleThisOccurrence"), 12, Muted);
            hint.Margin = new(0, 7, 0, 0);
            inputs.Children.Add(hint);
        }
        var toggles = task ? Row(noDate, allDay) : Row(allDay);
        toggles.Margin = new(0, 12, 0, 0);
        inputs.Children.Add(toggles);
        var startFields = Pair(Field(task ? Translate("ScheduledDate") : Translate("Start"), startDay), Field(Translate("Time"), startTime));
        inputs.Children.Add(startFields);
        var endFields = Pair(Field(Translate("End"), endDay), Field(Translate("EndTime"), endTime));
        if (task)
        {
            var durationField = Stack(durationLabel, duration);
            durationField.Margin = new(0, 8, 0, 0);
            durationLabel.Margin = new(0, 0, 0, 4);
            inputs.Children.Add(Pair(Field(Translate("Priority"), priority), durationField));
            inputs.Children.Add(Pair(Field(Translate("Deadline"), deadline), Field(Translate("RepeatRule"), recurrence)));
            inputs.Children.Add(Wrap(Translate("RepeatRuleHint"), 11, Muted));
            LoadSections(source);
        }
        else
        {
            inputs.Children.Add(endFields);
            inputs.Children.Add(Field(Translate("Location"), location));
        }
        inputs.Children.Add(Field(Translate("Description"), notes));
        error.Margin = new(0, 10, 0, 0);
        error.Visibility = Visibility.Collapsed;
        save = Button(Translate("Save"), () => Save(), AccentFill, OnAccent);
        save.IsDefault = true;
        close = Button(Translate("Cancel"), Close, Surface, stroke: Line);
        close.IsCancel = true;
        close.Margin = new(7, 0, 0, 0);
        var buttons = Row(save, close);
        buttons.Margin = new(0, 12, 0, 0);
        Content = Scroll(Box(Stack(Text(Title, 23, Ink, true), inputs, error, buttons), Backdrop, padding: new(19)));
        Loaded += (_, _) => title.Focus();
        Closing += (_, e) => { if (saving) e.Cancel = true; };

        allDay.Checked += (_, _) => UpdateFields();
        allDay.Unchecked += (_, _) => UpdateFields();
        noDate.Checked += (_, _) => UpdateFields();
        noDate.Unchecked += (_, _) => UpdateFields();
        startDay.SelectedDateChanged += (_, e) =>
        {
            if (!task && startDay.SelectedDate is { } date && endDay.SelectedDate is { } last &&
                e.RemovedItems.Count > 0 && e.RemovedItems[0] is DateTime before)
                endDay.SelectedDate = last.AddDays((date - before).Days);
        };
        UpdateFields();

        void UpdateFields()
        {
            var undated = noDate.IsChecked == true;
            var wholeDay = allDay.IsChecked == true;
            allDay.IsEnabled = !undated;
            startFields.Visibility = undated ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)startFields.Children[1]).Visibility = wholeDay ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)endFields.Children[1]).Visibility = wholeDay ? Visibility.Collapsed : Visibility.Visible;
            duration.IsEnabled = !undated;
            recurrence.IsEnabled = !undated;
            noDate.IsEnabled = !task || string.IsNullOrWhiteSpace(recurrence.Text);
            var label = wholeDay ? Translate("DurationDays") : Translate("DurationMinutes");
            if (durationLabel.Text.Length > 0 && durationLabel.Text != label) duration.Clear();
            durationLabel.Text = label;
            AutomationProperties.SetName(duration, label);
        }
    }

    private void LoadSections(Entry? source)
    {
        IReadOnlyList<TodoistSection> available = [];
        // The lifetime starts when the dialog is shown; the request is cancelled when it closes.
        var request = new CancellationTokenSource();
        var selectedProject = source?.GroupId;
        var selectedSection = source?.SectionId;

        void Populate()
        {
            section.Items.Clear();
            section.Items.Add(new ComboBoxItem { Content = Translate("NoSection") });
            section.SelectedIndex = 0;
            if (group.SelectedItem is not AgendaGroup target) return;
            var choices = available.Where(x => x.ProjectId == target.Id).ToList();
            if (target.Id == selectedProject && selectedSection is { } id && choices.All(x => x.Id != id))
                choices.Add(new(id, target.Id, Translate("CurrentSection")));
            foreach (var choice in choices)
            {
                var row = new ComboBoxItem { Content = choice.Name, Tag = choice.Id };
                section.Items.Add(row);
                if (target.Id == selectedProject && choice.Id == selectedSection) section.SelectedItem = row;
            }
        }

        Populate();
        group.SelectionChanged += (_, _) => Populate();
        Closed += (_, _) => { request.Cancel(); request.Dispose(); };
        Loaded += async (_, _) =>
        {
            try { available = await state.TaskSectionsAsync(request.Token); }
            catch (Exception) when (!request.IsCancellationRequested)
            {
                section.ToolTip = Translate("SectionsUnavailable");
            }
            catch (Exception) when (request.IsCancellationRequested) { return; }
            if (request.IsCancellationRequested) return;
            Populate();
            section.IsEnabled = true;
        };
        recurrence.TextChanged += (_, _) =>
        {
            noDate.IsEnabled = string.IsNullOrWhiteSpace(recurrence.Text);
        };
    }

    private async void Save()
    {
        if (saving) return;
        Entry draft;
        try { draft = Read(); }
        catch (InvalidOperationException ex) { ShowError(ex.Message); return; }
        saving = true;
        error.Visibility = Visibility.Collapsed;
        inputs.IsEnabled = save.IsEnabled = close.IsEnabled = false;
        var problem = await state.SaveAsync(draft, original);
        saving = false;
        if (problem is null) { DialogResult = true; return; }
        inputs.IsEnabled = save.IsEnabled = close.IsEnabled = true;
        ShowError(problem);
    }

    private Entry Read()
    {
        if (string.IsNullOrWhiteSpace(title.Text))
            throw new InvalidOperationException(Translate("EnterName"));
        if (group.SelectedItem is not AgendaGroup target)
            throw new InvalidOperationException(Translate("ChooseSource"));
        var undated = noDate.IsChecked == true;
        var wholeDay = !undated && allDay.IsChecked == true;
        if (task && (invalidDeadline || deadline.SelectedDate is { Year: < 1900 or > 9998 }))
            throw new InvalidOperationException(Translate("EnterValidDate"));
        var repeat = task ? recurrence.Text.Trim() : "";
        if (repeat.Length > 0 && undated) throw new InvalidOperationException(Translate("RecurringTaskRequiresDate"));
        DateTime? start = null;
        DateTime? end = null;
        if (!undated)
        {
            start = Combine(startDay, startTime, wholeDay);
            if (!task)
            {
                end = Combine(endDay, endTime, wholeDay);
                if (wholeDay) end = end.Value.AddDays(1);
                if (end <= start) throw new InvalidOperationException(Translate("EventEndBeforeStart"));
            }
            else if (!string.IsNullOrWhiteSpace(duration.Text))
            {
                if (!int.TryParse(duration.Text, out var length) || length < 1 ||
                    length > (wholeDay ? 365 : 525600))
                    throw new InvalidOperationException(Translate("EnterDurationUpToYear"));
                end = wholeDay ? start.Value.AddDays(length) : start.Value.AddMinutes(length);
            }
        }
        var draft = original ?? new Entry(id, "", target.Name, null, null);
        var selectedSection = task ? (section.SelectedItem as ComboBoxItem)?.Tag as string : null;
        return draft with
        {
            Title = title.Text.Trim(), Notes = notes.Text, Source = target.Name, GroupId = target.Id,
            Location = task ? null : location.Text.Trim(), Start = start, End = end,
            Priority = task ? 4 - priority.SelectedIndex : 0, AllDay = wholeDay,
            Color = task ? null : target.Color ?? draft.Color,
            SectionId = task ? selectedSection : null,
            ParentId = task && selectedSection == original?.SectionId ? original?.ParentId : null,
            Labels = task ? labels.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal).ToArray() : null,
            Deadline = task ? deadline.SelectedDate?.Date : null,
            Recurring = task ? repeat.Length > 0 || original is { Recurring: true, RecurrenceRule: null } : draft.Recurring,
            RecurrenceRule = repeat.Length > 0 ? repeat : null,
            RecurrenceLanguage = repeat.Length > 0 ? repeat == (original ?? template)?.RecurrenceRule
                ? (original ?? template)?.RecurrenceLanguage ?? "en" : "en" : null
        };
    }

    private static DateTime Combine(DatePicker day, TextBox time, bool wholeDay)
    {
        if (day.SelectedDate is not { Year: >= 1900 and <= 9998 } date)
            throw new InvalidOperationException(Translate("EnterValidDate"));
        if (wholeDay) return date.Date;
        if (!TimeOnly.TryParseExact(time.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var clock))
            throw new InvalidOperationException(Translate("EnterTimeExample"));
        return date.Date.Add(clock.ToTimeSpan());
    }

    private void ShowError(string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }

    private static TextBox Input(string value) => new()
    {
        Text = value, MinHeight = 31, Padding = new(6, 4, 6, 4), FontSize = 14,
        Background = Brush(Surface), Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
    };

    private static DatePicker DateInput(DateTime date) => new()
    {
        SelectedDate = date, FirstDayOfWeek = DayOfWeek.Monday, MinHeight = 32, FontSize = 14,
        Background = Brush(Surface), Foreground = Brush(Ink), BorderBrush = Brush(Line)
    };

    private static CheckBox Choice(string label, bool selected) => new()
    {
        Content = Text(label, 13), IsChecked = selected, Margin = new(0, 0, 16, 0),
        Foreground = Brush(Ink), VerticalContentAlignment = VerticalAlignment.Center
    };

    private static FrameworkElement Field(string label, Control field)
    {
        var header = Text(label, 12, Muted, true);
        header.Margin = new(0, 0, 0, 4);
        AutomationProperties.SetName(field, label);
        var panel = Stack(header, field);
        panel.Margin = new(0, 8, 0, 0);
        return panel;
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var pair = Columns(Fill, new GridLength(10), Fill);
        Put(pair, left, 0);
        Put(pair, right, 2);
        return pair;
    }

    private static DataTemplate ChoiceTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(TextBlock.ForegroundProperty, Brush(Ink));
        return new DataTemplate { VisualTree = text };
    }
}
