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

using static ToDoCal.Localization;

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
        Title = Translate("SettingsTitle");
        Width = 565;
        MaxHeight = SystemParameters.WorkArea.Height - 28;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush(Backdrop);
        StyleWindow(this);
        root.Margin = new(20);
        Content = Scroll(root);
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
        Title = Translate("SettingsTitle");
        Language = WindowLanguage;
        root.Children.Clear();
        root.Children.Add(Text(Translate("Settings"), 24, Ink, true));
        var tabs = Row(Tab(Translate("Appearance"), SettingsPage.Appearance), Tab(Translate("WorkHours"), SettingsPage.WorkHours),
            Tab(Translate("Planning"), SettingsPage.Planning), Tab(Translate("Accounts"), SettingsPage.Accounts));
        tabs.Margin = new(0, 9, 0, 0);
        root.Children.Add(tabs);

        if (page == SettingsPage.Appearance) AddAppearance();
        else if (page == SettingsPage.WorkHours) AddWorkHours();
        else if (page == SettingsPage.Planning) AddPlanning();
        else AddAccounts();

        var bottom = Row();
        bottom.Margin = new(0, 12, 0, 0);
        if (page == SettingsPage.Accounts && (state.HasTodoist || state.HasGoogle) && active is null)
            bottom.Children.Add(Button(state.Demo ? Translate("ShowMyData") : Translate("EnableSampleData"), () =>
            {
                state.SetDemo(!state.Demo);
                AccountsChanged = true;
                Close();
            }, Backdrop));
        if (active is not null) bottom.Children.Add(Button(Translate("CancelConnecting"), () => active?.Cancel(), Backdrop));
        bottom.Children.Add(Button(Translate("Done"), Close, Surface, stroke: Line));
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
        AutomationProperties.SetItemStatus(tab, selected ? Translate("Selected") : "");
        tab.IsEnabled = active is null || selected;
        return tab;
    }

    private void AddAppearance()
    {
        AddLanguage();
        AddCalendarFontSizes();
        var warning = Wrap("", 13, Danger);
        warning.Visibility = Visibility.Collapsed;
        var modes = new[]
        {
            (Mode: AppTheme.Light, Label: Translate("LightTheme")),
            (Mode: AppTheme.Dark, Label: Translate("DarkTheme")),
            (Mode: AppTheme.Black, Label: Translate("BlackTheme"))
        };
        var themeOptions = new List<(AppTheme Mode, RadioButton Button)>();
        var choices = new List<(ThemeAccent Accent, Button Button, TextBlock Checkmark)>();
        var restoring = false;
        var options = Row();
        options.Margin = new(0, 9, 0, 0);
        foreach (var (mode, label) in modes)
        {
            var button = Option(label, state.Preferences.AppearanceMode == mode);
            button.Checked += (_, _) => Select(mode, state.Preferences.AccentColor);
            themeOptions.Add((mode, button));
            options.Children.Add(button);
        }
        AddCard(Stack(Text(Translate("ColourMode"), 16, Ink, true), options));

        var swatches = new UniformGrid { Columns = 3, Margin = new(0, 8, 0, 0) };
        foreach (var color in AccentOptions)
        {
            var button = Button(color.Label, () => Select(state.Preferences.AppearanceMode, color.Id), Surface,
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
        AddCard(Stack(Text(Translate("AccentColour"), 16, Ink, true), swatches, warning));
        RefreshSelection();

        void Select(AppTheme mode, ThemeAccent accent)
        {
            if (restoring) return;
            try
            {
                state.SetAppearance(mode, accent);
                warning.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                restoring = true;
                foreach (var (theme, button) in themeOptions)
                    button.IsChecked = state.Preferences.AppearanceMode == theme;
                restoring = false;
                warning.Text = Translate("SaveAppearanceFailed");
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
                AutomationProperties.SetItemStatus(button, selected ? Translate("Selected") : "");
            }
        }

        static RadioButton Option(string label, bool selected)
        {
            var button = new RadioButton
            {
                Content = Text(label, 14), GroupName = "Appearance", IsChecked = selected,
                Foreground = Brush(Ink), Padding = new(5, 0, 0, 0), Margin = new(0, 0, 18, 0)
            };
            AutomationProperties.SetName(button, label);
            return button;
        }
    }

    private void AddCalendarFontSizes()
    {
        var timelineLabel = Translate("TimelineFontSize");
        var monthLabel = Translate("MonthFontSize");
        var timeline = FontChoice(timelineLabel, state.Preferences.TimelineFontPercent);
        var month = FontChoice(monthLabel, state.Preferences.MonthFontPercent);
        var options = Columns(Fill, new GridLength(12), Fill);
        options.Margin = new(0, 7, 0, 0);
        Put(options, Stack(Text(timelineLabel, 12, Muted), timeline), 0);
        Put(options, Stack(Text(monthLabel, 12, Muted), month), 2);
        var error = Wrap(Translate("SaveCalendarFontSizesFailed"), 13, Danger);
        error.Margin = new(0, 6, 0, 0);
        error.Visibility = Visibility.Collapsed;
        AddCard(Stack(Text(Translate("CalendarFontSize"), 16, Ink, true), options, error));
        var restoring = false;
        timeline.SelectionChanged += (_, _) => Save();
        month.SelectionChanged += (_, _) => Save();

        void Save()
        {
            if (restoring || timeline.SelectedItem is not ComboBoxItem { Tag: int timelineSize } ||
                month.SelectedItem is not ComboBoxItem { Tag: int monthSize }) return;
            try
            {
                state.SetCalendarFontSizes(timelineSize, monthSize);
                error.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                restoring = true;
                Choose(timeline, state.Preferences.TimelineFontPercent);
                Choose(month, state.Preferences.MonthFontPercent);
                restoring = false;
                error.Visibility = Visibility.Visible;
            }
        }

        ComboBox FontChoice(string label, int value)
        {
            var combo = new ComboBox
            {
                MinHeight = 32, Margin = new(0, 4, 0, 0), Background = Brush(Backdrop),
                Foreground = Brush(Ink), BorderBrush = Brush(Line)
            };
            combo.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
            AutomationProperties.SetName(combo, label);
            foreach (var size in UserSettings.CalendarFontLevels)
                combo.Items.Add(new ComboBoxItem { Content = $"{size} %", Tag = size });
            Choose(combo, value);
            return combo;
        }

        static void Choose(ComboBox combo, int value)
        {
            foreach (ComboBoxItem item in combo.Items)
                if (Equals(item.Tag, value)) { combo.SelectedItem = item; return; }
        }
    }

    private void AddLanguage()
    {
        var warning = Wrap("", 13, Danger);
        warning.Visibility = Visibility.Collapsed;
        warning.Margin = new(0, 7, 0, 0);
        var options = Row(LanguageButton("Čeština", AppLanguage.Czech), LanguageButton("English", AppLanguage.English));
        options.Margin = new(0, 7, 0, 0);
        AddCard(Stack(Text(Translate("Language"), 16, Ink, true), options, warning));

        Button LanguageButton(string label, AppLanguage language)
        {
            var selected = state.Preferences.Language == language;
            var button = Button(label, () => Select(language), selected ? Soft : Surface, selected ? Accent : Ink, stroke: Line);
            button.Margin = new(0, 0, 6, 0);
            AutomationProperties.SetItemStatus(button, selected ? Translate("Selected") : "");
            return button;
        }

        void Select(AppLanguage language)
        {
            if (state.Preferences.Language == language) return;
            try { state.SetLanguage(language); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warning.Text = Translate("SaveLanguageFailed");
                warning.Visibility = Visibility.Visible;
                return;
            }
            notice = null;
            Render();
        }
    }

    private void AddWorkHours()
    {
        var start = TimeField(Translate("StartOfWorkDay"), state.Preferences.WorkStartMinutes);
        var end = TimeField(Translate("EndOfWorkDay"), state.Preferences.WorkEndMinutes);
        var hours = Columns(Fill, new GridLength(12), Fill);
        hours.Margin = new(0, 10, 0, 0);
        Put(hours, start.Field, 0);
        Put(hours, end.Field, 2);

        var weekends = new CheckBox
        {
            Content = Text(Translate("HideWeekends"), 14),
            IsChecked = state.Preferences.HideWeekends, Margin = new(0, 12, 0, 0)
        };
        var feedback = Wrap("", 13, Muted);
        feedback.Margin = new(0, 8, 0, 0);
        feedback.Visibility = Visibility.Collapsed;
        var save = Button(Translate("SaveWorkHours"), Save, AccentFill, OnAccent);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new(0, 12, 0, 0);
        AddCard(Stack(Text(Translate("WorkHours"), 16, Ink, true),
            Wrap(Translate("WorkingHoursDescription"), 13, Muted),
            hours, weekends, save, feedback));

        void Save()
        {
            if (!TryReadTime(start.Input.Text, out var from) || !TryReadTime(end.Input.Text, out var to))
            {
                ShowFeedback(Translate("EnterHoursAndMinutes"), Danger);
                return;
            }
            if (!UserSettings.ValidWorkHours(from, to))
            {
                ShowFeedback(Translate("WorkingHoursEndBeforeStart"), Danger);
                return;
            }
            try
            {
                state.SetWorkHours(from, to, weekends.IsChecked == true);
                start.Input.Text = FormatTime(from);
                end.Input.Text = FormatTime(to);
                ShowFeedback(Translate("WorkHoursSaved"), Muted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowFeedback(Translate("SaveWorkHoursFailed"), Danger);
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
        var label = Translate("DefaultTaskDuration");
        var minutes = PreferencesInput(label, state.Preferences.TaskDurationMinutes.ToString(CultureInfo.CurrentCulture));
        minutes.Width = 105;
        minutes.HorizontalAlignment = HorizontalAlignment.Left;
        var feedback = Wrap("", 13, Muted);
        feedback.Margin = new(0, 8, 0, 0);
        feedback.Visibility = Visibility.Collapsed;
        minutes.TextChanged += (_, _) => feedback.Visibility = Visibility.Collapsed;
        var save = Button(Translate("SaveDuration"), Save, AccentFill, OnAccent);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new(0, 12, 0, 0);
        AddCard(Stack(Text(label, 16, Ink, true),
            Wrap(Translate("DefaultDurationDescription"), 13, Muted),
            minutes, save, feedback));

        var completedLabel = Translate("ShowCompletedTasks");
        var completed = new CheckBox { Content = Text(completedLabel, 14), IsChecked = state.Preferences.ShowCompletedTasks };
        AutomationProperties.SetName(completed, completedLabel);
        var completedError = Wrap(Translate("SaveCompletedVisibilityFailed"), 13, Danger);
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
                ShowFeedback(Translate("ValidDurationRange", UserSettings.MaxTaskMinutes), Danger);
                return;
            }
            try
            {
                state.SetTaskDuration(value);
                minutes.Text = value.ToString(CultureInfo.CurrentCulture);
                ShowFeedback(Translate("DefaultDurationSaved"), Muted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowFeedback(Translate("SaveDefaultDurationFailed"), Danger);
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
                ? Translate("GoogleConnectedReadWrite")
                : Translate("GoogleConnectedReadOnly")
            : directGoogle ? Translate("GoogleSignInDescription")
            : Translate("GoogleClientJsonDescription");
        var google = Stack(Text(Translate("GoogleCalendar"), 16, Ink, true), Wrap(googleDescription, 13, Muted));
        var googleButtons = directGoogle
            ? Row(Button(Translate("SignInWithGoogle"), () => ConnectGoogle(null, state.GoogleAuthorization?.CanWrite == true), AccentFill, OnAccent))
            : Row(Button(Translate("ChooseJsonFile"), PickGoogleClient, AccentFill, OnAccent),
                Button("Google Cloud", () => OpenLink(this, "https://console.cloud.google.com/auth/clients"), Backdrop));
        if (state.HasGoogle)
        {
            if (state.GoogleAuthorization?.CanWrite == false)
                googleButtons.Children.Add(Button(Translate("AllowEditing"), () => ConnectGoogle(null, true), Soft, Accent));
            googleButtons.Children.Add(Button(Translate("Disconnect"), () => _ = RunAsync(_ =>
            {
                state.SetGoogle(null);
                return Task.CompletedTask;
            }, Translate("GoogleDisconnected")), Backdrop));
        }
        googleButtons.Margin = new(0, 9, 0, 0);
        google.Children.Add(googleButtons);
        AddCard(google);

        var todoist = Stack(Text("Todoist", 16, Ink, true),
            Wrap(state.HasTodoist ? Translate("TodoistConnectedDescription")
                : Translate("EnterTodoistToken"), 13, Muted));
        var token = new PasswordBox
        {
            Margin = new(0, 8, 0, 0), Padding = new(6), FontSize = 14, Background = Brush(Backdrop),
            Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };
        AutomationProperties.SetName(token, Translate("TodoistApiToken"));
        todoist.Children.Add(token);
        var todoistButtons = Row(
            Button(state.HasTodoist ? Translate("SaveNewToken") : Translate("ConnectTodoist"), () => ConnectTodoist(token), AccentFill, OnAccent),
            Button(Translate("OpenSettings"), () => OpenLink(this, "https://app.todoist.com/app/settings/integrations/developer"), Backdrop));
        if (state.HasTodoist)
            todoistButtons.Children.Add(Button(Translate("Disconnect"), () => _ = RunAsync(_ =>
            {
                state.SetTodoist(null);
                return Task.CompletedTask;
            }, Translate("TodoistDisconnected")), Backdrop));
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
            Title = Translate("ChooseGoogleOAuthClient"),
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
        }, Translate("GoogleConnected"), Translate("FinishSignInInBrowser"));
    }

    private void ConnectTodoist(PasswordBox box)
    {
        var token = box.Password.Trim();
        box.Clear();
        if (token.Length == 0 || token.Contains('\n') || token.Contains('\r'))
        {
            notice = Translate("EnterValidToken");
            error = true;
            Render();
            return;
        }
        _ = RunAsync(async cancel =>
        {
            var tasks = await new Todoist(token).LoadAsync(cancel);
            cancel.ThrowIfCancellationRequested();
            state.SetTodoist(token, tasks);
        }, Translate("TodoistConnected"), Translate("CheckingTodoistAccess"));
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
