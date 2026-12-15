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
        var mini = new TrayWindow(state, ActivateMain);
        main.TrayRequested += mini.Toggle;
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
        using var tray = new Forms.NotifyIcon { Icon = icon, Text = "ToDoCal · Denní přehled", Visible = true };
        using var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Denní přehled", null, (_, _) => mini.Toggle());
        menu.Items.Add("Otevřít ToDoCal", null, (_, _) => ShowMain());
        menu.Items.Add("Připojení účtů", null, (_, _) =>
        {
            ShowMain();
            main.OpenSettings(SettingsPage.Accounts);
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
    private List<Entry> tasks = [];
    private readonly HashSet<string> demoCompleted = [];
    private readonly HashSet<string> pending = [];
    private Todoist? todoist;
    private GoogleCalendar? google;
    private bool demo;

    public event Action? Changed;
    public event Action? AccountsChanged;
    public string? TodoistError { get; private set; }
    public string? StorageError { get; }
    public string? ActionError { get; private set; }
    public bool LoadingTasks => taskRequest is not null;
    public bool HasTodoist => todoist is not null;
    public bool HasGoogle => google is not null;
    public bool Demo => demo;
    public UserSettings Preferences { get; private set; }
    public IReadOnlyList<Entry> Tasks => demo ? [] : tasks;
    public GoogleCalendar? Calendar => demo ? null : google;

    public AppState(string? settingsPath = null)
    {
        this.settingsPath = settingsPath ?? UserSettings.DefaultPath;
        Preferences = UserSettings.Load(this.settingsPath);
        Ui.ApplyTheme(Preferences.DarkMode);
        try
        {
            if (AccountStore.Read<string>("Todoist") is { } token) todoist = new(token);
            if (AccountStore.Read<GoogleAccount>("Google") is { } account) google = new(account);
        }
        catch (Exception ex) { StorageError = Api.UserError(ex); }
        demo = !HasGoogle && !HasTodoist;
    }

    public void SetDarkMode(bool darkMode)
    {
        if (Preferences.DarkMode == darkMode) return;
        var updated = Preferences with { DarkMode = darkMode };
        updated.Save(settingsPath);
        Preferences = updated;
        Ui.ApplyTheme(darkMode);
    }

    public void SetGoogle(GoogleAccount? account)
    {
        AccountStore.Save("Google", account);
        google = account is null ? null : new(account);
        SetDemo(!HasGoogle && !HasTodoist);
    }

    public void SetTodoist(string? token, List<Entry>? initial = null)
    {
        AccountStore.Save("Todoist", token);
        todoist = token is null ? null : new(token);
        tasks = initial ?? [];
        TodoistError = null;
        SetDemo(!HasGoogle && !HasTodoist);
    }

    public void SetDemo(bool enabled)
    {
        taskRequest?.Cancel();
        taskRequest = null;
        demo = enabled;
        ActionError = null;
        AccountsChanged?.Invoke();
        Changed?.Invoke();
    }

    public IEnumerable<Entry> GetEntries(DayRange range, IEnumerable<Entry> events) =>
        demo ? Agenda.Demo(range, DateTime.Today).Where(x => !demoCompleted.Contains(x.Id))
            : events.Concat(tasks.Where(x => x.Start is { } start && start < range.End &&
                (start >= range.Start || x.End is { } end && end > range.Start)));

    public bool IsPending(Entry item) => pending.Contains(item.Id);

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
            tasks = data;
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
        if (!item.IsTask || !pending.Add(item.Id)) return;
        ActionError = null;
        Changed?.Invoke();
        var current = todoist;
        try
        {
            if (demo) demoCompleted.Add(item.Id);
            else if (current is not null)
            {
                await current.CompleteAsync(item.Id, CancellationToken.None);
                if (current != todoist) return;
                taskRequest?.Cancel();
                HashSet<string> closed = [item.Id];
                bool found;
                do
                {
                    found = false;
                    foreach (var task in tasks)
                        if (task.ParentId is { } parent && closed.Contains(parent))
                            found |= closed.Add(task.Id);
                } while (found);
                tasks.RemoveAll(x => closed.Contains(x.Id));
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
            var data = await current.LoadAsync(range, load.Token);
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
