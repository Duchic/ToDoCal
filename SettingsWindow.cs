using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using static ToDoCal.Ui;

namespace ToDoCal;

internal enum SettingsPage { Appearance, WorkHours, Planning, Accounts }

internal sealed class SettingsWindow : Window
{
    private readonly AppState state;
    private readonly StackPanel root = Stack();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? active;
    private string? notice;
    private bool error;
    private SettingsPage page;
    public bool AccountsChanged { get; private set; }

    public SettingsWindow(AppState state, SettingsPage page)
    {
        this.state = state;
        this.page = page;
        Title = "Nastavení · ToDoCal";
        Width = 565;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        root.Margin = new(20);
        Content = root;
        Closed += (_, _) => lifetime.Cancel();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Render();
    }

    public void ShowPage(SettingsPage next)
    {
        if (active is not null || page == next) return;
        page = next;
        Render();
    }

    private void Render()
    {
        root.Children.Clear();
        root.Children.Add(Text("Nastavení", 24, Ink, true));
        var tabs = Row(Tab("Vzhled", SettingsPage.Appearance), Tab("Pracovní hodiny", SettingsPage.WorkHours),
            Tab("Plánování", SettingsPage.Planning), Tab("Připojení účtů", SettingsPage.Accounts));
        tabs.Margin = new(0, 9, 0, 0);
        root.Children.Add(tabs);

        if (page == SettingsPage.Appearance) AddAppearance();
        else if (page == SettingsPage.WorkHours) AddWorkHours();
        else if (page == SettingsPage.Planning) AddPlanning();
        else AddAccounts();

        var bottom = Row();
        bottom.Margin = new(0, 12, 0, 0);
        if (page == SettingsPage.Accounts && (state.HasTodoist || state.HasGoogle) && active is null)
            bottom.Children.Add(Button(state.Demo ? "Zobrazit vlastní data" : "Zapnout ukázková data", () =>
            {
                state.SetDemo(!state.Demo);
                AccountsChanged = true;
                Close();
            }, Backdrop));
        if (active is not null) bottom.Children.Add(Button("Zrušit připojování", () => active?.Cancel(), Backdrop));
        bottom.Children.Add(Button("Hotovo", Close, Surface, stroke: Line));
        root.Children.Add(bottom);
        if (page == SettingsPage.Accounts && notice is not null)
        {
            var message = Wrap(notice, 13, error ? Danger : Muted);
            message.Margin = new(0, 8, 0, 0);
            root.Children.Add(message);
        }
    }

    private Button Tab(string label, SettingsPage target)
    {
        var selected = target == page;
        var tab = Button(label, () => ShowPage(target), selected ? Soft : Backdrop, selected ? Accent : Muted);
        AutomationProperties.SetItemStatus(tab, selected ? "Vybráno" : "");
        tab.IsEnabled = active is null || selected;
        return tab;
    }

    private void AddAppearance()
    {
        var warning = Wrap("", 13, Danger);
        warning.Visibility = Visibility.Collapsed;
        var light = Option("Světlý", !state.Preferences.DarkMode);
        var dark = Option("Tmavý", state.Preferences.DarkMode);
        var restoring = false;
        var options = Row(light, dark);
        options.Margin = new(0, 9, 0, 0);
        AddCard(Stack(Text("Barevný režim", 16, Ink, true), options));

        var choices = new List<(ThemeAccent Accent, Button Button, TextBlock Checkmark)>();
        var swatches = new UniformGrid { Columns = 3, Margin = new(0, 8, 0, 0) };
        foreach (var color in AccentOptions)
        {
            var button = Button(color.Label, () => Select(state.Preferences.DarkMode, color.Id), Surface,
                height: 39, padding: new(8, 0, 8, 0), stroke: Line);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new(0, 0, 6, 6);
            var label = Columns(GridLength.Auto, Fill, GridLength.Auto);
            var sample = Box(background: color.LightFill, radius: 8);
            sample.Width = sample.Height = 16;
            sample.VerticalAlignment = VerticalAlignment.Center;
            sample.Margin = new(0, 0, 7, 0);
            var tick = Text("✓", 12, Accent, true);
            Put(label, sample, 0);
            Put(label, Text(color.Label, 13, Ink, true), 1);
            Put(label, tick, 2);
            button.Content = label;
            choices.Add((color.Id, button, tick));
            swatches.Children.Add(button);
        }
        warning.Margin = new(0, 3, 0, 0);
        AddCard(Stack(Text("Barva rozhraní", 16, Ink, true), swatches, warning));
        RefreshSelection();
        light.Checked += (_, _) => Select(false, state.Preferences.AccentColor);
        dark.Checked += (_, _) => Select(true, state.Preferences.AccentColor);

        void Select(bool darkMode, ThemeAccent accent)
        {
            if (restoring) return;
            try
            {
                state.SetAppearance(darkMode, accent);
                warning.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                restoring = true;
                light.IsChecked = !state.Preferences.DarkMode;
                dark.IsChecked = state.Preferences.DarkMode;
                restoring = false;
                warning.Text = "Nastavení vzhledu se nepodařilo uložit.";
                warning.Visibility = Visibility.Visible;
            }
            RefreshSelection();
        }

        void RefreshSelection()
        {
            foreach (var (accent, button, tick) in choices)
            {
                var selected = state.Preferences.AccentColor == accent;
                button.Background = Brush(selected ? Soft : Surface);
                button.BorderBrush = Brush(selected ? Accent : Line);
                tick.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
                AutomationProperties.SetItemStatus(button, selected ? "Vybráno" : "");
            }
        }

        static RadioButton Option(string label, bool selected) => new()
        {
            Content = Text(label, 14), GroupName = "Appearance", IsChecked = selected,
            Foreground = Brush(Ink), Padding = new(5, 0, 0, 0), Margin = new(0, 0, 18, 0)
        };
    }

    private void AddWorkHours()
    {
        var start = TimeField("Začátek pracovního dne", state.Preferences.WorkStartMinutes);
        var end = TimeField("Konec pracovního dne", state.Preferences.WorkEndMinutes);
        var hours = Columns(Fill, new GridLength(12), Fill);
        hours.Margin = new(0, 10, 0, 0);
        Put(hours, start.Field, 0);
        Put(hours, end.Field, 2);

        var weekends = new CheckBox
        {
            Content = Text("Skrýt víkendy v týdenním přehledu", 14),
            IsChecked = state.Preferences.HideWeekends, Margin = new(0, 12, 0, 0)
        };
        var feedback = Wrap("", 13, Muted);
        feedback.Margin = new(0, 8, 0, 0);
        feedback.Visibility = Visibility.Collapsed;
        var save = Button("Uložit pracovní hodiny", Save, AccentFill, OnAccent);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new(0, 12, 0, 0);
        AddCard(Stack(Text("Pracovní hodiny", 16, Ink, true),
            Wrap("Časová osa se otevírá na začátku pracovního dne. Hodiny mimo tento rozsah jsou podbarvené.", 13, Muted),
            hours, weekends, save, feedback));

        void Save()
        {
            if (!TryReadTime(start.Input.Text, out var from) || !TryReadTime(end.Input.Text, out var to))
            {
                ShowFeedback("Zadejte časy ve formátu HH:mm.", Danger);
                return;
            }
            if (!UserSettings.ValidWorkHours(from, to))
            {
                ShowFeedback("Konec pracovního dne musí být později než začátek.", Danger);
                return;
            }
            try
            {
                state.SetWorkHours(from, to, weekends.IsChecked == true);
                start.Input.Text = FormatTime(from);
                end.Input.Text = FormatTime(to);
                ShowFeedback("Pracovní hodiny jsou uložené.", Muted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowFeedback("Pracovní hodiny se nepodařilo uložit.", Danger);
            }
        }

        void ShowFeedback(string message, string color)
        {
            feedback.Text = message;
            feedback.Foreground = Brush(color);
            feedback.Visibility = Visibility.Visible;
        }

        static (StackPanel Field, TextBox Input) TimeField(string label, int minutes)
        {
            var input = PreferencesInput(label, FormatTime(minutes));
            return (Stack(Text(label, 13, Ink, true), input), input);
        }

        static string FormatTime(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

        static bool TryReadTime(string text, out int minutes)
        {
            text = text.Trim();
            minutes = 24 * 60;
            if (text == "24:00") return true;
            if (!TimeOnly.TryParseExact(text, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time)) return false;
            minutes = time.Hour * 60 + time.Minute;
            return true;
        }
    }

    private void AddPlanning()
    {
        const string label = "Výchozí délka úkolu (min)";
        var minutes = PreferencesInput(label, state.Preferences.TaskDurationMinutes.ToString(CultureInfo.CurrentCulture));
        minutes.Width = 105;
        minutes.HorizontalAlignment = HorizontalAlignment.Left;
        var feedback = Wrap("", 13, Muted);
        feedback.Margin = new(0, 8, 0, 0);
        feedback.Visibility = Visibility.Collapsed;
        minutes.TextChanged += (_, _) => feedback.Visibility = Visibility.Collapsed;
        var save = Button("Uložit délku", Save, AccentFill, OnAccent);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new(0, 12, 0, 0);
        AddCard(Stack(Text(label, 16, Ink, true),
            Wrap("Použije se při přetažení úkolu bez vlastní délky na časovou osu.", 13, Muted),
            minutes, save, feedback));

        const string completedLabel = "Zobrazovat dokončené úkoly v kalendáři";
        var completed = new CheckBox { Content = Text(completedLabel, 14), IsChecked = state.Preferences.ShowCompletedTasks };
        AutomationProperties.SetName(completed, completedLabel);
        var completedError = Wrap("Nastavení dokončených úkolů se nepodařilo uložit.", 13, Danger);
        completedError.Visibility = Visibility.Collapsed;
        completedError.Margin = new(0, 7, 0, 0);
        completed.Click += (_, _) =>
        {
            try
            {
                state.SetCompletedVisibility(completed.IsChecked == true);
                completedError.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                completed.IsChecked = state.Preferences.ShowCompletedTasks;
                completedError.Visibility = Visibility.Visible;
            }
        };
        AddCard(Stack(completed, completedError));

        void Save()
        {
            if (!int.TryParse(minutes.Text, out var value) || !UserSettings.ValidTaskDuration(value))
            {
                ShowFeedback($"Zadejte celé číslo od 1 do {UserSettings.MaxTaskMinutes} minut.", Danger);
                return;
            }
            try
            {
                state.SetTaskDuration(value);
                minutes.Text = value.ToString(CultureInfo.CurrentCulture);
                ShowFeedback("Výchozí délka je uložená.", Muted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowFeedback("Výchozí délku se nepodařilo uložit.", Danger);
            }
        }

        void ShowFeedback(string message, string color)
        {
            feedback.Text = message;
            feedback.Foreground = Brush(color);
            feedback.Visibility = Visibility.Visible;
        }
    }

    private static TextBox PreferencesInput(string label, string value)
    {
        var input = new TextBox
        {
            Text = value, FontSize = 14, Padding = new(7, 5, 7, 5), Margin = new(0, 4, 0, 0),
            Background = Brush(Backdrop), Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private void AddAccounts()
    {

        var directGoogle = GoogleCalendar.HasBundledClient;
        var googleDescription = state.HasGoogle ? state.GoogleAuthorization?.CanWrite == true
                ? "Účet je připojený pro čtení i úpravy událostí."
                : "Účet je připojený pro čtení. Pro vytváření a přesouvání událostí povolte úpravy."
            : directGoogle ? "Přihlaste se v prohlížeči a povolte čtení kalendářů a událostí."
            : "Tato verze potřebuje soubor JSON klienta OAuth. Po jeho výběru se přihlásíte v prohlížeči.";
        var google = Stack(Text("Google Kalendář", 16, Ink, true), Wrap(googleDescription, 13, Muted));
        var googleButtons = directGoogle
            ? Row(Button("Přihlásit přes Google", () => ConnectGoogle(null, state.GoogleAuthorization?.CanWrite == true), AccentFill, OnAccent))
            : Row(Button("Vybrat soubor JSON", PickGoogleClient, AccentFill, OnAccent),
                Button("Google Cloud", () => OpenLink(this, "https://console.cloud.google.com/auth/clients"), Backdrop));
        if (state.HasGoogle)
        {
            if (state.GoogleAuthorization?.CanWrite == false)
                googleButtons.Children.Add(Button("Povolit úpravy", () => ConnectGoogle(null, true), Soft, Accent));
            googleButtons.Children.Add(Button("Odpojit", () => _ = RunAsync(_ =>
            {
                state.SetGoogle(null);
                return Task.CompletedTask;
            }, "Google Kalendář byl odpojen."), Backdrop));
        }
        googleButtons.Margin = new(0, 9, 0, 0);
        google.Children.Add(googleButtons);
        AddCard(google);

        var todoist = Stack(Text("Todoist", 16, Ink, true),
            Wrap(state.HasTodoist ? "Účet je uložený. Odškrtnutí se zapisuje do Todoistu."
                : "Zadejte svůj API token z nastavení Todoistu.", 13, Muted));
        var token = new PasswordBox
        {
            Margin = new(0, 8, 0, 0), Padding = new(6), FontSize = 14, Background = Brush(Backdrop),
            Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };
        AutomationProperties.SetName(token, "API token Todoistu");
        todoist.Children.Add(token);
        var todoistButtons = Row(
            Button(state.HasTodoist ? "Uložit nový token" : "Připojit Todoist", () => ConnectTodoist(token), AccentFill, OnAccent),
            Button("Otevřít nastavení", () => OpenLink(this, "https://app.todoist.com/app/settings/integrations/developer"), Backdrop));
        if (state.HasTodoist)
            todoistButtons.Children.Add(Button("Odpojit", () => _ = RunAsync(_ =>
            {
                state.SetTodoist(null);
                return Task.CompletedTask;
            }, "Todoist byl odpojen."), Backdrop));
        todoistButtons.Margin = new(0, 9, 0, 0);
        todoist.Children.Add(todoistButtons);
        AddCard(todoist);
        token.IsEnabled = googleButtons.IsEnabled = todoistButtons.IsEnabled = active is null;
    }

    private void AddCard(StackPanel content)
    {
        var card = Box(content, radius: 9, padding: new(13), stroke: Line);
        card.Margin = new(0, 10, 0, 0);
        root.Children.Add(card);
    }

    private void PickGoogleClient()
    {
        var picker = new OpenFileDialog
        {
            Title = "Klient OAuth z Google Cloud",
            Filter = "JSON (*.json)|*.json",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true) ConnectGoogle(picker.FileName);
    }

    private void ConnectGoogle(string? jsonFile, bool write = false)
    {
        _ = RunAsync(async cancel =>
        {
            var account = await GoogleCalendar.ConnectAsync(jsonFile, cancel, write, state.GoogleAuthorization);
            cancel.ThrowIfCancellationRequested();
            state.SetGoogle(account);
        }, "Google Kalendář byl připojen.", "Dokončete přihlášení v prohlížeči.");
    }

    private void ConnectTodoist(PasswordBox box)
    {
        var token = box.Password.Trim();
        box.Clear();
        if (token.Length == 0 || token.Contains('\n') || token.Contains('\r'))
        {
            notice = "Vložte platný API token.";
            error = true;
            Render();
            return;
        }
        _ = RunAsync(async cancel =>
        {
            var tasks = await new Todoist(token).LoadAsync(cancel);
            cancel.ThrowIfCancellationRequested();
            state.SetTodoist(token, tasks);
        }, "Todoist byl připojen.", "Ověřuji přístup k Todoistu…");
    }

    private async Task RunAsync(Func<CancellationToken, Task> work, string success, string? pending = null)
    {
        if (active is not null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        active = request;
        request.CancelAfter(TimeSpan.FromMinutes(3));
        notice = pending;
        error = false;
        Render();
        try
        {
            await work(request.Token);
            AccountsChanged = true;
            notice = success;
        }
        catch (Exception ex)
        {
            notice = Api.UserError(ex);
            error = true;
        }
        finally
        {
            active = null;
            if (!lifetime.IsCancellationRequested) Render();
        }
    }
}
