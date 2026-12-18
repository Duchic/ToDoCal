using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using static ToDoCal.Localization;

namespace ToDoCal;

internal static class Api
{
    public static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    public static string Query(IEnumerable<KeyValuePair<string, string>> parameters) => string.Join("&",
        parameters.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"));

    public static async Task<JsonDocument> GetAsync(HttpClient client, string path, string token, string provider,
        CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancel);
        Check(response, provider);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
    }

    public static void Check(HttpResponseMessage response, string provider)
    {
        if (response.IsSuccessStatusCode) return;
        var explanation = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => Translate("ReconnectAccount"),
            HttpStatusCode.Forbidden => Translate("CheckAccountPermissions"),
            HttpStatusCode.TooManyRequests => Translate("RequestRateLimited"),
            HttpStatusCode.ServiceUnavailable => Translate("ServiceTemporarilyUnavailable"),
            _ => Translate("RequestFailed")
        };
        throw new HttpRequestException($"{provider} · {explanation} ({(int)response.StatusCode})",
            null, response.StatusCode);
    }

    public static string? Field(this JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static bool Flag(this JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.True;

    public static string Date(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string FloatingTime(DateTime value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    public static DateTime ParseDate(string value)
    {
        if (value.Length == 10)
            return DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var timePart = value.Length > 10 ? value[10..] : "";
        if (timePart.EndsWith('Z') || timePart.Contains('+') || timePart.Contains('-'))
            return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture).LocalDateTime;
        return DateTime.Parse(value, CultureInfo.InvariantCulture);
    }

    public static void Open(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    public static string UserError(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: not null } => exception.Message,
        HttpRequestException => Translate("ServiceConnectionFailed"),
        OperationCanceledException => Translate("RequestExpiredOrCancelled"),
        IOException => Translate("FileOrTransferFailed"),
        JsonException => Translate("UnexpectedDataFormat"),
        InvalidOperationException => exception.Message,
        _ => Translate("RequestCouldNotComplete")
    };
}

internal sealed class Todoist(string token, HttpClient? http = null)
{
    private const string BaseUrl = "https://api.todoist.com/api/v1/";
    public const string DefaultProjectColor = "#808080";
    private readonly HttpClient client = http ?? Api.Http;

    private static string ColorHex(string? name) => name switch
    {
        "berry_red" => "#B8255F",
        "red" => "#DC4C3E",
        "orange" => "#C77100",
        "yellow" => "#B29104",
        "olive_green" => "#949C31",
        "lime_green" => "#65A33A",
        "green" => "#369307",
        "mint_green" => "#42A393",
        "teal" => "#148FAD",
        "sky_blue" => "#319DC0",
        "light_blue" => "#6988A4",
        "blue" => "#4180FF",
        "grape" => "#692EC2",
        "violet" => "#CA3FEE",
        "lavender" => "#A4698C",
        "magenta" => "#E05095",
        "salmon" => "#C9766F",
        "grey" => "#999999",
        "taupe" => "#8F7A69",
        _ => DefaultProjectColor
    };

    private async Task ForEachAsync(string resource, Action<JsonElement> consume, CancellationToken cancel,
        Dictionary<string, string>? filters = null, string collection = "results",
        IReadOnlyList<KeyValuePair<string, string>>? repeatedFilters = null)
    {
        var query = filters is null ? new Dictionary<string, string>() : new(filters);
        query.TryAdd("limit", "200");
        string? cursor = null;
        do
        {
            if (cursor is not null) query["cursor"] = cursor;
            var parameters = repeatedFilters is null ? query : query.Concat(repeatedFilters);
            using var page = await Api.GetAsync(client, BaseUrl + resource + "?" + Api.Query(parameters), token, "Todoist", cancel);
            foreach (var item in page.RootElement.GetProperty(collection).EnumerateArray()) consume(item);
            cursor = page.RootElement.Field("next_cursor");
        } while (!string.IsNullOrEmpty(cursor));
    }

    public async Task<TodoistSnapshot> LoadAsync(CancellationToken cancel)
    {
        Dictionary<string, AgendaGroup> projects = [];
        await ForEachAsync("projects", item =>
        {
            if (item.Field("id") is { } id && item.Field("name") is { } name)
                projects[id] = new(id, name, Writable: !item.Flag("is_archived"),
                    Color: ColorHex(item.Field("color")), Primary: item.Flag("inbox"));
        }, cancel);

        Dictionary<string, Entry> tasks = [];
        await ForEachAsync("tasks", item =>
        {
            if (ReadTask(item, projects) is { } task) tasks[task.Id] = task;
        }, cancel);

        List<TodoistSection>? sections = null;
        if (tasks.Values.Any(item => item.SectionId is not null))
        {
            try { sections = await SectionsAsync(cancel); }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // Keep the task list usable when section names are temporarily unavailable.
            }
        }
        return new(tasks.Values.ToList(), projects.Values.ToList(), sections);
    }

    public async Task<List<Entry>> LoadCompletedAsync(DayRange range, IReadOnlyList<AgendaGroup> projects, CancellationToken cancel)
    {
        var names = projects.ToDictionary(project => project.Id);
        Dictionary<string, Entry> completed = [];
        // Include neighboring due dates for overnight tasks and floating times. Stay below the API's six-week limit.
        var end = range.End.AddDays(1);
        for (var from = range.Start.AddDays(-1); from < end;)
        {
            var until = from.AddDays(Math.Min(40, (end - from).Days));
            await ForEachAsync("tasks/completed/by_due_date", item =>
            {
                if (ReadTask(item, names) is { } task && !item.Flag("is_deleted") &&
                    (AppState.InRange(task, range) || task.Deadline is { } date && date.Date >= range.Start && date.Date < range.End))
                    completed[task.Id] = task with { Completed = true };
            }, cancel, new()
            {
                ["since"] = new DateTimeOffset(from).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                ["until"] = new DateTimeOffset(until).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                ["limit"] = "50"
            }, collection: "items");
            from = until;
        }
        return completed.Values.ToList();
    }

    public async Task<List<Entry>> LoadCompletedByCompletionDateAsync(DayRange range, IReadOnlyList<AgendaGroup> projects, CancellationToken cancel)
    {
        var names = projects.ToDictionary(project => project.Id);
        var completed = new Dictionary<(string Id, DateTimeOffset Time), Entry>();
        var until = new DateTimeOffset(range.End);
        if (until > DateTimeOffset.UtcNow) until = DateTimeOffset.UtcNow;
        for (var from = new DateTimeOffset(range.Start); from < until;)
        {
            var next = from.AddDays(80);
            if (next > until) next = until;
            await ForEachAsync("tasks/completed/by_completion_date", item =>
            {
                if (!item.Flag("is_deleted") && ReadTask(item, names) is { CompletedAt: { } at } task &&
                    at >= from && at < next)
                    completed[(task.Id, at)] = task with { Completed = true };
            }, cancel, new()
            {
                ["since"] = from.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                ["until"] = next.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
            }, collection: "items");
            from = next;
        }
        return completed.Values.ToList();
    }

    public async Task<List<TaskActivity>> LoadCompletionActivityAsync(DayRange range, CancellationToken cancel)
    {
        var result = new List<TaskActivity>();
        var from = new DateTimeOffset(range.Start);
        var until = new DateTimeOffset(range.End);
        if (until > DateTimeOffset.UtcNow) until = DateTimeOffset.UtcNow;
        if (from >= until) return result;
        await ForEachAsync("activities", item =>
        {
            var kind = item.Field("event_type");
            if (item.Field("object_type") != "item" || kind is not ("completed" or "uncompleted") ||
                Identifier(item, "object_id") is not { } id || !DateTimeOffset.TryParse(item.Field("event_date"),
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) || at < from || at >= until) return;
            result.Add(new(id, Identifier(item, "parent_project_id"), at, kind == "completed", Identifier(item, "id")));
        }, cancel, new()
        {
            ["date_from"] = from.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["date_to"] = until.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
        }, repeatedFilters: [new("object_event_types", "item:completed"), new("object_event_types", "item:uncompleted")]);
        return result;

        static string? Identifier(JsonElement item, string key) =>
            item.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? value.ToString() : null;
    }

    public async Task<List<Entry>> LoadCompletedSubtasksAsync(Entry parent, IReadOnlyList<AgendaGroup> projects,
        CancellationToken cancel)
    {
        var names = projects.ToDictionary(project => project.Id);
        var completed = new Dictionary<string, Entry>();
        var end = DateTimeOffset.UtcNow;
        var earliest = parent.CreatedAt ?? end.AddDays(-80);
        while (end > earliest)
        {
            var start = end.AddDays(-80);
            if (start < earliest) start = earliest;
            await ForEachAsync("tasks/completed/by_completion_date", item =>
            {
                if (item.Field("parent_id") == parent.Id && !item.Flag("is_deleted") && ReadTask(item, names) is { } task)
                    completed[task.Id] = task with { Completed = true };
            }, cancel, new()
            {
                ["parent_id"] = parent.Id,
                ["since"] = start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                ["until"] = end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                ["limit"] = "200"
            }, collection: "items");
            end = start;
        }
        return completed.Values.ToList();
    }

    public async Task<List<Entry>> LoadOpenSubtasksAsync(Entry parent, IReadOnlyList<AgendaGroup> projects,
        CancellationToken cancel)
    {
        var names = projects.ToDictionary(project => project.Id);
        var children = new Dictionary<string, Entry>();
        await ForEachAsync("tasks", item =>
        {
            if (item.Field("parent_id") == parent.Id && ReadTask(item, names) is { } task) children[task.Id] = task;
        }, cancel, new() { ["parent_id"] = parent.Id });
        return children.Values.ToList();
    }

    private static Entry? ReadTask(JsonElement item, IReadOnlyDictionary<string, AgendaGroup> projects)
    {
        if (item.Field("id") is not { } id) return null;
        var title = item.Field("content") ?? Translate("Task");
        var groupId = item.Field("project_id") ?? "";
        var source = projects.GetValueOrDefault(groupId)?.Name ?? "Todoist";
        var due = item.TryGetProperty("due", out var dueObject) ? dueObject.Field("date") : null;
        var deadline = item.TryGetProperty("deadline", out var deadlineObject) ? deadlineObject.Field("date") : null;
        DateTime? start = due is null ? null : Api.ParseDate(due);
        var allDay = due?.Length == 10;
        DateTime? end = null;
        TimeSpan? durationWithoutTime = null;
        if (item.TryGetProperty("duration", out var duration) &&
            duration.ValueKind == JsonValueKind.Object && duration.TryGetProperty("amount", out var amount) &&
            amount.TryGetInt32(out var count) && count > 0)
        {
            var unit = duration.Field("unit");
            TimeSpan? span = unit switch
            {
                "minute" => TimeSpan.FromMinutes(count),
                "day" => TimeSpan.FromDays(count),
                _ => null
            };
            if (start is { } time && (!allDay || unit == "day")) end = time + span;
            else durationWithoutTime = span;
        }
        var priority = item.TryGetProperty("priority", out var value) && value.TryGetInt32(out var number)
            ? Math.Clamp(number, 1, 4) : 1;
        var labels = item.TryGetProperty("labels", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(label => label.ValueKind == JsonValueKind.String)
                .Select(label => label.GetString()!).Where(label => !string.IsNullOrWhiteSpace(label)).ToArray()
            : null;
        return new(id, title, source, start, end, allDay, priority,
            Notes: item.Field("description"), Url: "https://app.todoist.com/app/task/" + Uri.EscapeDataString(id),
            ParentId: item.Field("parent_id"), GroupId: groupId, RemoteId: id,
            Version: item.Field("updated_at"), Recurring: dueObject.Flag("is_recurring"),
            DurationWithoutTime: durationWithoutTime, Deadline: deadline is null ? null : Api.ParseDate(deadline),
            SectionId: item.Field("section_id"), Labels: labels,
            CreatedAt: DateTimeOffset.TryParse(item.Field("added_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                out var created) ? created : null,
            RecurrenceRule: dueObject.Flag("is_recurring") ? dueObject.Field("string") : null,
            RecurrenceLanguage: dueObject.Flag("is_recurring") ? dueObject.Field("lang") : null,
            CompletedAt: DateTimeOffset.TryParse(item.Field("completed_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var completed) ? completed : null);
    }

    public async Task<List<TodoistSection>> SectionsAsync(CancellationToken cancel)
    {
        Dictionary<string, TodoistSection> sections = [];
        await ForEachAsync("sections", item =>
        {
            if (!item.Flag("is_archived") && item.Field("id") is { } id &&
                item.Field("project_id") is { } project && item.Field("name") is { } name)
                sections[id] = new(id, project, name);
        }, cancel);
        return sections.Values.ToList();
    }

    public async Task<List<TodoistLabel>> PersonalLabelsAsync(CancellationToken cancel)
    {
        var labels = new List<TodoistLabel>();
        await ForEachAsync("labels", item =>
        {
            if (!item.Flag("is_deleted") && item.Field("name") is { Length: > 0 } name)
                labels.Add(new(name, ColorHex(item.Field("color"))));
        }, cancel);
        return labels;
    }

    public async Task<List<TodoistLabel>> SharedLabelsAsync(CancellationToken cancel)
    {
        var labels = new List<TodoistLabel>();
        await ForEachAsync("labels/shared", item =>
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                labels.Add(new(name));
        }, cancel, new() { ["omit_personal"] = "true" });
        return labels;
    }

    public async Task<string> SaveAsync(Entry draft, Entry? original, CancellationToken cancel)
    {
        Dictionary<string, object?> args = [];
        if (original is null || original.Title != draft.Title) args["content"] = draft.Title;
        if (original is null || original.Notes != draft.Notes) args["description"] = draft.Notes ?? "";
        if (original is null || original.Priority != draft.Priority) args["priority"] = draft.Priority;
        if (!(draft.Labels ?? []).SequenceEqual(original?.Labels ?? [], StringComparer.Ordinal))
            args["labels"] = draft.Labels ?? [];
        if (draft.Deadline?.Date != original?.Deadline?.Date)
            args["deadline"] = draft.Deadline is { } deadline ? new { date = Api.Date(deadline) } : null;

        JsonElement currentDue = default;
        if (original is null)
        {
            args["project_id"] = draft.GroupId;
            if (draft.SectionId is not null) args["section_id"] = draft.SectionId;
            if (draft.Start is not null && !draft.AllDay) args["auto_reminder"] = true;
        }
        else
        {
            args["id"] = original.Id;
            var fresh = await CurrentTaskAsync(original, cancel);
            fresh.TryGetProperty("due", out currentDue);
        }

        var repeatChanged = original is null || original.Recurring != draft.Recurring ||
            original.RecurrenceRule != draft.RecurrenceRule;
        if (repeatChanged || original!.Start != draft.Start || original.AllDay != draft.AllDay)
        {
            if (draft.Start is { } start)
            {
                var zone = currentDue.Field("timezone");
                var dueDate = draft.AllDay ? Api.Date(start) : zone is null
                    ? Api.FloatingTime(start) : new DateTimeOffset(start).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                Dictionary<string, object?> updatedDue = new() { ["date"] = dueDate };
                if (draft.Recurring)
                {
                    updatedDue["is_recurring"] = true;
                    updatedDue["string"] = repeatChanged ? draft.RecurrenceRule ?? currentDue.Field("string") : currentDue.Field("string") ?? draft.RecurrenceRule;
                    var language = repeatChanged ? draft.RecurrenceLanguage ?? currentDue.Field("lang") : currentDue.Field("lang") ?? draft.RecurrenceLanguage;
                    if (language is not null) updatedDue["lang"] = language;
                }
                if (!draft.AllDay && zone is not null) updatedDue["timezone"] = zone;
                args["due"] = updatedDue;
            }
            else if (draft.Recurring)
                throw new InvalidOperationException(Translate("RecurringTaskRequiresDate"));
            else if (original is not null) args["due"] = null;
        }

        var duration = draft.End - draft.Start;
        if (duration != original?.End - original?.Start || original?.AllDay != draft.AllDay)
        {
            if (duration is { } length)
                args["duration"] = new { amount = draft.AllDay ? (int)length.TotalDays : (int)length.TotalMinutes,
                    unit = draft.AllDay ? "day" : "minute" };
            else if (original?.End is not null) args["duration"] = null;
        }
        if (original is not null)
        {
            var commands = new List<Dictionary<string, object>>();
            if (args.Count > 1) commands.Add(Command("item_update", Guid.NewGuid().ToString("D"), args));
            if (original.GroupId != draft.GroupId || original.SectionId != draft.SectionId || original.ParentId != draft.ParentId)
                commands.Add(Command("item_move", Guid.NewGuid().ToString("D"), MoveArguments(original, draft)));
            if (commands.Count > 0)
            {
                using var result = await SendCommandsAsync(commands, cancel);
            }
            return original.Id;
        }

        var commandId = Guid.ParseExact(draft.Id, "N").ToString("D");
        using var json = await SendCommandAsync("item_add", commandId, args, draft.Id, cancel);
        if (json.RootElement.TryGetProperty("temp_id_mapping", out var mapping) && mapping.Field(draft.Id) is { } id)
            return id;
        throw new InvalidOperationException(Translate("MissingCreatedTaskId"));
    }

    private static Dictionary<string, object?> MoveArguments(Entry original, Entry target)
    {
        Dictionary<string, object?> args = new() { ["id"] = original.Id };
        if (target.SectionId is { } section) args["section_id"] = section;
        else args["project_id"] = target.GroupId;
        return args;
    }

    private async Task<JsonElement> CurrentTaskAsync(Entry original, CancellationToken cancel)
    {
        using var fresh = await Api.GetAsync(client, BaseUrl + "tasks/" + Uri.EscapeDataString(original.Id),
            token, "Todoist", cancel);
        if (original.Version is { } version && fresh.RootElement.Field("updated_at") is { } currentVersion &&
            currentVersion != version)
            throw new InvalidOperationException(Translate("TaskChangedSinceLoaded"));
        return fresh.RootElement.Clone();
    }

    private Task<JsonDocument> SendCommandAsync(string type, string commandId,
        Dictionary<string, object?> args, string? temporaryId, CancellationToken cancel)
        => SendCommandsAsync([Command(type, commandId, args, temporaryId)], cancel);

    private static Dictionary<string, object> Command(string type, string commandId,
        Dictionary<string, object?> args, string? temporaryId = null)
    {
        Dictionary<string, object> command = new()
        {
            ["type"] = type, ["uuid"] = commandId, ["args"] = args
        };
        if (temporaryId is not null) command["temp_id"] = temporaryId;
        return command;
    }

    private async Task<JsonDocument> SendCommandsAsync(IReadOnlyList<Dictionary<string, object>> commands, CancellationToken cancel)
    {
        var json = await SendSyncAsync(JsonSerializer.Serialize(commands), cancel);
        json.RootElement.TryGetProperty("sync_status", out var status);
        var ids = commands.Select(command => (string)command["uuid"]).ToArray();
        if (ids.All(id => status.Field(id) == "ok")) return json;
        var partial = ids.Any(id => status.Field(id) == "ok");
        var premiumOnly = status.ValueKind == JsonValueKind.Object && ids.Any(id => status.TryGetProperty(id, out var error) &&
            error.Field("error_tag") == "PREMIUM_ONLY");
        json.Dispose();
        throw new InvalidOperationException(partial ? Translate("PartialTaskEdit") : premiumOnly ? Translate("TodoistPlanRequired")
            : Translate("TodoistRejectedChange"));
    }

    private async Task<JsonDocument> SendSyncAsync(string commands, CancellationToken cancel)
    {
        // Resend the same command UUID and temporary ID so Todoist can deduplicate an already applied write.
        for (var attempt = 0; ; attempt++)
        {
            TimeSpan delay;
            using (var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "sync"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Content = new FormUrlEncodedContent([new("commands", commands)]);
                using var response = await client.SendAsync(request, cancel);
                var retryAfter = response.Headers.RetryAfter;
                var backoff = TimeSpan.FromSeconds(attempt + 1);
                delay = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow) ?? backoff;
                if (delay < backoff) delay = backoff;

                if (attempt == 2 || delay > TimeSpan.FromSeconds(5) || response.StatusCode is not
                    (HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or
                     HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                {
                    Api.Check(response, "Todoist");
                    await using var stream = await response.Content.ReadAsStreamAsync(cancel);
                    return await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
                }
            }
            await Task.Delay(delay, cancel);
        }
    }

    public Task CompleteAsync(string id, CancellationToken cancel) => ChangeCompletionAsync(id, "close", cancel);

    public Task ReopenAsync(string id, CancellationToken cancel) => ChangeCompletionAsync(id, "reopen", cancel);

    public async Task UndoRecurringCompletionAsync(Entry occurrence, Entry next, CancellationToken cancel)
    {
        var fresh = await CurrentTaskAsync(next, cancel);
        if (occurrence.Start is not { } previous || !fresh.TryGetProperty("due", out var due) ||
            !due.Flag("is_recurring") || due.Field("date") is not { } date || Api.ParseDate(date) != next.Start ||
            due.Field("string") is not { } pattern)
            throw new InvalidOperationException(Translate("TaskChangedSinceLoaded"));

        var zone = due.Field("timezone");
        var previousDate = occurrence.AllDay ? Api.Date(previous) : zone is null ? Api.FloatingTime(previous) :
            new DateTimeOffset(previous).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var restoredDue = new Dictionary<string, object?> { ["date"] = previousDate, ["string"] = pattern, ["is_recurring"] = true };
        if (zone is not null) restoredDue["timezone"] = zone;
        if (due.Field("lang") is { } language) restoredDue["lang"] = language;
        using var result = await SendCommandAsync("item_update_date_complete", Guid.NewGuid().ToString("D"),
            new() { ["id"] = occurrence.Id, ["due"] = restoredDue, ["is_forward"] = 0 }, null, cancel);
    }

    private async Task ChangeCompletionAsync(string id, string action, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "tasks/" + Uri.EscapeDataString(id) + "/" + action);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancel);
        Api.Check(response, "Todoist");
    }
}

internal sealed record GoogleAccount(string ClientId, string ClientSecret, string RefreshToken, bool CanWrite = false);

internal sealed class GoogleCalendar(GoogleAccount account, HttpClient? http = null)
{
    private const string BaseUrl = "https://www.googleapis.com/calendar/v3/";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string CalendarListScope = "https://www.googleapis.com/auth/calendar.calendarlist.readonly";
    private const string EventsScope = "https://www.googleapis.com/auth/calendar.events.readonly";
    private const string EditEventsScope = "https://www.googleapis.com/auth/calendar.events";
    private const string BundledClient = "ToDoCal.GoogleOAuthClient.json";
    private readonly HttpClient client = http ?? Api.Http;
    private readonly SemaphoreSlim tokenLock = new(1);
    private string? accessToken;
    private DateTimeOffset expires;

    public static bool HasBundledClient => typeof(GoogleCalendar).Assembly.GetManifestResourceInfo(BundledClient) is not null;

    public static async Task<GoogleAccount> ConnectAsync(string? jsonFile, CancellationToken cancel,
        bool write = false, GoogleAccount? existing = null)
    {
        var id = existing?.ClientId;
        var secret = existing?.ClientSecret;
        if (jsonFile is not null || HasBundledClient || existing is null)
        {
            using var configuration = jsonFile is null
                ? typeof(GoogleCalendar).Assembly.GetManifestResourceStream(BundledClient)
                    ?? throw new InvalidOperationException(Translate("MissingGoogleLoginConfiguration"))
                : File.OpenRead(jsonFile);
            using var json = await JsonDocument.ParseAsync(configuration, cancellationToken: cancel);
            if (!json.RootElement.TryGetProperty("installed", out var installed))
                throw new InvalidOperationException(Translate("SelectDesktopClientJson"));
            id = installed.Field("client_id");
            secret = installed.Field("client_secret");
        }
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException(Translate("MissingGoogleClientDetails"));

        var state = RandomValue();
        var verifier = RandomValue();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        Api.Open("https://accounts.google.com/o/oauth2/v2/auth?" + Api.Query(new Dictionary<string, string>
        {
            ["client_id"] = id, ["redirect_uri"] = redirect, ["response_type"] = "code",
            ["scope"] = $"{CalendarListScope} {(write ? EditEventsScope : EventsScope)}",
            ["access_type"] = "offline", ["prompt"] = "consent", ["state"] = state,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
        }));

        var code = await ReadCallbackAsync(listener, redirect, state, cancel);
        using var tokens = await PostTokenAsync(Api.Http, new Dictionary<string, string>
        {
            ["client_id"] = id, ["client_secret"] = secret, ["code"] = code,
            ["code_verifier"] = verifier, ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code"
        }, cancel);
        if (tokens.RootElement.Field("scope") is { } grantedScopes)
        {
            var granted = grantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!granted.Contains(CalendarListScope) ||
                !(granted.Contains(EditEventsScope) || !write && granted.Contains(EventsScope)))
                throw new InvalidOperationException(write
                    ? Translate("GrantCalendarWriteAccess")
                    : Translate("GrantCalendarReadAccess"));
        }
        var refresh = tokens.RootElement.Field("refresh_token") ??
            throw new InvalidOperationException(Translate("GoogleDidNotReturnRefreshToken"));
        return new(id, secret, refresh, write);
    }

    private static async Task<string> ReadCallbackAsync(
        TcpListener listener, string redirect, string state, CancellationToken cancel)
    {
        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(cancel);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            using var stream = connection.GetStream();
            try
            {
                var header = new byte[8192];
                var used = 0;
                var firstLineEnd = -1;
                while (used < header.Length)
                {
                    var read = await stream.ReadAsync(header.AsMemory(used), deadline.Token);
                    if (read == 0) break;
                    used += read;
                    var data = Encoding.ASCII.GetString(header, 0, used);
                    if (!data.Contains("\r\n\r\n", StringComparison.Ordinal)) continue;
                    firstLineEnd = data.IndexOf("\r\n", StringComparison.Ordinal);
                    break;
                }
                if (firstLineEnd < 0) continue;
                var request = Encoding.ASCII.GetString(header, 0, firstLineEnd).Split(' ');
                if (request.Length != 3 || request[0] != "GET" || !request[1].StartsWith("/?", StringComparison.Ordinal) ||
                    !Uri.TryCreate(redirect.TrimEnd('/') + request[1], UriKind.Absolute, out var uri))
                {
                    await ReplyAsync(stream, "404 Not Found", "Nenalezeno.", deadline.Token);
                    continue;
                }
                var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                if (query["state"] != state)
                {
                    await ReplyAsync(stream, "400 Bad Request", Translate("InvalidSignIn"), deadline.Token);
                    continue;
                }
                if (query["code"] is not { Length: > 0 } code)
                {
                    await ReplyAsync(stream, "400 Bad Request", Translate("SignInDenied"), deadline.Token);
                    throw new InvalidOperationException(Translate("GoogleDeniedCalendarAccess"));
                }
                await ReplyAsync(stream, "200 OK", Translate("ReturnToAppAfterSignIn"), deadline.Token);
                return code;
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            catch (IOException) when (!cancel.IsCancellationRequested) { }
        }
    }

    private static async Task ReplyAsync(NetworkStream stream, string status, string message, CancellationToken cancel)
    {
        var body = Encoding.UTF8.GetBytes(message);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(header, cancel);
        await stream.WriteAsync(body, cancel);
    }

    private static string RandomValue() => Base64Url(RandomNumberGenerator.GetBytes(32));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<JsonDocument> PostTokenAsync(HttpClient http,
        Dictionary<string, string> arguments, CancellationToken cancel)
    {
        using var content = new FormUrlEncodedContent(arguments);
        using var response = await http.PostAsync(TokenUrl, content, cancel);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            throw new HttpRequestException(Translate("GoogleSignInExpired"),
                null, response.StatusCode);
        Api.Check(response, "Google");
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
    }

    private async Task<string> GetTokenAsync(CancellationToken cancel)
    {
        await tokenLock.WaitAsync(cancel);
        try
        {
            if (accessToken is not null && expires > DateTimeOffset.UtcNow.AddMinutes(1)) return accessToken;
            using var json = await PostTokenAsync(client, new Dictionary<string, string>
            {
                ["client_id"] = account.ClientId, ["client_secret"] = account.ClientSecret,
                ["refresh_token"] = account.RefreshToken, ["grant_type"] = "refresh_token"
            }, cancel);
            accessToken = json.RootElement.GetProperty("access_token").GetString()!;
            expires = DateTimeOffset.UtcNow.AddSeconds(json.RootElement.GetProperty("expires_in").GetInt32());
            return accessToken;
        }
        finally { tokenLock.Release(); }
    }

    private async Task ForEachAsync(string path, Dictionary<string, string> query, string token,
        Action<JsonElement> consume, CancellationToken cancel)
    {
        string? next;
        do
        {
            using var page = await Api.GetAsync(client, BaseUrl + path + "?" + Api.Query(query), token, "Google", cancel);
            if (page.RootElement.TryGetProperty("items", out var items))
                foreach (var item in items.EnumerateArray()) consume(item);
            next = page.RootElement.Field("nextPageToken");
            if (!string.IsNullOrEmpty(next)) query["pageToken"] = next;
        } while (!string.IsNullOrEmpty(next));
    }

    public async Task<List<AgendaGroup>> CalendarsAsync(CancellationToken cancel)
    {
        var token = await GetTokenAsync(cancel);
        List<AgendaGroup> calendars = [];
        await ForEachAsync("users/me/calendarList", new() { ["minAccessRole"] = "reader", ["showHidden"] = "true" }, token, item =>
        {
            if (item.Field("id") is not { } id) return;
            calendars.Add(new(id, item.Field("summaryOverride") ?? item.Field("summary") ?? Translate("GoogleCalendar"),
                item.Flag("selected"), item.Field("accessRole") is "owner" or "writer",
                item.Field("backgroundColor"), item.Flag("primary")));
        }, cancel);
        return calendars;
    }

    public async Task<List<Entry>> LoadAsync(DayRange range, IEnumerable<AgendaGroup> calendars, CancellationToken cancel)
    {
        var token = await GetTokenAsync(cancel);
        using var limit = new SemaphoreSlim(4);
        var loads = calendars.Select(async calendar =>
        {
            List<Entry> events = [];
            await limit.WaitAsync(cancel);
            try
            {
                var query = new Dictionary<string, string>
                {
                    ["singleEvents"] = "true", ["maxResults"] = "250",
                    ["timeMin"] = new DateTimeOffset(range.Start).ToString("O", CultureInfo.InvariantCulture),
                    ["timeMax"] = new DateTimeOffset(range.End).ToString("O", CultureInfo.InvariantCulture)
                };
                await ForEachAsync($"calendars/{Uri.EscapeDataString(calendar.Id)}/events", query, token, item =>
                {
                    if (item.Field("status") == "cancelled" || item.Field("id") is not { } id ||
                        !item.TryGetProperty("start", out var start) || !item.TryGetProperty("end", out var end)) return;
                    var date = start.Field("date");
                    var from = date ?? start.Field("dateTime");
                    var to = end.Field("date") ?? end.Field("dateTime");
                    if (from is null || to is null) return;
                    events.Add(new(calendar.Id + "/" + id, item.Field("summary") ?? Translate("Event"),
                        calendar.Name, Api.ParseDate(from), Api.ParseDate(to), date is not null,
                        Color: calendar.Color, Location: item.Field("location"), Notes: item.Field("description"),
                        Url: item.Field("htmlLink"), GroupId: calendar.Id, RemoteId: id, Version: item.Field("etag"),
                        Editable: calendar.Writable && !item.Flag("locked") && item.Field("eventType") is null or "default",
                        Recurring: item.Field("recurringEventId") is not null));
                }, cancel);
            }
            finally { limit.Release(); }
            return events;
        });
        return (await Task.WhenAll(loads)).SelectMany(x => x).DistinctBy(x => x.Id).ToList();
    }

    public async Task<string?> SaveAsync(Entry draft, Entry? original, CancellationToken cancel)
    {
        if (!account.CanWrite) throw new InvalidOperationException(Translate("EnableCalendarEditingInSettings"));
        var token = await GetTokenAsync(cancel);
        var creating = original is null;
        var path = BaseUrl + $"calendars/{Uri.EscapeDataString(draft.GroupId!)}/events";
        if (!creating) path += "/" + Uri.EscapeDataString(original!.RemoteId!);

        Dictionary<string, object?> data = [];
        if (creating) data["id"] = draft.Id;
        if (creating || draft.Title != original!.Title) data["summary"] = draft.Title;
        if (creating || draft.Notes != original!.Notes) data["description"] = draft.Notes ?? "";
        if (creating || draft.Location != original!.Location) data["location"] = draft.Location ?? "";
        if (creating || draft.Start != original!.Start || draft.End != original.End || draft.AllDay != original.AllDay)
        {
            data["start"] = Time(draft.Start!.Value);
            data["end"] = Time(draft.End!.Value);
        }
        if (data.Count == 0) return original?.Version;

        using var request = new HttpRequestMessage(creating ? HttpMethod.Post : HttpMethod.Patch, path)
        {
            Content = JsonContent.Create(data)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (original?.Version is { } etag) request.Headers.TryAddWithoutValidation("If-Match", etag);
        using var response = await client.SendAsync(request, cancel);
        if (response.StatusCode == HttpStatusCode.PreconditionFailed)
            throw new InvalidOperationException(Translate("EventChangedSinceLoaded"));
        if (creating && response.StatusCode == HttpStatusCode.Conflict)
        {
            using var existing = await Api.GetAsync(client, path + "/" + draft.Id, token, "Google", cancel);
            if (existing.RootElement.Field("id") == draft.Id) return existing.RootElement.Field("etag");
        }
        Api.Check(response, "Google");
        return response.Headers.ETag?.ToString();

        Dictionary<string, object?> Time(DateTime value)
        {
            if (draft.AllDay)
                return new() { ["date"] = Api.Date(value), ["dateTime"] = null, ["timeZone"] = null };
            return new() { ["dateTime"] = new DateTimeOffset(value).ToString("O", CultureInfo.InvariantCulture), ["date"] = null };
        }
    }
}
