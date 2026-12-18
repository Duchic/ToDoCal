using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static ToDoCal.Ui;

using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed class EntryActions(Window owner, AppState state, bool dark = false)
{
    private readonly ContextMenu menu = new();
    private bool? menuDark;
    public bool InDialog { get; private set; }
    public bool IsMenuOpen => menu.IsOpen;

    public void Attach(FrameworkElement element, Entry item)
    {
        element.ContextMenu = menu;
        element.ContextMenuOpening += (_, _) => Populate(item);
    }

    public void OpenCreationMenu(DateTime day, Action<bool> create, TimelineSlot? slot = null, Action? dismiss = null)
    {
        var choices = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.MousePoint };
        choices.Resources.MergedDictionaries.Add(Theme(state.Preferences.UsesDarkControls));
        var heading = Agenda.Date(day, Translate("ShortWeekdayDateFormat"));
        if (slot is { } time)
        {
            heading += " · " + Agenda.Date(time.Start, "HH:mm");
            if (time.End is { } end)
                heading += "–" + (end.Date == time.Start.Date ? Agenda.Date(end, "HH:mm") : "24:00");
        }
        choices.Items.Add(new MenuItem { Header = heading, IsEnabled = false });
        choices.Items.Add(Command(Translate("NewEvent"), () => create(false), Glyph("\uE787", Accent)));
        choices.Items.Add(Command(Translate("NewTask"), () => create(true), Glyph("\uE73E", Accent)));
        choices.Closed += (_, _) => dismiss?.Invoke();
        choices.IsOpen = true;
    }

    private void Populate(Entry item)
    {
        var useDark = dark || state.Preferences.UsesDarkControls;
        if (menuDark != useDark)
        {
            menu.Resources.MergedDictionaries.Clear();
            menu.Resources.MergedDictionaries.Add(Theme(useDark));
            menuDark = useDark;
        }
        menu.Items.Clear();
        if (state.Demo || (item.IsTask ? state.HasTodoist : state.CanWriteGoogle))
            menu.Items.Add(Command(Translate(item.IsTask ? "DuplicateTask" : "DuplicateEvent"),
                () => _ = DuplicateAsync(item), Glyph("\uE8C8", Accent)));
        if (!state.CanEdit(item) || state.IsPending(item))
        {
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = state.IsPending(item)
                ? Translate("SavingItem") : Translate("EditingNotAvailable") });
            return;
        }

        AddSchedule(menu, item.Title, item.Start?.Date ?? DateTime.Today,
            target => _ = state.MoveAsync(item, ScheduleFor(item, target)));
        if (!item.IsTask || state.OriginalTask(item) is not { } task) return;

        menu.Items.Add(new Separator());
        if (state.CanPlanWorkBlocks(task))
        {
            var day = item.Start?.Date ?? DateTime.Today;
            menu.Items.Add(Command(Translate("AddWorkBlockMenu"), () => EditWorkBlock(item, day, add: true), Glyph("\uE823", Accent)));
            if (item.BlockId is not null)
            {
                menu.Items.Add(Command(Translate("EditWorkBlockTime"), () => EditWorkBlock(item, day, add: false)));
                menu.Items.Add(Command(Translate("RemoveWorkBlock"), () => state.RemoveWorkBlock(item)));
            }
            menu.Items.Add(new Separator());
        }
        var priorities = new MenuItem { Header = Translate("Priority"), Icon = Glyph("\uE7C1", Accent) };
        foreach (var value in new[] { 4, 3, 2, 1 })
        {
            var label = value switch { 4 => Translate("PriorityHighest"), 3 => Translate("PriorityHigh"), 2 => Translate("PriorityMedium"), _ => Translate("PriorityNormal") };
            var choice = Command(label, () => _ = state.UpdateTaskAsync(task, task with { Priority = value }),
                Glyph("\uE7C1", Priority(value).Text));
            choice.IsCheckable = true;
            choice.IsChecked = task.Priority == value;
            priorities.Items.Add(choice);
        }
        menu.Items.Add(priorities);

        var deadline = new MenuItem { Header = Translate("Deadline"), Icon = Glyph("\uE823", Accent) };
        deadline.Items.Add(Command(task.Deadline is null ? Translate("AddDeadline") : Translate("ChangeDeadline", Agenda.Date(task.Deadline.Value, Translate("NumericDateFormat"))),
            () => PickDate(Translate("Deadline"), task.Title, task.Deadline ?? item.Start?.Date ?? DateTime.Today,
                date => _ = state.UpdateTaskAsync(task, task with { Deadline = date }))));
        if (task.Deadline is not null)
            deadline.Items.Add(Command(Translate("RemoveDeadline"), () => _ = state.UpdateTaskAsync(task, task with { Deadline = null })));
        menu.Items.Add(deadline);
        menu.Items.Add(Command(Translate("MoveToProjectOrSection"), () => PickDestination([task],
            (project, section) => _ = state.MoveAsync(task, DestinationFor(task, project, section))), Glyph("\uE8B7", Accent)));
    }

    private async Task DuplicateAsync(Entry item)
    {
        InDialog = true;
        try
        {
            if (item.IsTask && state.Projects.Count == 0) await state.ReloadTasksAsync();
            var groups = (item.IsTask ? state.Projects : state.Calendars).Where(group => group.Writable).ToArray();
            if (groups.Length == 0)
            {
                MessageBox.Show(owner, Translate(item.IsTask ? "NoAvailableTodoistProject" : "NoWritableCalendar"), "ToDoCal");
                return;
            }
            new EntryEditor(owner, state, item.IsTask, item.Start?.Date ?? DateTime.Today, null, groups, template: item).ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(owner, Api.UserError(ex), "ToDoCal"); }
        finally { InDialog = false; }
    }

    public void EditWorkBlock(Entry item, DateTime day, bool add)
    {
        if (!state.CanPlanWorkBlocks(item)) return;
        var title = add ? Translate("AddWorkBlock") : Translate("EditWorkBlock");
        var dialog = CreateDialog(title, item.Title, out var panel);
        var initial = item.Start is { } start && !item.AllDay ? add ? Agenda.TimelineEnd(item) : start :
            day.Date.AddMinutes(state.Preferences.WorkStartMinutes);
        var length = !add && item.Start is { } from && item.End is { } until ? (int)(until - from).TotalMinutes :
            state.Preferences.TaskDurationMinutes;
        var date = new DatePicker { SelectedDate = initial.Date, MinHeight = 32, FirstDayOfWeek = DayOfWeek.Monday };
        var time = Input(Agenda.Date(initial, "HH:mm"));
        var duration = Input(length.ToString(CultureInfo.InvariantCulture));
        var hours = Columns(Fill, new GridLength(10), Fill);
        hours.Margin = new(0, 8, 0, 0);
        Put(hours, Field(Translate("Start"), time), 0);
        Put(hours, Field(Translate("DurationMinutes"), duration), 2);
        panel.Children.Add(Field(Translate("WorkBlockDate"), date));
        panel.Children.Add(hours);
        var error = Wrap("", 13, Danger);
        error.Margin = new(0, 7, 0, 0);
        error.Visibility = Visibility.Collapsed;
        panel.Children.Add(error);
        date.DateValidationError += (_, e) => { e.ThrowException = false; Report(Translate("EnterValidBlockDate")); };
        AddButtons(dialog, panel, Translate("Save"), Save);
        ShowDialog(dialog);

        void Save()
        {
            if (date.SelectedDate is not { Year: >= 1900 and <= 9998 } selected)
            { Report(Translate("EnterValidBlockDate")); return; }
            if (!TimeOnly.TryParseExact(time.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var clock))
            { Report(Translate("EnterTimeExample")); return; }
            if (!int.TryParse(duration.Text, out var minutes) || !UserSettings.ValidTaskDuration(minutes))
            { Report(Translate("EnterValidWorkBlockDuration")); return; }
            var begin = selected.Date.Add(clock.ToTimeSpan());
            if (state.SaveWorkBlock(item, begin, begin.AddMinutes(minutes), add) is { } problem) Report(problem);
            else dialog.DialogResult = true;
        }

        void Report(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }

        static TextBox Input(string value) => new()
        {
            Text = value, MinHeight = 32, Padding = new(6, 4, 6, 4), Background = Brush(Surface),
            Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };

        static StackPanel Field(string label, Control field)
        {
            AutomationProperties.SetName(field, label);
            return Stack(Text(label, 12, Ink, true), field);
        }
    }

    public Entry ScheduleFor(Entry item, DateTime target) => Agenda.Reschedule(item, item.Start?.Date ?? target,
        target, keepTime: true, state.Preferences.TaskDurationMinutes);

    public static Entry DestinationFor(Entry item, AgendaGroup project, string? section) =>
        item with { GroupId = project.Id, Source = project.Name, SectionId = section, ParentId = null };

    public void OpenBatchMenu(Button anchor, Entry[] items, Action<DateTime> reschedule,
        Action<AgendaGroup, string?> moveProject)
    {
        var choices = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        choices.Resources.MergedDictionaries.Add(Theme(state.Preferences.UsesDarkControls));
        AddSchedule(choices, Translate("SelectedTasksCount", items.Length), DateTime.Today, reschedule);
        choices.Items.Add(new Separator());
        choices.Items.Add(Command(Translate("MoveToProjectOrSection"), () => PickDestination(items, moveProject), Glyph("\uE8B7", Accent)));
        choices.IsOpen = true;
    }

    private void AddSchedule(ItemsControl choices, string description, DateTime initial, Action<DateTime> reschedule)
    {
        var today = DateTime.Today;
        AddDate(Translate("Tomorrow"), "1", today.AddDays(1));
        AddDate(Translate("InThreeDays"), "3", Agenda.ThreeDayTarget(today));
        AddDate(Translate("NextWeek"), Translate("MondayShort"), Agenda.WeekStart(today).AddDays(7));
        choices.Items.Add(Command(Translate("ChooseDate"), () => PickDate(Translate("Reschedule"), description, initial, reschedule), Glyph("\uE787", Accent)));

        void AddDate(string name, string icon, DateTime target)
        {
            var caption = $"{name} · {Agenda.Date(target, Translate("ShortWeekdayDateFormat"))}";
            var badge = Box(Text(icon, 10, Accent, true), Soft, 4, new(3, 0, 3, 0));
            badge.MinWidth = 19;
            ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
            choices.Items.Add(Command(caption, () => reschedule(target), badge));
        }
    }

    private MenuItem Command(string label, Action run, FrameworkElement? icon = null)
    {
        var command = new MenuItem { Header = label, Icon = icon };
        command.Click += (_, _) => owner.Dispatcher.BeginInvoke(run);
        return command;
    }

    private void PickDate(string title, string description, DateTime initial, Action<DateTime> apply)
    {
        var dialog = CreateDialog(title, description, out var panel);
        var input = new DatePicker { SelectedDate = initial.Date, Margin = new(0, 5, 0, 0), MinHeight = 32 };
        AutomationProperties.SetName(input, title == Translate("Reschedule") ? Translate("NewDate") : title);
        var error = Wrap(Translate("EnterValidDate"), 13, Danger);
        error.Margin = new(0, 7, 0, 0);
        error.Visibility = Visibility.Collapsed;
        input.DateValidationError += (_, e) => { e.ThrowException = false; error.Visibility = Visibility.Visible; };
        input.SelectedDateChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        panel.Children.Add(input);
        panel.Children.Add(error);
        AddButtons(dialog, panel, Translate("Save"), () =>
        {
            if (input.SelectedDate is null) { error.Visibility = Visibility.Visible; return; }
            if (error.Visibility == Visibility.Collapsed) dialog.DialogResult = true;
        });
        if (ShowDialog(dialog) && input.SelectedDate is { } date) apply(date.Date);
    }

    private void PickDestination(IReadOnlyList<Entry> items, Action<AgendaGroup, string?> apply)
    {
        var first = items[0];
        var single = items.Count == 1;
        var currentProject = items.All(item => item.GroupId == first.GroupId) ? first.GroupId : null;
        var currentSection = currentProject is not null && items.All(item => item.SectionId == first.SectionId) ? first.SectionId : null;
        var dialog = CreateDialog(single ? Translate("MoveTask") : Translate("MoveTasks"),
            single ? first.Title : Translate("SelectedTasksCount", items.Count), out var panel);
        var project = Combo(Translate("Project"));
        var section = Combo(Translate("Section"));
        panel.Children.Add(Stack(Text(Translate("Project"), 13, Ink, true), project));
        panel.Children.Add(Stack(Text(Translate("Section"), 13, Ink, true), section));
        if (single && first.ParentId is not null)
            panel.Children.Add(Wrap(Translate("SubtaskWillBecomeStandalone"), 12, Muted));
        var notice = Wrap(Translate("LoadingSections"), 12, Muted);
        notice.Margin = new(0, 8, 0, 0);
        panel.Children.Add(notice);
        var move = AddButtons(dialog, panel, Translate("Move"), () =>
        {
            if (project.SelectedItem is AgendaGroup) dialog.DialogResult = true;
        });
        move.IsEnabled = false;

        IReadOnlyList<TodoistSection> available = [];
        using var request = new CancellationTokenSource();
        var closed = false;
        dialog.Closed += (_, _) => { closed = true; request.Cancel(); };
        project.SelectionChanged += (_, _) => ShowSections();
        var projects = state.Projects.Where(group => group.Writable).OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        project.ItemsSource = projects;
        project.SelectedItem = projects.FirstOrDefault(group => group.Id == currentProject) ?? projects.FirstOrDefault();
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                available = await state.TaskSectionsAsync(request.Token);
                if (closed) return;
                notice.Visibility = Visibility.Collapsed;
                ShowSections();
                move.IsEnabled = project.SelectedItem is AgendaGroup;
            }
            catch (Exception ex) when (!closed)
            {
                notice.Text = Translate("LoadSectionsFailed") + Api.UserError(ex);
                notice.Foreground = Brush(Danger);
                if (currentProject is { } source && currentSection is { } current)
                    available = [new(current, source, Translate("CurrentSection"))];
                ShowSections();
                move.IsEnabled = project.SelectedItem is AgendaGroup;
            }
            catch (Exception) when (closed) { }
        };

        if (ShowDialog(dialog) && project.SelectedItem is AgendaGroup target)
        {
            var sectionId = (section.SelectedItem as ComboBoxItem)?.Tag as string;
            apply(target, sectionId);
        }

        void ShowSections()
        {
            section.Items.Clear();
            section.Items.Add(new ComboBoxItem { Content = Translate("NoSection") });
            section.SelectedIndex = 0;
            if (project.SelectedItem is not AgendaGroup target) return;
            foreach (var destination in available.Where(value => value.ProjectId == target.Id))
            {
                var choice = new ComboBoxItem { Content = destination.Name, Tag = destination.Id };
                section.Items.Add(choice);
                if (destination.Id == currentSection) section.SelectedItem = choice;
            }
        }
    }

    private Window CreateDialog(string title, string description, out StackPanel panel)
    {
        var task = Wrap(description, 20, Ink, true);
        task.Margin = new(0, 0, 0, 10);
        panel = Stack(task);
        panel.Margin = new(18);
        var dialog = new Window
        {
            Owner = owner, Title = title + " · ToDoCal", ShowInTaskbar = false, Width = 430,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Background = Brush(Backdrop), FontFamily = new FontFamily("Segoe UI"),
            Content = panel
        };
        dialog.Resources.MergedDictionaries.Add(Theme(state.Preferences.UsesDarkControls));
        StyleWindow(dialog);
        return dialog;
    }

    private bool ShowDialog(Window dialog)
    {
        InDialog = true;
        try { return dialog.ShowDialog() == true; }
        finally { InDialog = false; }
    }

    private static Button AddButtons(Window dialog, StackPanel panel, string label, Action apply)
    {
        var save = Button(label, apply, AccentFill, OnAccent);
        save.IsDefault = true;
        var cancel = Button(Translate("Cancel"), dialog.Close, Surface, stroke: Line);
        cancel.IsCancel = true;
        cancel.Margin = new(6, 0, 0, 0);
        var buttons = Row(save, cancel);
        buttons.Margin = new(0, 12, 0, 0);
        panel.Children.Add(buttons);
        return save;
    }

    private static ComboBox Combo(string label)
    {
        var combo = new ComboBox { MinHeight = 32, Margin = new(0, 4, 0, 8) };
        AutomationProperties.SetName(combo, label);
        return combo;
    }

    private static ResourceDictionary Theme(bool dark) => new()
    {
        Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent." +
            (dark ? "Dark" : "Light") + ".xaml")
    };

    private static TextBlock Glyph(string glyph, string color)
    {
        var icon = Text(glyph, 14, color);
        icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
        return icon;
    }
}
