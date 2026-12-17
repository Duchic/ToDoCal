using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using static ToDoCal.Localization;
using static ToDoCal.Ui;

namespace ToDoCal;

internal static class SubtaskPanel
{
    public static FrameworkElement Create(Window details, Entry parent, AppState state)
    {
        var heading = Text("", 13, Ink, true);
        var list = Stack();
        var viewer = Scroll(list);
        viewer.MaxHeight = 178;
        var status = Wrap("", 12, Muted);
        var panel = Stack(heading, viewer, status);
        panel.Margin = new(0, 12, 0, 0);
        var lifetime = new CancellationTokenSource();
        List<Entry> archived = [];
        var loading = !state.Demo && state.HasTodoist;
        var failed = false;
        state.Changed += Render;
        details.Closed += (_, _) =>
        {
            state.Changed -= Render;
            lifetime.Cancel();
            lifetime.Dispose();
        };
        if (loading) details.Loaded += async (_, _) =>
        {
            var cancel = lifetime.Token;
            await Task.WhenAll(
                Load(() => state.RefreshOpenSubtasksAsync(parent, cancel)),
                Load(async () => archived = await state.LoadCompletedSubtasksAsync(parent, cancel)));
            if (cancel.IsCancellationRequested) return;
            loading = false;
            Render();

            async Task Load(Func<Task> action)
            {
                try { await action(); }
                catch (Exception) when (cancel.IsCancellationRequested) { }
                catch (Exception) { failed = true; }
            }
        };
        Render();
        return panel;

        void Render()
        {
            var tasks = state.Subtasks(parent, archived).ToArray();
            panel.Visibility = loading || failed || tasks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            heading.Text = tasks.Length == 0 ? Translate("Subtasks") :
                Translate("SubtaskProgress", tasks.Count(task => task.Completed), tasks.Length);
            status.Text = state.ActionError ?? (loading ? Translate("LoadingCompletedSubtasks") : failed ? Translate("SubtaskHistoryUnavailable") : "");
            status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            status.Foreground = Brush(failed || state.ActionError is not null ? Danger : Muted);
            list.Children.Clear();
            foreach (var task in tasks)
            {
                var row = Columns(GridLength.Auto, Fill);
                row.Margin = new(0, 4, 3, 0);
                var check = Check(task, state);
                check.Margin = new(0, 0, 5, 0);
                Put(row, check, 0);
                var button = Button(task.Title, () => Details(details, task, task.Start?.Date ?? DateTime.Today, state),
                    TaskFill(state.TaskProjectColor(task.GroupId), task.Completed), task.Completed ? Muted : Ink, hint: task.Title,
                    height: 26, padding: new(5, 0, 5, 0), size: 12);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                Put(row, button, 1);
                list.Children.Add(row);
            }
        }
    }
}
