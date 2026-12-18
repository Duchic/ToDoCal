using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed class App : Application
{
    [STAThread]
    private static void Main()
    {
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ToDoCal.Open");
        using var instance = new Mutex(true, @"Local\ToDoCal", out var first);
        if (!first)
        {
            wake.Set();
            return;
        }
        var application = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.RunDesktop(wake);
    }

    private void RunDesktop(EventWaitHandle wake)
    {
        var state = new AppState();
        var main = new MainWindow(state);
        var mini = new TrayWindow(state, ActivateMain, OpenAccounts);
        main.TrayRequested += mini.Toggle;
        using var shortcut = new GlobalTaskShortcut(main, mini.ShowQuickEntry);
        using var iconStream = AppIcon.Open();
        using var icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize);
        using var tray = new Forms.NotifyIcon { Icon = icon, Text = Translate("TrayTitle"), Visible = true };
        using var menu = new Forms.ContextMenuStrip();
        var dailyOverview = menu.Items.Add(Translate("DailyOverview"), null, (_, _) => mini.Toggle());
        var quickAdd = new Forms.ToolStripMenuItem(Translate("QuickAddTask"), null, (_, _) => mini.ShowQuickEntry());
        menu.Items.Add(quickAdd);
        menu.Opening += (_, _) => quickAdd.ShortcutKeyDisplayString = shortcut.Registered ? GlobalTaskShortcut.DisplayName : "";
        var openToDoCal = menu.Items.Add(Translate("OpenToDoCal"), null, (_, _) => ShowMain());
        var accounts = menu.Items.Add(Translate("Accounts"), null, (_, _) =>
        {
            mini.Hide();
            OpenAccounts();
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        var exit = menu.Items.Add(Translate("ExitToDoCal"), null, (_, _) => Shutdown());
        state.LanguageChanged += () =>
        {
            tray.Text = Translate("TrayTitle");
            dailyOverview.Text = Translate("DailyOverview");
            quickAdd.Text = Translate("QuickAddTask");
            openToDoCal.Text = Translate("OpenToDoCal");
            accounts.Text = Translate("Accounts");
            exit.Text = Translate("ExitToDoCal");
        };
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) mini.Toggle(); };
        StateChangedSetup();

        var activation = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) =>
            Dispatcher.BeginInvoke(() => ShowMain()), null, Timeout.Infinite, false);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        var ticks = 0;
        var date = DateTime.Today;
        timer.Tick += async (_, _) =>
        {
            if (date != DateTime.Today)
            {
                var previous = date;
                date = DateTime.Today;
                main.OnMidnight(previous);
                mini.OnMidnight(previous);
            }
            main.UpdateClock();
            mini.UpdateClock();
            if (++ticks % 5 == 0) await RefreshAsync();
        };
        timer.Start();
        SessionEnding += (_, _) => main.SaveWindowSize();
        Exit += (_, _) =>
        {
            timer.Stop();
            shortcut.Dispose();
            tray.Visible = false;
        };
        Run(main);
        activation.Unregister(null);

        void ShowMain()
        {
            mini.Hide();
            ActivateMain();
        }

        void ActivateMain()
        {
            main.Show();
            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
            main.Activate();
        }

        void OpenAccounts()
        {
            ActivateMain();
            main.OpenSettings(SettingsPage.Accounts);
        }

        async Task RefreshAsync()
        {
            await Task.WhenAll(state.ReloadTasksAsync(), main.RefreshAsync(), mini.RefreshIfOpenAsync());
        }

        void StateChangedSetup()
        {
            main.Loaded += async (_, _) => await RefreshAsync();
            main.Closing += (_, e) =>
            {
                if (Dispatcher.HasShutdownStarted) return;
                e.Cancel = true;
                main.Hide();
            };
            main.RefreshRequested += async () => await RefreshAsync();
        }
    }
}

internal sealed class AppState
{
    private readonly string settingsPath;
    private CancellationTokenSource? taskRequest;
    private CancellationTokenSource? completedRequest;
    private List<Entry> tasks = [];
    private List<Entry> remoteCompleted = [];
    private readonly Dictionary<string, (Entry Occurrence, Entry Next)> recurringCompletions = [];
    private CompletionHistory completionHistory;
    private string? workBlockAccount;
    private List<WorkBlock> demoBlocks = [];
    private List<AgendaGroup> calendars = [];
    private List<AgendaGroup> projects = [];
    private Dictionary<string, TodoistSection> taskSections = [];
    private List<TodoistLabel> personalLabels = [];
    private List<TodoistLabel> sharedLabels = [];
    private readonly HashSet<string> demoCompleted = [];
    private readonly Dictionary<string, Entry> demoEdits = [];
    private readonly HashSet<string> pending = [];
    private readonly HashSet<string> batchPending = [];
    private Todoist? todoist;
    private GoogleCalendar? google;
    private bool demo;

    public event Action? Changed;
    public event Action? LanguageChanged;
    public event Action? AccountsChanged;
    public event Action? CalendarChanged;
    public event Action? WorkHoursChanged;
    public event Action? CompletedVisibilityChanged;
    public event Action<Entry>? EventSaved;
    public string? TodoistError { get; private set; }
    public string? StorageError { get; }
    public string? ActionError { get; private set; }
    public Entry? LastCompletedTask { get; private set; }
    public bool LoadingTasks => taskRequest is not null;
    public bool HasTodoist => todoist is not null;
    public bool HasGoogle => google is not null;
    public bool Demo => demo;
    public GoogleAccount? GoogleAuthorization { get; private set; }
    public bool CanWriteGoogle => demo || GoogleAuthorization?.CanWrite == true;
    public UserSettings Preferences { get; private set; }
    public IEnumerable<SavedView> SavedViews => (Preferences.SavedViews ?? []).Where(view => view.Demo == Demo);
    public IEnumerable<Entry> Tasks => (demo ? demoEdits.Values.Where(x => x.IsTask && !demoCompleted.Contains(x.Id)) : tasks)
        .Where(IsVisible);
    public IReadOnlyList<AgendaGroup> Calendars => demo ? Agenda.DemoCalendars : calendars;
    public IReadOnlyList<AgendaGroup> Projects => demo ? Agenda.DemoProjects : projects;
    public GoogleCalendar? Calendar => demo ? null : google;

    public AppState(string? settingsPath = null)
    {
        this.settingsPath = settingsPath ?? UserSettings.DefaultPath;
        Preferences = UserSettings.Load(this.settingsPath);
        UseLanguage(Preferences.Language);
        Ui.ApplyTheme(Preferences.AppearanceMode, Preferences.AccentColor);
        string? storedTodoist = null;
        try
        {
            storedTodoist = AccountStore.Read<string>("Todoist");
            if (storedTodoist is not null) todoist = new(storedTodoist);
            GoogleAuthorization = AccountStore.Read<GoogleAccount>("Google");
            if (GoogleAuthorization is { } account) google = new(account);
        }
        catch (Exception ex) { StorageError = Api.UserError(ex); }
        completionHistory = new(this.settingsPath, storedTodoist);
        workBlockAccount = WorkBlockAccount(storedTodoist);
        demo = !HasGoogle && !HasTodoist;
    }

    public void SetAppearance(AppTheme mode, ThemeAccent accent)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!Enum.IsDefined(accent)) throw new ArgumentOutOfRangeException(nameof(accent));
        if (Preferences.AppearanceMode == mode && Preferences.AccentColor == accent) return;
        var updated = Preferences with { Theme = mode, DarkMode = mode != AppTheme.Light, AccentColor = accent };
        updated.Save(settingsPath);
        Preferences = updated;
        Ui.ApplyTheme(mode, accent);
        Changed?.Invoke();
    }

    public void SetLanguage(AppLanguage language)
    {
        if (!Enum.IsDefined(language)) throw new ArgumentOutOfRangeException(nameof(language));
        if (language == Preferences.Language) return;
        var updated = Preferences with { Language = language };
        updated.Save(settingsPath);
        Preferences = updated;
        UseLanguage(language);
        ActionError = TodoistError = null;
        LanguageChanged?.Invoke();
        Changed?.Invoke();
    }

    public void SetWorkHours(int start, int end, bool hideWeekends)
    {
        if (!UserSettings.ValidWorkHours(start, end)) throw new ArgumentOutOfRangeException(nameof(end));
        var updated = Preferences with { WorkStartMinutes = start, WorkEndMinutes = end, HideWeekends = hideWeekends };
        if (updated == Preferences) return;
        updated.Save(settingsPath);
        Preferences = updated;
        WorkHoursChanged?.Invoke();
    }

    public void SetTaskDuration(int minutes)
    {
        if (!UserSettings.ValidTaskDuration(minutes)) throw new ArgumentOutOfRangeException(nameof(minutes));
        if (minutes == Preferences.TaskDurationMinutes) return;
        var updated = Preferences with { TaskDurationMinutes = minutes };
        updated.Save(settingsPath);
        Preferences = updated;
    }

    public string? SetTimelineZoom(int percent)
    {
        if (percent == Preferences.TimelineZoom) return null;
        var updated = Preferences with { TimelineZoom = percent };
        try { updated.Save(settingsPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return Translate("SaveZoomFailed");
        }
        Preferences = updated;
        return null;
    }

    public void SetCalendarFontSizes(int timeline, int month)
    {
        if (!UserSettings.CalendarFontLevels.Contains(timeline)) throw new ArgumentOutOfRangeException(nameof(timeline));
        if (!UserSettings.CalendarFontLevels.Contains(month)) throw new ArgumentOutOfRangeException(nameof(month));
        var updated = Preferences with { TimelineFontPercent = timeline, MonthFontPercent = month };
        if (updated == Preferences) return;
        updated.Save(settingsPath);
        Preferences = updated;
        Changed?.Invoke();
    }

    public void SaveWindowSize(MainWindowSize size, CalendarLayout layout)
    {
        if (!size.IsValid()) return;
        var updated = Preferences with { WindowSize = size, Layout = layout };
        if (updated == Preferences) return;
        try { updated.Save(settingsPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return; }
        Preferences = updated;
    }

    public void SetCompletedVisibility(bool visible)
    {
        if (visible == Preferences.ShowCompletedTasks) return;
        var updated = Preferences with { ShowCompletedTasks = visible, ActiveSavedViewId = null };
        updated.Save(settingsPath);
        Preferences = updated;
        CompletedVisibilityChanged?.Invoke();
        Changed?.Invoke();
    }

    public void SetPlanningOrder(PlanningOrder order, bool groupByProject)
    {
        var updated = Preferences with { TaskOrder = order, GroupTasksByProject = groupByProject };
        if (updated == Preferences) return;
        try
        {
            updated.Save(settingsPath);
            Preferences = updated;
            ActionError = null;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ActionError = Translate("SavePlanningOrderFailed");
        }
        Changed?.Invoke();
    }

    public void SetGoogle(GoogleAccount? account)
    {
        AccountStore.Save("Google", account);
        GoogleAuthorization = account;
        google = account is null ? null : new(account);
        calendars = [];
        SetDemo(!HasGoogle && !HasTodoist);
    }

    public void SetTodoist(string? token, TodoistSnapshot? initial = null)
    {
        AccountStore.Save("Todoist", token);
        todoist = token is null ? null : new(token);
        completionHistory = new(settingsPath, token);
        workBlockAccount = WorkBlockAccount(token);
        remoteCompleted = [];
        tasks = initial?.Tasks ?? [];
        projects = initial?.Projects ?? [];
        taskSections = initial?.Sections?.ToDictionary(section => section.Id) ?? [];
        personalLabels = [];
        sharedLabels = [];
        TodoistError = null;
        SetDemo(!HasGoogle && !HasTodoist);
    }

    public void SetDemo(bool enabled)
    {
        taskRequest?.Cancel();
        taskRequest = null;
        completedRequest?.Cancel();
        completedRequest = null;
        demo = enabled;
        LastCompletedTask = null;
        recurringCompletions.Clear();
        ActionError = null;
        AccountsChanged?.Invoke();
        Changed?.Invoke();
    }

    public bool IsVisible(AgendaGroup group, bool task) =>
        Preferences.VisibleGroups?.GetValueOrDefault(GroupKey(group.Id, task), group.Visible) ?? group.Visible;

    private bool IsVisible(Entry item) => IsVisible(item.GroupId, item.IsTask);

    private bool IsVisible(string? id, bool task)
    {
        if (id is null) return true;
        var groups = task ? Projects : Calendars;
        var group = groups.FirstOrDefault(x => x.Id == id);
        return group is not null ? IsVisible(group, task)
            : Preferences.VisibleGroups?.GetValueOrDefault(GroupKey(id, task), true) ?? true;
    }

    private string GroupModePrefix => demo ? "demo/" : "live/";
    private string GroupKey(string id, bool task) => $"{GroupModePrefix}{(task ? "todoist" : "google")}/{id}";

    public void SetGroupVisibility(AgendaGroup group, bool task, bool visible)
    {
        try
        {
            Dictionary<string, bool> filters = Preferences.VisibleGroups is { } existing ? new(existing) : [];
            filters[GroupKey(group.Id, task)] = visible;
            var updated = Preferences with { VisibleGroups = filters, ActiveSavedViewId = null };
            updated.Save(settingsPath);
            Preferences = updated;
            ActionError = null;
            if (!task) CalendarChanged?.Invoke();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ActionError = Translate("SaveSourceFiltersFailed");
        }
        Changed?.Invoke();
    }

    public string? SaveView(string name) => StoreView(
        new(Guid.NewGuid(), name.Trim(), Demo, CurrentViewFilters(), Preferences.ShowCompletedTasks), apply: true);

    public string? RenameView(SavedView view, string name) => StoreView(view with { Name = name.Trim() }, apply: false);

    public string? UpdateView(SavedView view) => StoreView(view with
    {
        VisibleGroups = CurrentViewFilters(), ShowCompletedTasks = Preferences.ShowCompletedTasks
    }, apply: true);

    public string? UseView(SavedView view) => Preferences.ActiveSavedViewId == view.Id
        ? null : ApplyView(view, Preferences);

    public string? RemoveView(SavedView view) => SaveViewSettings(Preferences with
    {
        SavedViews = Preferences.SavedViews?.Where(saved => saved.Id != view.Id).ToList(),
        ActiveSavedViewId = Preferences.ActiveSavedViewId == view.Id ? null : Preferences.ActiveSavedViewId
    });

    private Dictionary<string, bool> CurrentViewFilters()
    {
        var filters = (Preferences.VisibleGroups ?? []).Where(pair =>
            pair.Key.StartsWith(GroupModePrefix, StringComparison.Ordinal)).ToDictionary();
        foreach (var calendar in Calendars) filters[GroupKey(calendar.Id, false)] = IsVisible(calendar, false);
        foreach (var project in Projects) filters[GroupKey(project.Id, true)] = IsVisible(project, true);
        return filters;
    }

    private string? StoreView(SavedView view, bool apply)
    {
        if (view.Name.Length == 0) return Translate("EnterViewName");
        if (SavedViews.Any(saved => saved.Id != view.Id &&
            string.Equals(saved.Name, view.Name, StringComparison.OrdinalIgnoreCase))) return Translate("ViewNameAlreadyUsed");

        var views = Preferences.SavedViews?.ToList() ?? [];
        var index = views.FindIndex(saved => saved.Id == view.Id);
        if (index >= 0) views[index] = view;
        else views.Add(view);
        var updated = Preferences with { SavedViews = views };
        return apply ? ApplyView(view, updated) : SaveViewSettings(updated);
    }

    private string? ApplyView(SavedView view, UserSettings updated)
    {
        var filters = (Preferences.VisibleGroups ?? []).Where(pair =>
            !pair.Key.StartsWith(GroupModePrefix, StringComparison.Ordinal)).ToDictionary();
        foreach (var (key, visible) in view.VisibleGroups) filters[key] = visible;
        var calendarChanged = !Demo && Calendars.Any(calendar => IsVisible(calendar, false) !=
            filters.GetValueOrDefault(GroupKey(calendar.Id, false), calendar.Visible));
        return SaveViewSettings(updated with
        {
            VisibleGroups = filters, ShowCompletedTasks = view.ShowCompletedTasks, ActiveSavedViewId = view.Id
        }, calendarChanged);
    }

    private string? SaveViewSettings(UserSettings updated, bool calendarChanged = false)
    {
        try { updated.Save(settingsPath); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            return Translate("SaveViewChangesFailed");
        }
        var completedChanged = Preferences.ShowCompletedTasks != updated.ShowCompletedTasks;
        Preferences = updated;
        if (calendarChanged) CalendarChanged?.Invoke();
        if (completedChanged) CompletedVisibilityChanged?.Invoke();
        Changed?.Invoke();
        return null;
    }

    public void SetCalendars(GoogleCalendar source, List<AgendaGroup> groups)
    {
        if (source != Calendar) return;
        calendars = groups;
    }

    private IEnumerable<Entry> OpenEntries(DayRange range, IEnumerable<Entry> events) => demo
        ? Agenda.Demo(range, DateTime.Today).Where(x => !demoEdits.ContainsKey(x.Id))
            .Concat(demoEdits.Values).Where(x => !demoCompleted.Contains(x.Id))
        : events.Concat(tasks);

    public IEnumerable<Entry> GetEntries(DayRange range, IEnumerable<Entry> events) =>
        OpenEntries(range, events).Where(item => InRange(item, range) && IsVisible(item));

    public IEnumerable<Entry> CalendarItems(DayRange range, IEnumerable<Entry> events) =>
        OpenEntries(range, events).Where(IsVisible).SelectMany(item => ScheduledCards(item, range));

    public IEnumerable<Entry> ScheduledCards(Entry item, DayRange range)
    {
        var blocks = WorkBlocksFor(item);
        return blocks.Count == 0 ? InRange(item, range) ? [item] : [] :
            blocks.Where(block => block.Start < range.End && block.End > range.Start).Select(block => block.On(item));
    }

    public IEnumerable<Entry> SearchableEntries(DayRange range, IEnumerable<Entry> events) => demo
        ? GetEntries(range, []).Concat(Tasks.Where(task => !InRange(task, range)))
        : events.Where(IsVisible).Concat(Tasks);

    public IEnumerable<Entry> CompletedTasks(DayRange range, bool includeHidden = false, IEnumerable<Entry>? archive = null)
    {
        if (!includeHidden && !Preferences.ShowCompletedTasks) return [];
        if (demo)
            return Agenda.Demo(range, DateTime.Today).Where(item => !demoEdits.ContainsKey(item.Id))
                .Concat(demoEdits.Values).Where(item => demoCompleted.Contains(item.Id) && VisibleInRange(item))
                .Select(item => item with { Completed = true });

        var open = tasks.Select(CompletionHistory.Key).ToHashSet();
        var names = projects.ToDictionary(project => project.Id, project => project.Name);
        return (archive ?? remoteCompleted).Concat(completionHistory.Entries).DistinctBy(CompletionHistory.Key)
            .Where(item => !open.Contains(CompletionHistory.Key(item)) && VisibleInRange(item))
            .Select(item => item.GroupId is { } id && names.TryGetValue(id, out var name) ? item with { Source = name } : item);

        bool VisibleInRange(Entry item) => IsVisible(item) && (ScheduledCards(item, range).Any() ||
            item.Deadline is { } deadline && deadline.Date >= range.Start && deadline.Date < range.End);
    }

    public async Task<(IReadOnlyList<ProjectWorkload> Projects, string? Warning)> LoadProjectHoursAsync(DayRange range, CancellationToken cancel)
    {
        var source = todoist;
        var useDemo = demo;
        List<Entry>? archived = null;
        string? warning = null;
        if (!demo && source is not null)
        {
            try { archived = await source.LoadCompletedAsync(range, projects, cancel); }
            catch (Exception ex) when (!cancel.IsCancellationRequested)
            {
                warning = Translate("WorkloadHistoryIncomplete") + " " + Api.UserError(ex);
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (source != todoist || useDemo != demo) throw new InvalidOperationException(Translate("TodoistConnectionChanged"));
        var cards = CalendarItems(range, []).Concat(CompletedTasks(range, includeHidden: true, archive: archived)
            .SelectMany(item => ScheduledCards(item, range)));
        return (Agenda.ProjectHours(range, cards), warning);
    }

    public async Task<TodoistStatistics> LoadTodoistStatisticsAsync(DayRange range, CancellationToken cancel)
    {
        var source = todoist;
        var useDemo = demo;
        var today = DateTime.Today;
        var workloadTask = LoadProjectHoursAsync(range, cancel);
        var archiveTask = ReadHistory<Entry>(() => source!.LoadCompletedByCompletionDateAsync(range, projects, cancel));
        var activityTask = ReadHistory<TaskActivity>(() => source!.LoadCompletionActivityAsync(range, cancel));
        await Task.WhenAll(workloadTask, archiveTask, activityTask);
        cancel.ThrowIfCancellationRequested();
        if (source != todoist || useDemo != demo) throw new InvalidOperationException(Translate("TodoistConnectionChanged"));

        var workload = await workloadTask;
        var archive = await archiveTask;
        var activity = await activityTask;
        var active = demo ? OpenEntries(new(today.AddDays(-7), 15), []).Where(item => item.IsTask).ToArray() : tasks.ToArray();
        var local = demo ? demoEdits.Values.Where(item => demoCompleted.Contains(item.Id)) :
            completionHistory.Entries.Concat(remoteCompleted);
        var history = archive.Values.Concat(local);
        var warnings = new[] { workload.Warning, archive.Warning, activity.Warning, TodoistError,
            !demo && source is null ? Translate("ConnectTodoistInSettings") : null }.OfType<string>().Distinct().ToArray();
        return TodoistStatisticsCalculator.Calculate(range, today, active, history, activity.Values, workload.Projects,
            Projects, id => IsVisible(id, true), warnings.Length == 0 ? null : string.Join("\n", warnings));

        async Task<(List<T> Values, string? Warning)> ReadHistory<T>(Func<Task<List<T>>> load)
        {
            if (source is null || useDemo) return ([], null);
            try { return (await load(), null); }
            catch (Exception ex) when (!cancel.IsCancellationRequested)
            {
                return ([], Translate("CompletionStatisticsIncomplete") + " " + Api.UserError(ex));
            }
        }
    }

    public IEnumerable<Entry> Subtasks(Entry parent, IEnumerable<Entry> archived)
    {
        var known = demo ? demoEdits.Values.Select(task => task with { Completed = demoCompleted.Contains(task.Id) })
            : tasks.Concat(completionHistory.Entries).Concat(remoteCompleted).Concat(archived);
        return known.Where(task => task.IsTask && task.ParentId == parent.Id).DistinctBy(task => task.Id);
    }

    public async Task<List<Entry>> LoadCompletedSubtasksAsync(Entry parent, CancellationToken cancel)
    {
        if (demo || todoist is not { } current) return [];
        var subtasks = await current.LoadCompletedSubtasksAsync(parent, projects, cancel);
        return !demo && todoist == current ? subtasks : [];
    }

    public async Task RefreshOpenSubtasksAsync(Entry parent, CancellationToken cancel)
    {
        if (demo || todoist is not { } current) return;
        var previous = tasks.Where(task => task.ParentId == parent.Id).ToArray();
        var updated = await current.LoadOpenSubtasksAsync(parent, projects, cancel);
        if (demo || todoist != current || cancel.IsCancellationRequested ||
            !previous.SequenceEqual(tasks.Where(task => task.ParentId == parent.Id))) return;
        tasks.RemoveAll(task => task.ParentId == parent.Id && !IsPending(task));
        var known = tasks.Select(task => task.Id).ToHashSet();
        tasks.AddRange(updated.Where(task => !IsPending(task) && known.Add(task.Id)));
        Changed?.Invoke();
    }

    public async Task LoadCompletedAsync(DayRange range)
    {
        completedRequest?.Cancel();
        completedRequest = null;
        if (!Preferences.ShowCompletedTasks || demo || todoist is not { } current) return;
        using var request = new CancellationTokenSource();
        completedRequest = request;
        try
        {
            var completed = await current.LoadCompletedAsync(range, projects, request.Token);
            if (request.IsCancellationRequested) return;
            remoteCompleted = completed;
        }
        catch (Exception)
        {
            // Locally confirmed completions remain available when Todoist history cannot be loaded.
            return;
        }
        finally
        {
            if (completedRequest == request) completedRequest = null;
        }
        Changed?.Invoke();
    }

    public static bool InRange(Entry entry, DayRange range) => entry.Start is { } start && start < range.End &&
        (start >= range.Start || entry.End is { } end && end > range.Start);

    public bool CanEdit(Entry item) => !item.Completed && item.Editable && (item.IsTask ? demo || HasTodoist : CanWriteGoogle);

    public bool CanReopen(Entry item)
    {
        if (!item.IsTask || !item.Completed || !item.Editable) return false;
        if (demo) return demoCompleted.Contains(item.Id);
        if (!HasTodoist) return false;
        if (!item.Recurring) return !tasks.Any(task => task.Id == item.Id);
        return recurringCompletions.TryGetValue(item.Id, out var saved) && saved.Occurrence.Start == item.Start &&
            tasks.Any(task => task.Id == item.Id && task.Recurring && task.Start == saved.Next.Start && task.Version == saved.Next.Version);
    }

    public bool CanPlanWorkBlocks(Entry item) => item.IsTask && !item.Recurring && CanEdit(item) && !IsPending(item);

    private static string? WorkBlockAccount(string? token) => token is null ? null :
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private IReadOnlyList<WorkBlock> WorkBlocks => demo ? demoBlocks :
        workBlockAccount is { } account ? Preferences.WorkBlocks?.GetValueOrDefault(account) ?? [] : [];

    public IReadOnlyList<WorkBlock> WorkBlocksFor(Entry item) => item.IsTask && !item.Recurring
        ? WorkBlocks.Where(block => block.TaskId == item.Id).OrderBy(block => block.Start).ToArray() : [];

    public Entry? OriginalTask(Entry item) => item.BlockId is null ? item :
        (demo ? demoEdits.Values.AsEnumerable() : tasks).FirstOrDefault(task => task.Id == item.Id);

    public string? SaveWorkBlock(Entry item, DateTime start, DateTime end, bool add, bool inBatch = false)
    {
        if (OriginalTask(item) is not { } task || !task.IsTask || task.Recurring || !CanEdit(task) ||
            (inBatch ? pending.Contains(task.Id) : IsPending(task))) return Translate("TaskCannotBeScheduled");
        if (end - start < TimeSpan.FromMinutes(1) || end - start > TimeSpan.FromDays(1))
            return Translate("WorkBlockDurationOutOfRange");
        if (TimeZoneInfo.Local.IsInvalidTime(start) || TimeZoneInfo.Local.IsInvalidTime(end))
            return Translate("TimeInvalidDueToDaylightSaving");
        if (!add && !WorkBlocks.Any(block => block.Id == item.BlockId && block.TaskId == task.Id))
            return Translate("WorkBlockUnavailable");

        var blocks = WorkBlocks.ToList();
        if (add && !blocks.Any(block => block.TaskId == task.Id) && !task.AllDay && task.Start is { } scheduled)
            blocks.Add(new(Guid.NewGuid(), task.Id, scheduled, Agenda.TimelineEnd(task)));
        if (blocks.Any(block => block.TaskId == task.Id && (add || block.Id != item.BlockId) &&
            block.Start == start && block.End == end)) return Translate("DuplicateWorkBlock");
        if (!add) blocks.RemoveAll(block => block.Id == item.BlockId);
        blocks.Add(new(add ? Guid.NewGuid() : item.BlockId!.Value, task.Id, start, end));
        return SaveWorkBlocks(task, blocks);
    }

    public void RemoveWorkBlock(Entry item)
    {
        if (OriginalTask(item) is not { } task || !CanPlanWorkBlocks(task) || item.BlockId is not { } id) return;
        if (SaveWorkBlocks(task, WorkBlocks.Where(block => block.Id != id).ToList()) is not { } error) return;
        ActionError = error;
        Changed?.Invoke();
    }

    private string? SaveWorkBlocks(Entry task, List<WorkBlock> blocks)
    {
        if (demo)
        {
            demoEdits.TryAdd(task.Id, task);
            demoBlocks = blocks;
        }
        else if (workBlockAccount is { } account)
        {
            Dictionary<string, List<WorkBlock>> schedules = Preferences.WorkBlocks is { } existing ? new(existing) : [];
            schedules[account] = blocks;
            var updated = Preferences with { WorkBlocks = schedules };
            try { updated.Save(settingsPath); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                return Translate("SaveWorkBlocksFailed");
            }
            Preferences = updated;
        }
        else return Translate("TodoistNotConnected");

        ActionError = null;
        Changed?.Invoke();
        return null;
    }

    public string TaskProjectColor(string? projectId) =>
        Projects.FirstOrDefault(project => project.Id == projectId)?.Color ?? Todoist.DefaultProjectColor;

    public string ItemSource(Entry item)
    {
        if (!item.IsTask || item.SectionId is not { } id) return item.Source;
        var section = demo ? Agenda.DemoSections.FirstOrDefault(value => value.Id == id) : taskSections.GetValueOrDefault(id);
        return section is not null && section.ProjectId == item.GroupId ? $"{item.Source} › {section.Name}" : item.Source;
    }

    public IReadOnlyList<TodoistSection> CachedTaskSections => demo ? Agenda.DemoSections : taskSections.Values.ToArray();

    public async Task<IReadOnlyList<TodoistSection>> TaskSectionsAsync(CancellationToken cancel)
    {
        if (demo) return Agenda.DemoSections;
        var source = todoist ?? throw new InvalidOperationException(Translate("ConnectTodoistInSettings"));
        var sections = await source.SectionsAsync(cancel);
        cancel.ThrowIfCancellationRequested();
        if (source != todoist || demo) throw new InvalidOperationException(Translate("TodoistConnectionChanged"));
        taskSections = sections.ToDictionary(section => section.Id);
        return sections;
    }

    public IReadOnlyList<TodoistLabel> CachedTaskLabels
    {
        get
        {
            var defined = demo ? Agenda.DemoLabels : personalLabels.Concat(sharedLabels);
            var assigned = (demo ? demoEdits.Values.AsEnumerable() : tasks)
                .Where(item => item.IsTask).SelectMany(item => item.Labels ?? []).Select(name => new TodoistLabel(name));
            return defined.Concat(assigned).DistinctBy(label => label.Name, StringComparer.Ordinal).ToArray();
        }
    }

    public async Task<(IReadOnlyList<TodoistLabel> Labels, string? Warning)> TaskLabelsAsync(CancellationToken cancel)
    {
        if (demo) return (CachedTaskLabels, null);
        var source = todoist ?? throw new InvalidOperationException(Translate("ConnectTodoistInSettings"));
        var personal = Read(() => source.PersonalLabelsAsync(cancel));
        var shared = Read(() => source.SharedLabelsAsync(cancel));
        await Task.WhenAll(personal, shared);
        cancel.ThrowIfCancellationRequested();
        if (source != todoist || demo) throw new InvalidOperationException(Translate("TodoistConnectionChanged"));
        var personalResult = await personal;
        var sharedResult = await shared;
        if (personalResult.Labels is { } own) personalLabels = own;
        if (sharedResult.Labels is { } collaborative) sharedLabels = collaborative;
        var warnings = new[] { personalResult.Error, sharedResult.Error }.OfType<string>().Distinct().ToArray();
        return (CachedTaskLabels, warnings.Length == 0 ? null : string.Join(" · ", warnings));

        async Task<(List<TodoistLabel>? Labels, string? Error)> Read(Func<Task<List<TodoistLabel>>> fetch)
        {
            try { return (await fetch(), null); }
            catch (Exception ex) when (!cancel.IsCancellationRequested) { return (null, Api.UserError(ex)); }
        }
    }

    public Task<string?> SaveAsync(Entry draft, Entry? original) => SaveEntryAsync(draft, original, inBatch: false);

    private async Task<string?> SaveEntryAsync(Entry draft, Entry? original, bool inBatch)
    {
        if (draft.BlockId is not null || original?.BlockId is not null) return Translate("EditWorkBlockInCalendar");
        if ((!inBatch && batchPending.Contains(draft.Id)) || !pending.Add(draft.Id)) return Translate("ItemAlreadySaving");
        if (!inBatch)
        {
            ActionError = null;
            Changed?.Invoke();
        }
        try
        {
            if (draft.GroupId is not { Length: > 0 } || string.IsNullOrWhiteSpace(draft.Title))
                throw new InvalidOperationException(Translate("ChooseSourceAndEnterName"));
            if (!draft.AllDay && (draft.Start is { } start && TimeZoneInfo.Local.IsInvalidTime(start) ||
                draft.End is { } end && TimeZoneInfo.Local.IsInvalidTime(end)))
                throw new InvalidOperationException(Translate("TimeInvalidDueToDaylightSaving"));
            if (original is not null && !CanEdit(original))
                throw new InvalidOperationException(Translate("ItemCannotBeEdited"));

            if (demo) demoEdits[draft.Id] = draft;
            else if (draft.IsTask && todoist is { } currentTodoist)
            {
                var locationChanged = original is not null && (original.GroupId != draft.GroupId ||
                    original.SectionId != draft.SectionId || original.ParentId != draft.ParentId);
                var id = await currentTodoist.SaveAsync(draft, original, CancellationToken.None);
                if (currentTodoist != todoist) return null;
                taskRequest?.Cancel();
                if (locationChanged) UpdateSubtaskProjects(draft);
                tasks.RemoveAll(x => x.Id == id);
                tasks.Add(draft with { Id = id, RemoteId = id, Version = null,
                    Url = "https://app.todoist.com/app/task/" + Uri.EscapeDataString(id) });
                if (!inBatch) await ReloadTasksAsync();
            }
            else if (!draft.IsTask && Calendar is { } currentGoogle)
            {
                var version = await currentGoogle.SaveAsync(draft, original, CancellationToken.None);
                if (currentGoogle == Calendar)
                {
                    var change = original is null ? draft with { Id = $"{draft.GroupId}/{draft.Id}", RemoteId = draft.Id } : draft;
                    EventSaved?.Invoke(change with { Version = version });
                    if (!inBatch) CalendarChanged?.Invoke();
                }
            }
            else throw new InvalidOperationException(Translate("ConnectAccountInSettings"));
            return null;
        }
        catch (Exception ex)
        {
            if (!demo && draft.IsTask && original is not null && !inBatch) await ReloadTasksAsync();
            return Api.UserError(ex);
        }
        finally
        {
            pending.Remove(draft.Id);
            if (!inBatch) Changed?.Invoke();
        }
    }

    public Task MoveAsync(Entry original, Entry draft) =>
        SaveAdjustmentAsync(original, draft, Translate("MoveItemFailed"));

    public Task UpdateTaskAsync(Entry original, Entry draft) =>
        SaveAdjustmentAsync(original, draft, Translate("UpdateTaskFailed"));

    public Task ResizeTaskAsync(Entry original, Entry draft) =>
        SaveAdjustmentAsync(original, draft, Translate("ResizeTaskFailed"));

    private async Task SaveAdjustmentAsync(Entry original, Entry draft, string failure)
    {
        if (draft == original) return;
        var error = original.BlockId is not null && draft.Start is { } start && draft.End is { } end
            ? SaveWorkBlock(original, start, end, add: false) : await SaveAsync(draft, original);
        if (error is null) return;
        ActionError = failure + " " + error;
        Changed?.Invoke();
    }

    public bool IsPending(Entry item) => pending.Contains(item.Id) || batchPending.Contains(item.Id);

    public async Task<(int Moved, string? Error)> MoveEntriesAsync((Entry Original, Entry Draft)[] entries)
    {
        if (batchPending.Count > 0 || entries.Any(pair => IsPending(pair.Original) || !CanEdit(pair.Original)))
            return (0, Translate("BatchMoveAlreadyRunning"));
        var source = todoist;
        var calendar = google;
        var useDemo = demo;
        var moved = 0;
        string? failure = null;
        batchPending.UnionWith(entries.Select(pair => pair.Original.Id));
        ActionError = null;
        Changed?.Invoke();
        try
        {
            foreach (var (original, draft) in entries)
            {
                if (useDemo != demo || source != todoist || calendar != google)
                {
                    failure ??= Translate("AccountsChangedDuringMove");
                    break;
                }
                var error = original.BlockId is not null && draft.Start is { } start && draft.End is { } end
                    ? SaveWorkBlock(original, start, end, add: false, inBatch: true)
                    : await SaveEntryAsync(draft, original, inBatch: true);
                if (useDemo != demo || source != todoist || calendar != google)
                {
                    failure ??= Translate("AccountsChangedDuringMove");
                    break;
                }
                if (error is null) moved++;
                else failure ??= $"{original.Title} · {error}";
            }
            if (!demo && source == todoist && entries.Any(pair => pair.Original.IsTask)) await ReloadTasksAsync();
            if (!demo && calendar == google && entries.Any(pair => !pair.Original.IsTask)) CalendarChanged?.Invoke();
            return (moved, failure);
        }
        finally
        {
            batchPending.Clear();
            Changed?.Invoke();
        }
    }

    public async Task<(HashSet<string> Moved, string? Error)> MoveTasksAsync(Entry[] selected,
        Func<Entry, Entry> change, bool moveProject)
    {
        HashSet<string> moved = [];
        if (batchPending.Count > 0) return (moved, Translate("BatchMoveAlreadyRunning"));
        var source = todoist;
        var useDemo = demo;
        var originals = selected.ToDictionary(item => item.Id);
        var parents = (demo ? demoEdits.Values.AsEnumerable() : tasks).ToDictionary(item => item.Id, item => item.ParentId);
        var groups = selected.ToLookup(item => moveProject ? SelectedRoot(item) : item.Id);
        string? failure = null;
        batchPending.UnionWith(originals.Keys);
        ActionError = null;
        Changed?.Invoke();
        try
        {
            foreach (var group in groups)
            {
                if (useDemo != demo || source != todoist)
                {
                    failure ??= Translate("TodoistAccountChanged");
                    break;
                }
                var original = originals[group.Key];
                var draft = change(original);
                var error = draft == original ? null : await SaveEntryAsync(draft, original, inBatch: true);
                if (useDemo != demo || source != todoist)
                {
                    failure ??= Translate("TodoistAccountChanged");
                    break;
                }
                if (error is null) moved.UnionWith(group.Select(item => item.Id));
                else failure ??= $"{original.Title} · {error}";
            }
            if (!demo && source == todoist) await ReloadTasksAsync();
            return (moved, failure);
        }
        finally
        {
            batchPending.Clear();
            Changed?.Invoke();
        }

        string SelectedRoot(Entry item)
        {
            var root = item.Id;
            var parent = item.ParentId;
            HashSet<string> visited = [root];
            while (parent is not null && visited.Add(parent))
            {
                if (originals.ContainsKey(parent)) root = parent;
                parent = parents.GetValueOrDefault(parent);
            }
            return root;
        }
    }

    private void UpdateSubtaskProjects(Entry moved)
    {
        var childrenByParent = tasks.ToLookup(task => task.ParentId);
        var visited = new HashSet<string> { moved.Id };
        var parents = new Queue<string>();
        parents.Enqueue(moved.Id);
        while (parents.TryDequeue(out var parent))
            foreach (var child in childrenByParent[parent])
                if (visited.Add(child.Id)) parents.Enqueue(child.Id);
        for (var index = 0; index < tasks.Count; index++)
            if (visited.Contains(tasks[index].Id))
                tasks[index] = tasks[index] with { GroupId = moved.GroupId, SectionId = moved.SectionId, Source = moved.Source, Version = null };
    }

    public async Task ReloadTasksAsync()
    {
        if (demo || todoist is not { } current) return;
        taskRequest?.Cancel();
        using var request = new CancellationTokenSource();
        taskRequest = request;
        Changed?.Invoke();
        try
        {
            var data = await current.LoadAsync(request.Token);
            if (request.IsCancellationRequested) return;
            tasks = data.Tasks;
            projects = data.Projects;
            if (data.Sections is { } sections) taskSections = sections.ToDictionary(section => section.Id);
            TodoistError = null;
        }
        catch (Exception ex) when (!request.IsCancellationRequested)
        {
            TodoistError = Api.UserError(ex);
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        finally
        {
            if (taskRequest == request)
            {
                taskRequest = null;
                Changed?.Invoke();
            }
        }
    }

    public async Task CompleteAsync(Entry item)
    {
        if (OriginalTask(item) is not { } original) return;
        item = original;
        if (!item.IsTask || item.Completed || IsPending(item) || !pending.Add(item.Id)) return;
        ActionError = null;
        Changed?.Invoke();
        var current = todoist;
        try
        {
            if (demo)
            {
                demoCompleted.Add(item.Id);
                item = item with { CompletedAt = DateTimeOffset.UtcNow };
                demoEdits[item.Id] = item;
                LastCompletedTask = item with { Completed = true };
            }
            else if (current is not null)
            {
                await current.CompleteAsync(item.Id, CancellationToken.None);
                if (current != todoist || demo) return;
                taskRequest?.Cancel();
                completedRequest?.Cancel();
                recurringCompletions.Remove(item.Id);
                var completedAt = DateTimeOffset.UtcNow;
                item = item with { CompletedAt = completedAt };
                LastCompletedTask = item with { Completed = true };
                HashSet<string> closed = [item.Id];
                if (!item.Recurring)
                {
                    bool found;
                    do
                    {
                        found = false;
                        foreach (var task in tasks)
                            if (task.ParentId is { } parent && closed.Contains(parent))
                                found |= closed.Add(task.Id);
                    } while (found);
                }
                var newlyCompleted = tasks.Where(task => task.Id != item.Id && closed.Contains(task.Id)).Prepend(item).ToArray();
                remoteCompleted.RemoveAll(task => closed.Contains(task.Id) && !task.Recurring);
                tasks.RemoveAll(x => closed.Contains(x.Id));
                try { completionHistory.Add(newlyCompleted.Select(task => task with { CompletedAt = completedAt })); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    ActionError = Translate("SaveCompletionHistoryFailed");
                }
                await ReloadTasksAsync();
                if (!demo && current == todoist && item.Recurring && item.Start is not null &&
                    tasks.FirstOrDefault(task => task.Id == item.Id) is { Recurring: true, Start: not null } next && next.Start != item.Start)
                    recurringCompletions[item.Id] = (item, next);
            }
        }
        catch (Exception ex)
        {
            if (current == todoist) ActionError = Translate("CompleteTaskFailed") + Api.UserError(ex);
        }
        finally
        {
            pending.Remove(item.Id);
            Changed?.Invoke();
        }
    }

    public async Task ReopenAsync(Entry item)
    {
        if (!CanReopen(item) || IsPending(item) || !pending.Add(item.Id)) return;
        var current = todoist;
        var key = CompletionHistory.Key(item);
        ActionError = null;
        Changed?.Invoke();
        try
        {
            if (demo)
            {
                demoCompleted.Remove(item.Id);
                if (demoEdits.TryGetValue(item.Id, out var savedDemo)) demoEdits[item.Id] = savedDemo with { CompletedAt = null };
            }
            else if (current is not null)
            {
                var original = remoteCompleted.Concat(completionHistory.Entries)
                    .FirstOrDefault(task => CompletionHistory.Key(task) == key) ?? item;
                if (item.Recurring)
                {
                    if (!recurringCompletions.TryGetValue(item.Id, out var saved)) return;
                    await current.UndoRecurringCompletionAsync(saved.Occurrence, saved.Next, CancellationToken.None);
                }
                else await current.ReopenAsync(item.Id, CancellationToken.None);
                if (current != todoist || demo) return;

                taskRequest?.Cancel();
                completedRequest?.Cancel();
                recurringCompletions.Remove(item.Id);
                remoteCompleted.RemoveAll(task => CompletionHistory.Key(task) == key);
                tasks.RemoveAll(task => task.Id == item.Id);
                tasks.Add(original with { Completed = false, BlockId = null, Version = null, CompletedAt = null });
                await ReloadTasksAsync();
                if (current != todoist || demo) return;
                try { completionHistory.Remove(tasks.Prepend(original)); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    ActionError = Translate("RemoveCompletionHistoryFailed");
                }
            }
            if (LastCompletedTask is { } last && CompletionHistory.Key(last) == key) LastCompletedTask = null;
        }
        catch (Exception ex)
        {
            if (current == todoist) ActionError = Translate("ReopenTaskFailed", Api.UserError(ex));
        }
        finally
        {
            pending.Remove(item.Id);
            Changed?.Invoke();
        }
    }
}

internal sealed class CalendarFeed(AppState state, Action changed)
{
    private CancellationTokenSource? request;
    private DayRange? previous;
    private GoogleCalendar? source;
    public List<Entry> Events { get; private set; } = [];
    public string? Error { get; private set; }
    public bool Loading => request is not null;

    public void ClearError() => Error = null;

    public void Cancel()
    {
        request?.Cancel();
        request = null;
    }

    public void ApplyChange(Entry entry)
    {
        Events.RemoveAll(x => x.Id == entry.Id);
        if (previous is { } range && AppState.InRange(entry, range)) Events.Add(entry);
    }

    public async Task LoadAsync(DayRange range)
    {
        Cancel();
        var current = state.Calendar;
        if (previous != range || source != current)
        {
            Events = [];
            Error = null;
        }
        previous = range;
        source = current;
        if (current is null)
        {
            changed();
            return;
        }
        using var load = new CancellationTokenSource();
        request = load;
        changed();
        try
        {
            var calendars = await current.CalendarsAsync(load.Token);
            if (load.IsCancellationRequested) return;
            state.SetCalendars(current, calendars);
            changed();
            var data = await current.LoadAsync(range, calendars.Where(x => state.IsVisible(x, false)), load.Token);
            if (load.IsCancellationRequested) return;
            Events = data;
            Error = null;
        }
        catch (Exception ex) when (!load.IsCancellationRequested) { Error = Api.UserError(ex); }
        catch (Exception) when (load.IsCancellationRequested) { }
        finally
        {
            if (request == load)
            {
                request = null;
                changed();
            }
        }
    }
}
