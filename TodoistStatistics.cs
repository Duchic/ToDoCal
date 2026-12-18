using System;
using System.Collections.Generic;
using System.Linq;
using static ToDoCal.Localization;

namespace ToDoCal;

internal sealed record TaskActivity(string TaskId, string? ProjectId, DateTimeOffset At, bool Completed, string? EventId = null);
internal sealed record DailyCompletions(DateTime Day, int Count);
internal sealed record ProjectTaskStatistics(string? ProjectId, string Name, int Active, int Completed, int Overdue,
    int Unscheduled, TimeSpan PlannedTime);
internal sealed record TodoistStatistics(int Active, int Completed, int Overdue, int Unscheduled, int DueToday,
    int OverdueDeadlines, int ScheduledInPeriod, IReadOnlyList<int> Priorities, IReadOnlyList<DailyCompletions> Daily,
    IReadOnlyList<ProjectTaskStatistics> Projects, TimeSpan PlannedTime, string? Warning);

internal static class TodoistStatisticsCalculator
{
    public static TodoistStatistics Calculate(DayRange range, DateTime today, IEnumerable<Entry> activeEntries,
        IEnumerable<Entry> archivedEntries, IEnumerable<TaskActivity> activity, IReadOnlyList<ProjectWorkload> workload,
        IReadOnlyList<AgendaGroup> projects, Func<string?, bool> visible, string? warning)
    {
        var allActive = activeEntries.Where(item => item.IsTask && !item.Completed).DistinctBy(item => item.Id).ToArray();
        var archive = archivedEntries.Where(item => item.IsTask && item.CompletedAt is not null).ToArray();
        var known = allActive.Concat(archive).DistinctBy(item => item.Id).ToDictionary(item => item.Id);
        var active = allActive.Where(item => visible(item.GroupId)).ToArray();
        var completed = Completions(range, archive, activity, known).Where(item => visible(item.ProjectId)).ToArray();
        var daily = completed.ToLookup(item => item.At.LocalDateTime.Date);
        var days = range.Days.Select(day => new DailyCompletions(day, daily[day].Count())).ToArray();
        var activeByProject = active.ToLookup(item => item.GroupId);
        var completedByProject = completed.ToLookup(item => item.ProjectId);
        var projectNames = projects.ToDictionary(project => project.Id, project => project.Name);
        var rememberedNames = known.Values.Where(item => item.GroupId is not null)
            .DistinctBy(item => item.GroupId).ToDictionary(item => item.GroupId!, item => item.Source);
        var hoursByProject = workload.ToLookup(item => item.ProjectId);
        var ids = activeByProject.Select(group => group.Key).Concat(completedByProject.Select(group => group.Key))
            .Concat(hoursByProject.Select(group => group.Key)).Distinct();
        var rows = ids.Select(id =>
        {
            var items = activeByProject[id];
            var hours = hoursByProject[id];
            var name = id is null ? Translate("UnknownTodoistProject") :
                projectNames.GetValueOrDefault(id) ?? rememberedNames.GetValueOrDefault(id) ??
                hours.FirstOrDefault()?.Name ?? Translate("UnknownTodoistProject");
            return new ProjectTaskStatistics(id, name, items.Count(), completedByProject[id].Count(),
                items.Count(IsOverdue), items.Count(item => item.Start is null),
                TimeSpan.FromTicks(hours.Sum(item => item.Duration.Ticks)));
        }).OrderByDescending(item => item.Active + item.Completed).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        return new(active.Length, completed.Length, active.Count(IsOverdue), active.Count(item => item.Start is null),
            active.Count(item => item.Start?.Date == today), active.Count(item => item.Deadline?.Date < today),
            active.Count(item => item.Start >= range.Start && item.Start < range.End),
            new[] { 4, 3, 2, 1 }.Select(priority => active.Count(item => item.Priority == priority)).ToArray(),
            days, rows, TimeSpan.FromTicks(rows.Sum(item => item.PlannedTime.Ticks)), warning);

        bool IsOverdue(Entry item) => item.Start?.Date < today;
    }

    private static IEnumerable<TaskActivity> Completions(DayRange range, Entry[] archive, IEnumerable<TaskActivity> activity,
        IReadOnlyDictionary<string, Entry> known)
    {
        bool InRange(DateTimeOffset at) => at.LocalDateTime >= range.Start && at.LocalDateTime < range.End;
        var events = activity.Where(item => InRange(item.At)).DistinctBy(item =>
            item.EventId ?? $"{item.TaskId}/{item.At.UtcTicks}/{item.Completed}").ToArray();
        var completed = events.Where(item => item.Completed).Select(item => item with
        {
            ProjectId = item.ProjectId ?? known.GetValueOrDefault(item.TaskId)?.GroupId
        }).ToList();

        // A completion can appear in both the activity log and the completed-task archive.
        // The server timestamps may differ slightly, so match the same task and nearby time.
        var activityIndices = completed.Select((item, index) => (item.TaskId, Index: index)).ToLookup(item => item.TaskId);
        var matched = new HashSet<int>();
        foreach (var item in archive.Where(item => InRange(item.CompletedAt!.Value)).DistinctBy(CompletionHistory.Key)
            .DistinctBy(item => (item.Id, item.CompletedAt)))
        {
            var at = item.CompletedAt!.Value;
            var match = activityIndices[item.Id].Select(value => value.Index)
                .Where(index => !matched.Contains(index) && Math.Abs((completed[index].At - at).TotalSeconds) <= 60)
                .OrderBy(index => Math.Abs((completed[index].At - at).TotalSeconds)).FirstOrDefault(-1);
            if (match < 0) completed.Add(new(item.Id, item.GroupId, at, true));
            else
            {
                matched.Add(match);
                if (completed[match].ProjectId is null && item.GroupId is not null)
                    completed[match] = completed[match] with { ProjectId = item.GroupId };
            }
        }

        foreach (var undone in events.Where(item => !item.Completed).OrderBy(item => item.At))
        {
            var preceding = completed.Where(item => item.TaskId == undone.TaskId &&
                    (item.At < undone.At || item.At == undone.At && EventOrder(item) <= EventOrder(undone)))
                .OrderByDescending(item => item.At).ThenByDescending(EventOrder).FirstOrDefault();
            if (preceding is not null) completed.Remove(preceding);
        }
        return completed;

        static long EventOrder(TaskActivity item) => long.TryParse(item.EventId, out var id) ? id : 0;
    }
}
