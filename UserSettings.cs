using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToDoCal;

internal enum ThemeAccent { Purple, Blue, Teal, Green, Orange, Rose }
internal enum AppTheme { Light, Dark, Black }
internal sealed record SavedView(Guid Id, string Name, bool Demo, Dictionary<string, bool> VisibleGroups, bool ShowCompletedTasks);
internal sealed record MainWindowSize(double Width, double Height, bool Maximized = false)
{
    public bool IsValid() => double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;
}
internal sealed record CalendarLayout(AgendaView View = AgendaView.ThreeDays, bool CalendarsExpanded = false,
    bool ProjectsExpanded = false, bool PlanningOpen = false, int PlanningTab = 0, double PlanningWidth = 0,
    double? TimelineOffset = null, DateTime? FocusedDate = null);

internal sealed record UserSettings(bool DarkMode = false, Dictionary<string, bool>? VisibleGroups = null,
    int WorkStartMinutes = UserSettings.DefaultWorkStart, int WorkEndMinutes = UserSettings.DefaultWorkEnd,
    bool HideWeekends = false, int TaskDurationMinutes = UserSettings.DefaultTaskMinutes,
    int TimelineZoom = UserSettings.DefaultZoom, ThemeAccent AccentColor = ThemeAccent.Purple,
    bool ShowCompletedTasks = true, List<SavedView>? SavedViews = null, Guid? ActiveSavedViewId = null,
    Dictionary<string, List<WorkBlock>>? WorkBlocks = null, AppLanguage Language = AppLanguage.Czech,
    AppTheme? Theme = null, PlanningOrder TaskOrder = PlanningOrder.Date, bool GroupTasksByProject = false,
    int TimelineFontPercent = UserSettings.DefaultFontPercent, int MonthFontPercent = UserSettings.DefaultFontPercent,
    MainWindowSize? WindowSize = null, CalendarLayout? Layout = null)
{
    [JsonIgnore]
    public AppTheme AppearanceMode => Theme ?? (DarkMode ? AppTheme.Dark : AppTheme.Light);

    [JsonIgnore]
    public bool UsesDarkControls => AppearanceMode != AppTheme.Light;

    public const int DefaultZoom = 100;
    public static IReadOnlyList<int> TimelineZoomLevels { get; } = [75, 100, 125, 150, 200];
    public const int DefaultFontPercent = 100;
    public static IReadOnlyList<int> CalendarFontLevels { get; } = [80, 90, 100, 110, 120, 130, 140, 150];
    public const int DefaultWorkStart = 8 * 60;
    public const int DefaultWorkEnd = 17 * 60;
    public const int DefaultTaskMinutes = 30;
    public const int MaxTaskMinutes = 24 * 60;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ToDoCal", "settings.json");

    public static bool ValidWorkHours(int start, int end) => start >= 0 && start < end && end <= 24 * 60;
    public static bool ValidTaskDuration(int minutes) => minutes is >= 1 and <= MaxTaskMinutes;

    public static UserSettings Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? new();
            if (!ValidWorkHours(settings.WorkStartMinutes, settings.WorkEndMinutes))
                settings = settings with { WorkStartMinutes = DefaultWorkStart, WorkEndMinutes = DefaultWorkEnd };
            if (!ValidTaskDuration(settings.TaskDurationMinutes))
                settings = settings with { TaskDurationMinutes = DefaultTaskMinutes };
            if (!TimelineZoomLevels.Contains(settings.TimelineZoom))
                settings = settings with { TimelineZoom = DefaultZoom };
            if (!CalendarFontLevels.Contains(settings.TimelineFontPercent))
                settings = settings with { TimelineFontPercent = DefaultFontPercent };
            if (!CalendarFontLevels.Contains(settings.MonthFontPercent))
                settings = settings with { MonthFontPercent = DefaultFontPercent };
            if (!Enum.IsDefined(settings.AccentColor)) settings = settings with { AccentColor = ThemeAccent.Purple };
            if (settings.Theme is { } theme && !Enum.IsDefined(theme)) settings = settings with { Theme = null };
            if (!Enum.IsDefined(settings.Language)) settings = settings with { Language = AppLanguage.Czech };
            if (!Enum.IsDefined(settings.TaskOrder)) settings = settings with { TaskOrder = PlanningOrder.Date };
            if (settings.Layout is { } layout)
            {
                settings = settings with { Layout = layout with
                {
                    View = Enum.IsDefined(layout.View) ? layout.View : AgendaView.ThreeDays,
                    PlanningTab = Math.Clamp(layout.PlanningTab, 0, 2),
                    PlanningWidth = double.IsFinite(layout.PlanningWidth) ? Math.Clamp(layout.PlanningWidth, 0, 700) : 0,
                    TimelineOffset = layout.TimelineOffset is { } offset && double.IsFinite(offset) && offset >= 0 ? offset : null,
                    FocusedDate = layout.FocusedDate is { Year: >= 1900 and <= 9998 } day ? day.Date : null
                } };
            }
            if (settings.SavedViews is { } views)
            {
                settings = settings with
                {
                    SavedViews = views.Where(view => view is { VisibleGroups: not null } && view.Id != Guid.Empty &&
                        !string.IsNullOrWhiteSpace(view.Name)).DistinctBy(view => view.Id).ToList()
                };
            }
            return settings;
        }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
