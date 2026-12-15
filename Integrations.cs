using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
            HttpStatusCode.Unauthorized => "Připojte účet znovu.",
            HttpStatusCode.Forbidden => "Zkontrolujte oprávnění účtu a nastavení služby.",
            HttpStatusCode.TooManyRequests => "Služba omezila počet požadavků. Zkuste to později.",
            _ => "Požadavek se nezdařil."
        };
        throw new HttpRequestException($"{provider} · {explanation} ({(int)response.StatusCode})",
            null, response.StatusCode);
    }

    public static string? Field(this JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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
        HttpRequestException => "Připojení ke službě se nezdařilo. Zkontrolujte internet.",
        OperationCanceledException => "Požadavek vypršel nebo byl zrušen.",
        IOException => "Přenos dat nebo čtení souboru se nezdařilo.",
        JsonException => "Data mají neočekávaný formát.",
        InvalidOperationException => exception.Message,
        _ => "Požadavek se nepodařilo dokončit."
    };
}

internal sealed class Todoist(string token, HttpClient? http = null)
{
    private const string BaseUrl = "https://api.todoist.com/api/v1/";
    private readonly HttpClient client = http ?? Api.Http;

    private async Task ForEachAsync(string resource, Action<JsonElement> consume, CancellationToken cancel)
    {
        string? cursor = null;
        do
        {
            var query = cursor is null ? "limit=200" : $"limit=200&cursor={Uri.EscapeDataString(cursor)}";
            using var page = await Api.GetAsync(client, BaseUrl + resource + "?" + query, token, "Todoist", cancel);
            foreach (var item in page.RootElement.GetProperty("results").EnumerateArray()) consume(item);
            cursor = page.RootElement.Field("next_cursor");
        } while (!string.IsNullOrEmpty(cursor));
    }

    public async Task<List<Entry>> LoadAsync(CancellationToken cancel)
    {
        Dictionary<string, string> projects = [];
        await ForEachAsync("projects", item =>
        {
            if (item.Field("id") is { } id && item.Field("name") is { } name) projects[id] = name;
        }, cancel);

        Dictionary<string, Entry> tasks = [];
        await ForEachAsync("tasks", item =>
        {
            if (item.Field("id") is not { } id) return;
            var title = item.Field("content") ?? "Úkol";
            var source = projects.GetValueOrDefault(item.Field("project_id") ?? "", "Todoist");
            var due = item.TryGetProperty("due", out var dueObject) ? dueObject.Field("date") : null;
            DateTime? start = due is null ? null : Api.ParseDate(due);
            DateTime? end = null;
            if (start is { } time && due?.Length > 10 && item.TryGetProperty("duration", out var duration) &&
                duration.ValueKind == JsonValueKind.Object && duration.TryGetProperty("amount", out var amount) &&
                amount.TryGetInt32(out var count) && count > 0 && duration.Field("unit") == "minute")
                end = time.AddMinutes(count);
            var priority = item.TryGetProperty("priority", out var value) && value.TryGetInt32(out var number)
                ? Math.Clamp(number, 1, 4) : 1;
            tasks[id] = new(id, title, source, start, end, due?.Length == 10, priority,
                Notes: item.Field("description"), Url: "https://app.todoist.com/app/task/" + Uri.EscapeDataString(id),
                ParentId: item.Field("parent_id"));
        }, cancel);
        return tasks.Values.ToList();
    }

    public async Task CompleteAsync(string id, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "tasks/" + Uri.EscapeDataString(id) + "/close");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancel);
        Api.Check(response, "Todoist");
    }
}

internal sealed record GoogleAccount(string ClientId, string ClientSecret, string RefreshToken);

internal sealed class GoogleCalendar(GoogleAccount account, HttpClient? http = null)
{
    private const string BaseUrl = "https://www.googleapis.com/calendar/v3/";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string CalendarListScope = "https://www.googleapis.com/auth/calendar.calendarlist.readonly";
    private const string EventsScope = "https://www.googleapis.com/auth/calendar.events.readonly";
    private const string BundledClient = "ToDoCal.GoogleOAuthClient.json";
    private readonly HttpClient client = http ?? Api.Http;
    private readonly SemaphoreSlim tokenLock = new(1);
    private string? accessToken;
    private DateTimeOffset expires;

    public static bool HasBundledClient => typeof(GoogleCalendar).Assembly.GetManifestResourceInfo(BundledClient) is not null;

    public static async Task<GoogleAccount> ConnectAsync(string? jsonFile, CancellationToken cancel)
    {
        using var configuration = jsonFile is null
            ? typeof(GoogleCalendar).Assembly.GetManifestResourceStream(BundledClient)
                ?? throw new InvalidOperationException("V této verzi chybí konfigurace přihlášení ke Googlu.")
            : File.OpenRead(jsonFile);
        using var json = await JsonDocument.ParseAsync(configuration, cancellationToken: cancel);
        if (!json.RootElement.TryGetProperty("installed", out var installed) ||
            installed.Field("client_id") is not { Length: > 0 } id ||
            installed.Field("client_secret") is not { Length: > 0 } secret)
            throw new InvalidOperationException("Vyberte soubor JSON klienta OAuth typu Aplikace pro počítače.");

        var state = RandomValue();
        var verifier = RandomValue();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        Api.Open("https://accounts.google.com/o/oauth2/v2/auth?" + Api.Query(new Dictionary<string, string>
        {
            ["client_id"] = id, ["redirect_uri"] = redirect, ["response_type"] = "code",
            ["scope"] = $"{CalendarListScope} {EventsScope}",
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
            if (!granted.Contains(CalendarListScope) || !granted.Contains(EventsScope))
                throw new InvalidOperationException("V prohlížeči povolte čtení seznamu kalendářů i událostí.");
        }
        var refresh = tokens.RootElement.Field("refresh_token") ??
            throw new InvalidOperationException("Google nevydal obnovovací token. Zkuste připojení zopakovat.");
        return new(id, secret, refresh);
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
                    await ReplyAsync(stream, "400 Bad Request", "Neplatné přihlášení.", deadline.Token);
                    continue;
                }
                if (query["code"] is not { Length: > 0 } code)
                {
                    await ReplyAsync(stream, "400 Bad Request", "Přihlášení bylo odmítnuto.", deadline.Token);
                    throw new InvalidOperationException("Google nepovolil přístup ke kalendáři.");
                }
                await ReplyAsync(stream, "200 OK", "Přihlášení proběhlo. Vraťte se do ToDoCal.", deadline.Token);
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
            throw new HttpRequestException("Google · Přihlášení vypršelo nebo bylo odmítnuto. Připojte účet znovu.",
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

    public async Task<List<Entry>> LoadAsync(DayRange range, CancellationToken cancel)
    {
        var token = await GetTokenAsync(cancel);
        List<(string Id, string Name, string? Color)> calendars = [];
        await ForEachAsync("users/me/calendarList", new() { ["minAccessRole"] = "reader" }, token, item =>
        {
            if (item.Field("id") is not { } id) return;
            if (!item.TryGetProperty("selected", out var selected) || selected.ValueKind != JsonValueKind.True) return;
            calendars.Add((id, item.Field("summaryOverride") ?? item.Field("summary") ?? "Google Kalendář",
                item.Field("backgroundColor")));
        }, cancel);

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
                    events.Add(new(calendar.Id + "/" + id, item.Field("summary") ?? "Událost",
                        calendar.Name, Api.ParseDate(from), Api.ParseDate(to), date is not null,
                        Color: calendar.Color, Location: item.Field("location"), Notes: item.Field("description"),
                        Url: item.Field("htmlLink")));
                }, cancel);
            }
            finally { limit.Release(); }
            return events;
        });
        return (await Task.WhenAll(loads)).SelectMany(x => x).DistinctBy(x => x.Id).ToList();
    }
}
