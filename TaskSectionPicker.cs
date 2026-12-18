using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static ToDoCal.Localization;
using static ToDoCal.Ui;

namespace ToDoCal;

internal sealed class TaskSectionPicker : StackPanel
{
    private readonly AppState state;
    private readonly ComboBox project;
    private readonly ComboBox section;
    private readonly TextBlock notice;
    private readonly Button retry;
    private readonly string? originalProject;
    private readonly string? originalSection;
    private readonly bool preserveOriginal;
    private readonly bool dark;
    private IReadOnlyList<TodoistSection> available;
    private CancellationTokenSource? request;
    private string? failure;
    private bool loadedSections;
    private bool selectionLost;

    public string? SelectedSectionId => (section.SelectedItem as ComboBoxItem)?.Tag as string;

    public TaskSectionPicker(AppState state, ComboBox project, Entry? source = null, bool dark = false, bool preserveOriginal = false)
    {
        this.state = state;
        this.project = project;
        this.dark = dark;
        originalProject = source?.GroupId;
        originalSection = source?.SectionId;
        this.preserveOriginal = preserveOriginal;
        available = state.CachedTaskSections;
        Margin = new(0, 8, 0, 0);

        var label = Text(Translate("Section"), 12, dark ? LightSecondary : Muted, true);
        label.Margin = new(0, 0, 0, 4);
        Children.Add(label);
        section = new ComboBox
        {
            MinHeight = dark ? 30 : 32, FontSize = dark ? 13 : 14,
            Background = Brush(dark ? Dark : Surface), Foreground = Brush(dark ? LightText : Ink),
            BorderBrush = Brush(dark ? DarkLine : Line)
        };
        AutomationProperties.SetName(section, Translate("Section"));
        Children.Add(section);
        notice = Wrap("", 11, dark ? LightSecondary : Muted);
        notice.Margin = new(0, 4, 0, 0);
        Children.Add(notice);
        retry = Button(Translate("RetrySections"), () => _ = LoadAsync(), dark ? Dark : Surface,
            dark ? LightText : Accent, height: 25, padding: new(6, 0, 6, 0),
            stroke: dark ? DarkLine : Line);
        retry.HorizontalAlignment = HorizontalAlignment.Left;
        retry.Margin = new(0, 4, 0, 0);
        Children.Add(retry);

        Populate((project.SelectedItem as AgendaGroup)?.Id == originalProject ? originalSection : null);
        project.SelectionChanged += (_, _) => Populate(null);
        section.SelectionChanged += (_, _) =>
        {
            if (!selectionLost || section.SelectedIndex <= 0) return;
            selectionLost = false;
            UpdateNotice();
        };
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => request?.Cancel();
    }

    private void Populate(string? preferred)
    {
        selectionLost = false;
        section.Items.Clear();
        section.Items.Add(new ComboBoxItem { Content = Translate("NoSection") });
        section.SelectedIndex = 0;
        if (project.SelectedItem is not AgendaGroup target)
        {
            section.IsEnabled = false;
            UpdateNotice();
            return;
        }

        var choices = available.Where(item => item.ProjectId == target.Id).ToList();
        if ((preserveOriginal || !loadedSections) && target.Id == originalProject &&
            preferred == originalSection && originalSection is { } id &&
            choices.All(item => item.Id != id))
            choices.Add(new(id, target.Id, Translate("CurrentSection")));
        foreach (var choice in choices)
        {
            var row = new ComboBoxItem { Content = choice.Name, Tag = choice.Id };
            section.Items.Add(row);
            if (choice.Id == preferred) section.SelectedItem = row;
        }
        selectionLost = loadedSections && preferred is not null && section.SelectedIndex == 0;
        section.IsEnabled = true;
        UpdateNotice();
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
            var sections = await state.TaskSectionsAsync(current.Token);
            if (request != current || current.IsCancellationRequested) return;
            var selected = SelectedSectionId;
            available = sections;
            loadedSections = true;
            Populate(selected);
        }
        catch (Exception ex) when (!current.IsCancellationRequested)
        {
            if (request == current) failure = Translate("LoadSectionsFailed") + Api.UserError(ex);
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
        var message = failure ?? (request is not null || !loadedSections ? Translate("LoadingSections") :
            selectionLost ? Translate("SectionNoLongerAvailable") : section.Items.Count <= 1 ? Translate("ProjectHasNoSections") : null);
        notice.Text = message ?? "";
        notice.Foreground = Brush(failure is not null || selectionLost
            ? (dark ? "#FFADBC" : Danger) : (dark ? LightSecondary : Muted));
        notice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        retry.Visibility = failure is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
