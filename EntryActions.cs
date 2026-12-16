using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using static ToDoCal.Ui;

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
        choices.Resources.MergedDictionaries.Add(Theme(state.Preferences.DarkMode));
        var heading = Agenda.Date(day, "ddd d. M.");
        if (slot is { } time)
        {
            heading += " · " + Agenda.Date(time.Start, "HH:mm");
            if (time.End is { } end)
                heading += "–" + (end.Date == time.Start.Date ? Agenda.Date(end, "HH:mm") : "24:00");
        }
        choices.Items.Add(new MenuItem { Header = heading, IsEnabled = false });
        choices.Items.Add(Command("Nová událost", () => create(false), Glyph("\uE787", Accent)));
        choices.Items.Add(Command("Nový úkol", () => create(true), Glyph("\uE73E", Accent)));
        choices.Closed += (_, _) => dismiss?.Invoke();
        choices.IsOpen = true;
    }

    private void Populate(Entry item)
    {
        var useDark = dark || state.Preferences.DarkMode;
        if (menuDark != useDark)
        {
            menu.Resources.MergedDictionaries.Clear();
            menu.Resources.MergedDictionaries.Add(Theme(useDark));
            menuDark = useDark;
        }
        menu.Items.Clear();
        if (!state.CanEdit(item) || state.IsPending(item))
        {
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = state.IsPending(item)
                ? "Položka se ukládá…" : "Úpravy nejsou povolené" });
            return;
        }

        AddSchedule(menu, item.Title, item.Start?.Date ?? DateTime.Today,
            target => _ = state.MoveAsync(item, ScheduleFor(item, target)));
        if (!item.IsTask) return;

        menu.Items.Add(new Separator());
        var priorities = new MenuItem { Header = "Priorita", Icon = Glyph("\uE7C1", Accent) };
        foreach (var value in new[] { 4, 3, 2, 1 })
        {
            var label = value switch { 4 => "P1 · Nejvyšší", 3 => "P2 · Vysoká", 2 => "P3 · Střední", _ => "P4 · Běžná" };
            var choice = Command(label, () => _ = state.UpdateTaskAsync(item, item with { Priority = value }),
                Glyph("\uE7C1", Priority(value).Text));
            choice.IsCheckable = true;
            choice.IsChecked = item.Priority == value;
            priorities.Items.Add(choice);
        }
        menu.Items.Add(priorities);

        var deadline = new MenuItem { Header = "Termín dokončení", Icon = Glyph("\uE823", Accent) };
        deadline.Items.Add(Command(item.Deadline is null ? "Přidat termín…" : $"Změnit ({Agenda.Date(item.Deadline.Value, "d. M. yyyy")})…",
            () => PickDate("Termín dokončení", item.Title, item.Deadline ?? item.Start?.Date ?? DateTime.Today,
                date => _ = state.UpdateTaskAsync(item, item with { Deadline = date }))));
        if (item.Deadline is not null)
            deadline.Items.Add(Command("Odebrat termín dokončení", () => _ = state.UpdateTaskAsync(item, item with { Deadline = null })));
        menu.Items.Add(deadline);
        menu.Items.Add(Command("Přesunout do projektu nebo sekce…", () => PickDestination([item],
            (project, section) => _ = state.MoveAsync(item, DestinationFor(item, project, section))), Glyph("\uE8B7", Accent)));
    }

    public Entry ScheduleFor(Entry item, DateTime target) => Agenda.Reschedule(item, item.Start?.Date ?? target,
        target, keepTime: true, state.Preferences.TaskDurationMinutes);

    public static Entry DestinationFor(Entry item, AgendaGroup project, string? section) =>
        item with { GroupId = project.Id, Source = project.Name, SectionId = section, ParentId = null };

    public void OpenBatchMenu(Button anchor, Entry[] items, Action<DateTime> reschedule,
        Action<AgendaGroup, string?> moveProject)
    {
        var choices = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        choices.Resources.MergedDictionaries.Add(Theme(state.Preferences.DarkMode));
        AddSchedule(choices, $"Vybrané úkoly ({items.Length})", DateTime.Today, reschedule);
        choices.Items.Add(new Separator());
        choices.Items.Add(Command("Přesunout do projektu nebo sekce…", () => PickDestination(items, moveProject), Glyph("\uE8B7", Accent)));
        choices.IsOpen = true;
    }

    private void AddSchedule(ItemsControl choices, string description, DateTime initial, Action<DateTime> reschedule)
    {
        var today = DateTime.Today;
        AddDate("Zítra", "1", today.AddDays(1));
        AddDate("Za 3 dny", "3", Agenda.ThreeDayTarget(today));
        AddDate("Příští týden", "Po", Agenda.WeekStart(today).AddDays(7));
        choices.Items.Add(Command("Vybrat datum…", () => PickDate("Přeplánovat", description, initial, reschedule), Glyph("\uE787", Accent)));

        void AddDate(string name, string icon, DateTime target)
        {
            var caption = $"{name} · {Agenda.Date(target, "ddd d. M.")}";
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
        AutomationProperties.SetName(input, title == "Přeplánovat" ? "Nové datum" : title);
        var error = Wrap("Zadejte platné datum.", 13, Danger);
        error.Margin = new(0, 7, 0, 0);
        error.Visibility = Visibility.Collapsed;
        input.DateValidationError += (_, e) => { e.ThrowException = false; error.Visibility = Visibility.Visible; };
        input.SelectedDateChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        panel.Children.Add(input);
        panel.Children.Add(error);
        AddButtons(dialog, panel, "Uložit", () =>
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
        var dialog = CreateDialog(single ? "Přesunout úkol" : "Přesunout úkoly",
            single ? first.Title : $"Vybrané úkoly ({items.Count})", out var panel);
        var project = Combo("Projekt");
        var section = Combo("Sekce");
        panel.Children.Add(Stack(Text("Projekt", 13, Ink, true), project));
        panel.Children.Add(Stack(Text("Sekce", 13, Ink, true), section));
        if (single && first.ParentId is not null)
            panel.Children.Add(Wrap("Po přesunu bude podúkol samostatným úkolem.", 12, Muted));
        var notice = Wrap("Načítám sekce…", 12, Muted);
        notice.Margin = new(0, 8, 0, 0);
        panel.Children.Add(notice);
        var move = AddButtons(dialog, panel, "Přesunout", () =>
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
                notice.Text = "Sekce se nepodařilo načíst. " + Api.UserError(ex);
                notice.Foreground = Brush(Danger);
                if (currentProject is { } source && currentSection is { } current)
                    available = [new(current, source, "Aktuální sekce")];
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
            section.Items.Add(new ComboBoxItem { Content = "Bez sekce" });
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
            Language = XmlLanguage.GetLanguage("cs-CZ"), Content = panel
        };
        dialog.Resources.MergedDictionaries.Add(Theme(state.Preferences.DarkMode));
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
        var cancel = Button("Zrušit", dialog.Close, Surface, stroke: Line);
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
