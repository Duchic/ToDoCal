using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using static ToDoCal.Localization;

namespace ToDoCal;

internal enum AgendaView { Day, ThreeDays, Week, Month, List }
internal enum PlanningOrder { Date, Priority, Duration }
internal sealed record AgendaGroup(string Id, string Name, bool Visible = true, bool Writable = true,
    string? Color = null, bool Primary = false)
{
    public override string ToString() => Name;
}

internal sealed record TodoistSnapshot(List<Entry> Tasks, List<AgendaGroup> Projects, List<TodoistSection>? Sections = null);
internal sealed record TodoistSection(string Id, string ProjectId, string Name);
internal sealed record TodoistLabel(string Name, string? Color = null);
internal sealed record ProjectWorkload(string? ProjectId, string Name, TimeSpan Duration);
internal readonly record struct TimelineSlot(DateTime Start, DateTime? End = null);
internal sealed record WorkBlock(Guid Id, string TaskId, DateTime Start, DateTime End)
{
    public Entry On(Entry task) => task with
    {
        BlockId = Id, Start = Start, End = End, AllDay = false, DurationWithoutTime = null
    };
}

internal readonly record struct DayRange(DateTime Start, int Length)
{
    public DateTime End => Start.AddDays(Length);
    public IEnumerable<DateTime> Days
    {
        get
        {
            for (var index = 0; index < Length; index++) yield return Start.AddDays(index);
        }
    }
}

internal sealed record Entry(
    string Id, string Title, string Source, DateTime? Start, DateTime? End,
    bool AllDay = false, int Priority = 0, string? Color = null,
    string? Location = null, string? Notes = null, string? Url = null, string? ParentId = null,
    string? GroupId = null, string? RemoteId = null, string? Version = null,
    bool Editable = true, bool Recurring = false, TimeSpan? DurationWithoutTime = null,
    DateTime? Deadline = null, string? SectionId = null, IReadOnlyList<string>? Labels = null, bool Completed = false,
    Guid? BlockId = null, DateTimeOffset? CreatedAt = null, string? RecurrenceRule = null, string? RecurrenceLanguage = null,
    DateTimeOffset? CompletedAt = null)
{
    public bool IsTask => Priority > 0;
    public DateTime? CalendarEventEnd => !IsTask && Start is { } start
        ? End ?? (AllDay ? start.Date.AddDays(1) : Agenda.TimelineEnd(this))
        : null;
    public bool IsPastEvent(DateTime now) => CalendarEventEnd <= now;
    public bool IsOn(DateTime day) => Start is { } start &&
        (start.Date == day || (start < day.AddDays(1) && End is { } end && end > day));
}

internal static class Agenda
{
    public const int ResizeStepMinutes = 5;
    public static DateTime WeekStart(DateTime day) => day.Date.AddDays(-((int)day.DayOfWeek + 6) % 7);
    public static DateTime ThreeDayTarget(DateTime day)
    {
        var target = day.Date.AddDays(3);
        return target.DayOfWeek switch
        {
            DayOfWeek.Saturday => target.AddDays(2),
            DayOfWeek.Sunday => target.AddDays(1),
            _ => target
        };
    }
    public static DateTime MonthStart(DateTime day) => new(day.Year, day.Month, 1);
    public static string Date(DateTime day, string format) => day.ToString(format, Localization.Culture);
    public static string Capital(string value) => value.Length == 0 ? value : char.ToUpper(value[0], Localization.Culture) + value[1..];

    public static IReadOnlyList<AgendaGroup> DemoCalendars =>
        [new(CzechText("DemoWork"), Translate("DemoWork"), Color: "#6554D9", Primary: true),
         new(CzechText("DemoPersonal"), Translate("DemoPersonal"), Color: "#168776")];
    public static IReadOnlyList<AgendaGroup> DemoProjects =>
        [new(CzechText("DemoWork"), Translate("DemoWork"), Color: "#4180FF"),
         new(CzechText("DemoPersonal"), Translate("DemoPersonal"), Color: "#42A393"),
         new(CzechText("DemoAtlasProject"), Translate("DemoAtlasProject"), Color: "#692EC2"),
         new(CzechText("DemoHome"), Translate("DemoHome"), Color: "#C77100")];
    public static IReadOnlyList<TodoistSection> DemoSections =>
        [new("atlas-plan", CzechText("DemoAtlasProject"), Translate("DemoPlanningSection")),
         new("atlas-realizace", CzechText("DemoAtlasProject"), Translate("DemoImplementationSection"))];
    public static IReadOnlyList<TodoistLabel> DemoLabels =>
        [new(Translate("DemoTeamLabel"), "#4180FF"), new(Translate("DemoMaterialsLabel"), "#C77100"),
         new(Translate("DemoMeetingLabel"), "#692EC2"), new(Translate("DemoPreparationLabel"), "#42A393")];

    public static DateTime DropTime(DateTime day, double position, double hourHeight)
    {
        var minutes = Math.Clamp(Math.Floor(position / hourHeight * 4) * 15, 0, 23 * 60 + 45);
        return day.AddMinutes(minutes);
    }

    public static TimelineSlot SelectTime(DateTime day, DateTime anchor, double position, double hourHeight)
    {
        var units = Math.Clamp(Math.Round(position / hourHeight * 4, MidpointRounding.AwayFromZero), 0, 96);
        var edge = day.AddMinutes(units * 15);
        if (edge < anchor) return new(edge, anchor);
        return new(anchor, edge > anchor ? edge : anchor.AddMinutes(15));
    }

    public static TimeSpan BusyDuring(DateTime day, IEnumerable<Entry> entries, int workStart, int workEnd)
    {
        var startOfWork = day.Date.AddMinutes(workStart);
        var endOfWork = day.Date.AddMinutes(workEnd);
        var coveredUntil = startOfWork;
        var busy = TimeSpan.Zero;
        foreach (var item in entries.Where(item => !item.AllDay && item.Start is not null).OrderBy(item => item.Start))
        {
            var start = item.Start!.Value > coveredUntil ? item.Start.Value : coveredUntil;
            var end = TimelineEnd(item);
            if (end > endOfWork) end = endOfWork;
            if (end <= start) continue;
            busy += end - start;
            coveredUntil = end;
        }
        return busy;
    }

    public static DateTime TimelineEnd(Entry item)
    {
        var start = item.Start!.Value;
        if (item.End is { } end && end > start) return end;
        return start.AddMinutes(Math.Min(30, (start.Date.AddDays(1) - start).TotalMinutes));
    }

    public static Entry ShiftScheduled(Entry entry, TimeSpan shift) =>
        entry with { Start = entry.Start + shift, End = entry.End + shift };

    public static IReadOnlyList<ProjectWorkload> ProjectHours(DayRange range, IEnumerable<Entry> entries)
    {
        return entries.Where(item => item.IsTask && !item.AllDay && item.Start is not null)
            .Select(item => (Item: item, Start: item.Start!.Value > range.Start ? item.Start.Value : range.Start,
                End: TimelineEnd(item) < range.End ? TimelineEnd(item) : range.End))
            .Where(item => item.End > item.Start)
            .GroupBy(item => (item.Item.GroupId, item.Item.Source))
            .Select(group => new ProjectWorkload(group.Key.GroupId, group.Key.Source,
                TimeSpan.FromTicks(group.Sum(item => (item.End - item.Start).Ticks))))
            .OrderByDescending(item => item.Duration).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static bool CanResizeTaskOn(Entry item, DateTime day)
    {
        var limit = day.AddDays(1);
        if (!item.IsTask || item.AllDay || item.Start is not { } start || start >= limit.AddMinutes(-1))
            return false;
        var end = TimelineEnd(item);
        return end > day && end <= limit;
    }

    public static Entry ResizeTask(Entry item, DateTime day, double changeInMinutes)
    {
        if (!CanResizeTaskOn(item, day)) return item;
        var steps = Math.Round(changeInMinutes / ResizeStepMinutes, MidpointRounding.AwayFromZero);
        if (steps == 0) return item;
        var earliest = Math.Clamp((item.Start!.Value - day).TotalMinutes + ResizeStepMinutes, 0, 1440);
        var end = TimelineEnd(item);
        var minutes = Math.Clamp((end - day).TotalMinutes + steps * ResizeStepMinutes, earliest, 1440);
        var updated = day.AddMinutes(minutes);
        return end == updated ? item : item with { End = updated };
    }

    public static Entry Reschedule(Entry entry, DateTime grabbedDay, DateTime target, bool keepTime, int taskDurationMinutes)
    {
        if (entry.Start is null && !entry.IsTask) return entry;
        var targetDay = entry.Start is { } original
            ? target.Date.AddDays((original.Date - grabbedDay.Date).Days) : target.Date;
        var allDay = keepTime && (entry.AllDay || entry.Start is null);
        var start = targetDay.Add(keepTime ? entry.Start?.TimeOfDay ?? TimeSpan.Zero : target.TimeOfDay);
        var length = entry.End - entry.Start;
        if (!keepTime && entry.IsTask && (length is null || length <= TimeSpan.Zero))
            length = entry.DurationWithoutTime ?? TimeSpan.FromMinutes(taskDurationMinutes);
        if (!keepTime && !entry.IsTask && entry.AllDay && length == TimeSpan.FromDays(1))
            length = TimeSpan.FromHours(1);
        return entry with
        {
            Start = start, End = length is { } span ? start + span : null, AllDay = allDay,
            DurationWithoutTime = allDay ? entry.DurationWithoutTime : null
        };
    }

    public static DayRange Range(DateTime day, AgendaView view, bool hideWeekends = false) => view switch
    {
        AgendaView.Day => new(day.Date, 1),
        AgendaView.ThreeDays => new(day.Date, 3),
        AgendaView.Week => new(WeekStart(day), hideWeekends ? 5 : 7),
        AgendaView.List => new(day.Date, 14),
        _ => MonthRange(day)
    };

    private static DayRange MonthRange(DateTime day)
    {
        var first = MonthStart(day);
        var start = WeekStart(first);
        var days = (first.AddMonths(1) - start).Days;
        return new(start, (days + 6) / 7 * 7);
    }

    public static IEnumerable<Entry> ForDay(IEnumerable<Entry> items, DateTime day) =>
        items.Where(x => x.IsOn(day)).OrderByDescending(x => x.AllDay)
            .ThenBy(x => x.Start).ThenByDescending(x => x.Priority);

    public static IEnumerable<Entry> OrderPlanningTasks(IEnumerable<Entry> tasks, PlanningOrder order)
    {
        DateTime DateKey(Entry task) => task.Start ?? task.Deadline ?? DateTime.MaxValue;
        TimeSpan DurationKey(Entry task) => task.DurationWithoutTime ?? (task.End - task.Start) ?? TimeSpan.MaxValue;
        var ordered = order switch
        {
            PlanningOrder.Priority => tasks.OrderByDescending(task => task.Priority).ThenBy(DateKey),
            PlanningOrder.Duration => tasks.OrderBy(DurationKey).ThenByDescending(task => task.Priority).ThenBy(DateKey),
            _ => tasks.OrderBy(DateKey).ThenByDescending(task => task.Priority)
        };
        return ordered.ThenBy(task => task.Title, StringComparer.Create(Localization.Culture, true));
    }

    public static string Time(Entry item, DateTime day)
    {
        if (item.Start is not { } start) return Translate("NoDate");
        if (item.AllDay) return item.IsTask ? Translate("NoTime") : Translate("AllDay");
        var from = start < day ? "00:00" : Date(start, "HH:mm");
        if (item.End is not { } end) return from;
        var to = end >= day.AddDays(1) ? "24:00" : Date(end, "HH:mm");
        return $"{from}–{to}";
    }

    public static List<Entry> Demo(DayRange range, DateTime today)
    {
        List<Entry> items = [];
        for (var day = range.Start; day < range.End; day = day.AddDays(1))
        {
            var key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            void Event(string name, string calendar, double hour, double length, string color, string? location = null) =>
                items.Add(new(key + CzechText(name), Translate(name), Translate(calendar), day.AddHours(hour), day.AddHours(hour + length),
                    Color: color, Location: location, GroupId: CzechText(calendar)));
            void Task(string name, string project, int priority, double? hour = null, double? length = null,
                string? section = null, IReadOnlyList<string>? labels = null) =>
                items.Add(new(key + CzechText(name), Translate(name), Translate(project), day.AddHours(hour ?? 0),
                    length is { } duration ? day.AddHours((hour ?? 0) + duration) : null, hour is null, priority,
                    GroupId: CzechText(project), SectionId: section, Labels: labels));

            if (day == today || day.DayOfWeek == DayOfWeek.Tuesday)
            {
                Event("DemoMorningPlanning", "DemoWork", 9, 0.75, "#6554D9", "Online");
                Event("DemoClientMeeting", "DemoWork", 11.5, 1, "#6554D9", Translate("DemoMeetingRoom"));
                Event("DemoRunInPark", "DemoPersonal", 17, 1, "#168776");
                Task("DemoReviewBudget", "DemoWork", 4);
                Task("DemoOrderGift", "DemoPersonal", 2);
                Task("DemoSendMaterials", "DemoAtlasProject", 3, 14, 0.75, "atlas-realizace", [Translate("DemoTeamLabel"), Translate("DemoMaterialsLabel")]);
            }
            else if (day == today.AddDays(1) || day.DayOfWeek == DayOfWeek.Wednesday)
            {
                Event("DemoFocusTime", "DemoWork", 9.5, 1.5, "#6554D9");
                Event("DemoLunchWithPetra", "DemoPersonal", 12, 1, "#168776");
                Task("DemoPrepareAgenda", "DemoAtlasProject", 3, 15, 0.75, "atlas-plan", [Translate("DemoMeetingLabel"), Translate("DemoPreparationLabel")]);
            }
            else if (day == today.AddDays(2) || day.DayOfWeek == DayOfWeek.Thursday)
            {
                Event("DemoTeamCheckIn", "DemoWork", 10, 0.75, "#6554D9");
                Event("DemoWeekendShopping", "DemoPersonal", 16, 1, "#168776");
                Task("DemoPayInvoice", "DemoHome", 4);
            }
            else if (day.DayOfWeek == DayOfWeek.Monday)
                items.Add(new(key + "planning", Translate("DemoWeeklyPlan"), Translate("DemoWork"), day, day.AddDays(1),
                    AllDay: true, Color: "#6554D9", GroupId: CzechText("DemoWork")));
            else if (day.DayOfWeek == DayOfWeek.Friday)
                Event("DemoWeeklyReview", "DemoWork", 10, 0.75, "#6554D9");
        }
        return items;
    }
}
