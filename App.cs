using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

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
        using var iconStream = AppIcon.Open();
        using var icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize);
        using var tray = new Forms.NotifyIcon { Icon = icon, Text = "ToDoCal · Denní přehled", Visible = true };
        using var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Denní přehled", null, (_, _) => mini.Toggle());
        menu.Items.Add("Otevřít ToDoCal", null, (_, _) => ShowMain());
        menu.Items.Add("Připojení účtů", null, (_, _) =>
        {
            mini.Hide();
            OpenAccounts();
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Ukončit ToDoCal", null, (_, _) => Shutdown());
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
        Exit += (_, _) =>
        {
            timer.Stop();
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
    private CompletionHistory completionHistory;
    private List<AgendaGroup> calendars = [];
    private List<AgendaGroup> projects = [];
    private Dictionary<string, TodoistSection> taskSections = [];
    private readonly HashSet<string> demoCompleted = [];
    private readonly Dictionary<string, Entry> demoEdits = [];
    private readonly HashSet<string> pending = [];
    private readonly HashSet<string> batchPending = [];
    private Todoist? todoist;
    private GoogleCalendar? google;
    private bool demo;

    public event Action? Changed;
    public event Action? AccountsChanged;
    public event Action? CalendarChanged;
    public event Action? WorkHoursChanged;
    public event Action? CompletedVisibilityChanged;
    public event Action<Entry>? EventSaved;
    public string? TodoistError { get; private set; }
    public string? StorageError { get; }
    public string? ActionError { get; private set; }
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
        Ui.ApplyTheme(Preferences.DarkMode, Preferences.AccentColor);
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
        demo = !HasGoogle && !HasTodoist;
    }

    public void SetAppearance(bool darkMode, ThemeAccent accent)
    {
        if (!Enum.IsDefined(accent)) throw new ArgumentOutOfRangeException(nameof(accent));
        if (Preferences.DarkMode == darkMode && Preferences.AccentColor == accent) return;
        var updated = Preferences with { DarkMode = darkMode, AccentColor = accent };
        updated.Save(settingsPath);
        Preferences = updated;
        Ui.ApplyTheme(darkMode, accent);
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
            return "Přiblížení se nepodařilo uložit.";
        }
        Preferences = updated;
        return null;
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
        remoteCompleted = [];
        tasks = initial?.Tasks ?? [];
        projects = initial?.Projects ?? [];
        taskSections = initial?.Sections?.ToDictionary(section => section.Id) ?? [];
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
        ActionError = null;
        AccountsChanged?.Invoke();
        Changed?.Invoke();
    }

    public bool IsVisible(AgendaGroup group, bool task) =>
        Preferences.VisibleGroups?.GetValueOrDefault(GroupKey(group.Id, task), group.Visible) ?? group.Visible;

    private bool IsVisible(Entry item)
    {
        var groups = item.IsTask ? Projects : Calendars;
        if (item.GroupId is not { } id) return true;
        var group = groups.FirstOrDefault(x => x.Id == id);
        return group is not null ? IsVisible(group, item.IsTask)
            : Preferences.VisibleGroups?.GetValueOrDefault(GroupKey(id, item.IsTask), true) ?? true;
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
            ActionError = "Výběr kalendářů a projektů se nepodařilo uložit.";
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
        if (view.Name.Length == 0) return "Zadejte název pohledu.";
        if (SavedViews.Any(saved => saved.Id != view.Id &&
            string.Equals(saved.Name, view.Name, StringComparison.OrdinalIgnoreCase))) return "Tento název už používá jiný pohled.";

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
            return "Změnu uloženého pohledu se nepodařilo uložit.";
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

    public IEnumerable<Entry> GetEntries(DayRange range, IEnumerable<Entry> events)
    {
        var items = demo
            ? Agenda.Demo(range, DateTime.Today).Where(x => !demoEdits.ContainsKey(x.Id))
                .Concat(demoEdits.Values.Where(x => InRange(x, range))).Where(x => !demoCompleted.Contains(x.Id))
            : events.Concat(tasks.Where(x => InRange(x, range)));
        return items.Where(IsVisible);
    }

    public IEnumerable<Entry> SearchableEntries(DayRange range, IEnumerable<Entry> events) => demo
        ? GetEntries(range, []).Concat(Tasks.Where(task => !InRange(task, range)))
        : events.Where(IsVisible).Concat(Tasks);

    public IEnumerable<Entry> CompletedTasks(DayRange range)
    {
        if (!Preferences.ShowCompletedTasks) return [];
        if (demo)
            return Agenda.Demo(range, DateTime.Today).Where(item => !demoEdits.ContainsKey(item.Id))
                .Concat(demoEdits.Values).Where(item => demoCompleted.Contains(item.Id) && VisibleInRange(item))
                .Select(item => item with { Completed = true });

        var open = tasks.Select(CompletionHistory.Key).ToHashSet();
        var names = projects.ToDictionary(project => project.Id, project => project.Name);
        return remoteCompleted.Concat(completionHistory.Entries).DistinctBy(CompletionHistory.Key)
            .Where(item => !open.Contains(CompletionHistory.Key(item)) && VisibleInRange(item))
            .Select(item => item.GroupId is { } id && names.TryGetValue(id, out var name) ? item with { Source = name } : item);

        bool VisibleInRange(Entry item) => IsVisible(item) && (InRange(item, range) ||
            item.Deadline is { } deadline && deadline.Date >= range.Start && deadline.Date < range.End);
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

    public string ItemSource(Entry item)
    {
        if (!item.IsTask || item.SectionId is not { } id) return item.Source;
        var section = demo ? Agenda.DemoSections.FirstOrDefault(value => value.Id == id) : taskSections.GetValueOrDefault(id);
        return section is not null && section.ProjectId == item.GroupId ? $"{item.Source} › {section.Name}" : item.Source;
    }

    public async Task<IReadOnlyList<TodoistSection>> TaskSectionsAsync(CancellationToken cancel)
    {
        if (demo) return Agenda.DemoSections;
        var source = todoist ?? throw new InvalidOperationException("Připojte Todoist v nastavení.");
        var sections = await source.SectionsAsync(cancel);
        if (source != todoist || demo) throw new InvalidOperationException("Připojení k Todoistu se mezitím změnilo.");
        taskSections = sections.ToDictionary(section => section.Id);
        return sections;
    }

    public Task<string?> SaveAsync(Entry draft, Entry? original) => SaveEntryAsync(draft, original, inBatch: false);

    private async Task<string?> SaveEntryAsync(Entry draft, Entry? original, bool inBatch)
    {
        if ((!inBatch && batchPending.Contains(draft.Id)) || !pending.Add(draft.Id)) return "Položka se právě ukládá.";
        if (!inBatch)
        {
            ActionError = null;
            Changed?.Invoke();
        }
        try
        {
            if (draft.GroupId is not { Length: > 0 } || string.IsNullOrWhiteSpace(draft.Title))
                throw new InvalidOperationException("Vyberte kalendář nebo projekt a zadejte název.");
            if (!draft.AllDay && (draft.Start is { } start && TimeZoneInfo.Local.IsInvalidTime(start) ||
                draft.End is { } end && TimeZoneInfo.Local.IsInvalidTime(end)))
                throw new InvalidOperationException("Zadaný čas neexistuje kvůli přechodu na letní čas.");
            if (original is not null && !CanEdit(original))
                throw new InvalidOperationException("Tuto položku nelze upravit.");

            if (demo) demoEdits[draft.Id] = draft;
            else if (draft.IsTask && todoist is { } currentTodoist)
            {
                var locationChanged = original is not null && (original.GroupId != draft.GroupId ||
                    original.SectionId != draft.SectionId || original.ParentId != draft.ParentId);
                var id = draft.Id;
                if (locationChanged) await currentTodoist.MoveAsync(original!, draft, CancellationToken.None);
                else id = await currentTodoist.SaveAsync(draft, original, CancellationToken.None);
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
                    CalendarChanged?.Invoke();
                }
            }
            else throw new InvalidOperationException("Připojte příslušný účet v nastavení.");
            return null;
        }
        catch (Exception ex) { return Api.UserError(ex); }
        finally
        {
            pending.Remove(draft.Id);
            if (!inBatch) Changed?.Invoke();
        }
    }

    public Task MoveAsync(Entry original, Entry draft) =>
        SaveAdjustmentAsync(original, draft, "Položku se nepodařilo přesunout.");

    public Task UpdateTaskAsync(Entry original, Entry draft) =>
        SaveAdjustmentAsync(original, draft, "Úkol se nepodařilo upravit.");

    public Task ResizeTaskAsync(Entry original, Entry draft) =>
        SaveAdjustmentAsync(original, draft, "Délku úkolu se nepodařilo změnit.");

    private async Task SaveAdjustmentAsync(Entry original, Entry draft, string failure)
    {
        if (draft == original) return;
        var error = await SaveAsync(draft, original);
        if (error is null) return;
        ActionError = failure + " " + error;
        Changed?.Invoke();
    }

    public bool IsPending(Entry item) => pending.Contains(item.Id) || batchPending.Contains(item.Id);

    public async Task<(HashSet<string> Moved, string? Error)> MoveTasksAsync(Entry[] selected,
        Func<Entry, Entry> change, bool moveProject)
    {
        HashSet<string> moved = [];
        if (batchPending.Count > 0) return (moved, "Hromadný přesun už probíhá.");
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
                    failure ??= "Účet Todoistu se mezitím změnil.";
                    break;
                }
                var original = originals[group.Key];
                var draft = change(original);
                var error = draft == original ? null : await SaveEntryAsync(draft, original, inBatch: true);
                if (useDemo != demo || source != todoist)
                {
                    failure ??= "Účet Todoistu se mezitím změnil.";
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
        if (!item.IsTask || item.Completed || IsPending(item) || !pending.Add(item.Id)) return;
        ActionError = null;
        Changed?.Invoke();
        var current = todoist;
        try
        {
            if (demo) demoCompleted.Add(item.Id);
            else if (current is not null)
            {
                await current.CompleteAsync(item.Id, CancellationToken.None);
                if (current != todoist || demo) return;
                taskRequest?.Cancel();
                completedRequest?.Cancel();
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
                try { completionHistory.Add(newlyCompleted); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    ActionError = "Úkol je dokončený. Místní historii se nepodařilo uložit.";
                }
                await ReloadTasksAsync();
            }
        }
        catch (Exception ex)
        {
            if (current == todoist) ActionError = "Úkol se nepodařilo dokončit. " + Api.UserError(ex);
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
