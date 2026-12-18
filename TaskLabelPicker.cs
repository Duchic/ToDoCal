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
using static ToDoCal.Localization;
using static ToDoCal.Ui;

namespace ToDoCal;

internal sealed class TaskLabelPicker : StackPanel
{
    private readonly AppState state;
    private readonly List<string> selected;
    private readonly TextBlock summary;
    private readonly Button toggle;
    private readonly Popup popup;
    private readonly Border menu;
    private readonly TextBox search;
    private readonly StackPanel options = Stack();
    private readonly TextBlock notice = Wrap("", 11, Muted);
    private readonly Button add;
    private readonly Button retry;
    private IReadOnlyList<TodoistLabel> available;
    private CancellationTokenSource? request;
    private string? failure;
    private bool loadedLabels;

    public IReadOnlyList<string> SelectedLabels => selected.ToArray();

    public TaskLabelPicker(AppState state, IReadOnlyList<string>? initial)
    {
        this.state = state;
        selected = (initial ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).ToList();
        available = state.CachedTaskLabels;
        Margin = new(0, 8, 0, 0);

        var label = Text(Translate("TaskLabelsPicker"), 12, Muted, true);
        label.Margin = new(0, 0, 0, 4);
        Children.Add(label);
        summary = Text("", 13, Ink);
        var display = Columns(Fill, GridLength.Auto);
        Put(display, summary, 0);
        Put(display, Text("⌄", 14, Muted), 1);
        toggle = Button(Translate("ChooseTaskLabels"), Toggle, Surface, Ink, height: 32, padding: new(7, 0, 7, 0), stroke: Line);
        toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
        toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        toggle.Content = display;
        AutomationProperties.SetName(toggle, Translate("TaskLabelsPicker"));
        Children.Add(toggle);

        search = new TextBox
        {
            MinHeight = 32, Padding = new(6, 4, 6, 4), FontSize = 13, MaxLength = 128,
            Background = Brush(Surface), Foreground = Brush(Ink), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };
        AutomationProperties.SetName(search, Translate("FindTaskLabel"));
        var searchLabel = Text(Translate("FindTaskLabel"), 11, Muted, true);
        searchLabel.Margin = new(0, 0, 0, 4);
        notice.Margin = new(0, 6, 0, 3);
        retry = Button(Translate("RetryLabels"), () => _ = LoadAsync(), Surface, Accent, height: 25, stroke: Line);
        retry.HorizontalAlignment = HorizontalAlignment.Left;
        retry.Margin = new(0, 0, 0, 5);
        add = Button(Translate("UseNewLabel"), AddLabel, Surface, Accent, height: 29, stroke: Line);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new(0, 5, 0, 0);
        var scroll = Scroll(options);
        scroll.MaxHeight = 216;
        scroll.Margin = new(0, 5, 0, 0);
        var done = Button(Translate("FinishLabelSelection"), ClosePicker, AccentFill, OnAccent, height: 29);
        done.HorizontalAlignment = HorizontalAlignment.Right;
        done.Margin = new(0, 8, 0, 0);
        menu = Box(Stack(searchLabel, search, notice, retry, scroll, add, done), Surface, 7, new(9), Line);
        menu.Resources.MergedDictionaries.Add(FluentTheme(state.Preferences.UsesDarkControls));
        menu.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            ClosePicker();
            e.Handled = true;
        };
        popup = new Popup
        {
            Child = menu, PlacementTarget = toggle, Placement = PlacementMode.Bottom,
            AllowsTransparency = true, StaysOpen = false
        };
        // Keep the popup owned by the editor's visual tree.
        Children.Add(popup);
        popup.Opened += (_, _) => { search.Focus(); };
        toggle.SizeChanged += (_, e) => menu.Width = e.NewSize.Width;
        search.TextChanged += (_, _) => RebuildOptions();
        IsEnabledChanged += (_, _) => { if (!IsEnabled) popup.IsOpen = false; };
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => { popup.IsOpen = false; request?.Cancel(); };
        UpdateSummary();
        RebuildOptions();
    }

    private void Toggle()
    {
        if (popup.IsOpen)
        {
            ClosePicker();
            return;
        }
        menu.Width = Math.Max(1, toggle.ActualWidth);
        search.Clear();
        RebuildOptions();
        popup.IsOpen = true;
    }

    private void ClosePicker()
    {
        popup.IsOpen = false;
        toggle.Focus();
    }

    private void UpdateSummary()
    {
        var text = selected.Count == 0 ? Translate("ChooseTaskLabels") : string.Join(", ", selected);
        summary.Text = text;
        summary.Foreground = Brush(selected.Count == 0 ? Muted : Ink);
        toggle.ToolTip = text;
        AutomationProperties.SetItemStatus(toggle, selected.Count == 0 ? Translate("NoTaskLabels") : text);
    }

    private void RebuildOptions()
    {
        var names = available.Concat(selected.Select(name => new TodoistLabel(name)))
            .DistinctBy(label => label.Name, StringComparer.Ordinal).OrderBy(label => label.Name, StringComparer.Create(Culture, true)).ToArray();
        var filter = search.Text.Trim();
        options.Children.Clear();
        foreach (var label in names.Where(label => filter.Length == 0 ||
            CultureInfo.InvariantCulture.CompareInfo.IndexOf(label.Name, filter, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
        {
            var dot = Box(background: label.Color ?? Muted, radius: 4);
            dot.Width = dot.Height = 8;
            dot.Margin = new(0, 0, 7, 0);
            var description = Columns(GridLength.Auto, Fill);
            Put(description, dot, 0);
            Put(description, Wrap(label.Name, 13, Ink), 1);
            var check = new CheckBox
            {
                Content = description, IsChecked = selected.Contains(label.Name, StringComparer.Ordinal),
                Margin = new(2, 2, 0, 2), Padding = new(4, 0, 0, 0), Foreground = Brush(Ink)
            };
            AutomationProperties.SetName(check, label.Name);
            check.Checked += (_, _) => { if (!selected.Contains(label.Name, StringComparer.Ordinal)) selected.Add(label.Name); UpdateSummary(); };
            check.Unchecked += (_, _) => { selected.Remove(label.Name); UpdateSummary(); };
            options.Children.Add(check);
        }
        if (options.Children.Count == 0 && filter.Length > 0) options.Children.Add(Wrap(Translate("NoMatchingLabels"), 12, Muted));
        add.Visibility = filter.Length > 0 && !names.Any(label => label.Name.Equals(filter, StringComparison.OrdinalIgnoreCase))
            ? Visibility.Visible : Visibility.Collapsed;
        add.Content = Text(Translate("UseNewLabelNamed", filter), 12, Accent, true);
        UpdateNotice();
    }

    private void AddLabel()
    {
        var name = search.Text.Trim();
        if (name.Length == 0 || selected.Contains(name, StringComparer.Ordinal)) return;
        selected.Add(name);
        UpdateSummary();
        search.Clear();
        RebuildOptions();
    }

    private async Task LoadAsync()
    {
        request?.Cancel();
        using var current = new CancellationTokenSource();
        request = current;
        failure = null;
        UpdateNotice();
        try
        {
            var result = await state.TaskLabelsAsync(current.Token);
            if (request != current || current.IsCancellationRequested) return;
            available = result.Labels;
            failure = result.Warning;
            loadedLabels = true;
            RebuildOptions();
        }
        catch (Exception ex) when (!current.IsCancellationRequested)
        {
            if (request == current) failure = Api.UserError(ex);
        }
        catch (Exception) when (current.IsCancellationRequested) { }
        finally
        {
            if (request == current)
            {
                request = null;
                UpdateNotice();
            }
        }
    }

    private void UpdateNotice()
    {
        var message = failure is not null ? Translate("LoadLabelsFailed") + " " + failure :
            request is not null || !loadedLabels ? Translate("LoadingLabels") :
            available.Count == 0 && selected.Count == 0 ? Translate("NoSavedTaskLabels") : null;
        notice.Text = message ?? "";
        notice.Foreground = Brush(failure is null ? Muted : Danger);
        notice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        retry.Visibility = failure is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
