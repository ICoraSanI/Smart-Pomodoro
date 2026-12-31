using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;

namespace Pomodoro;

public record Account(string Id, string Provider, string Client, byte[] Secret);
public record Calendar(string Account, string Id, string Title, string Color, bool Visible)
{
    public Calendar(string account, string id, string title, string color, long visible) : this(account, id, title, color, visible != 0) { }
    public override string ToString() => Title + "  ·  " + Account[..Math.Min(Account.Length, 6)];
}
public record Appointment(string Account, string Calendar, string Id, string Title, string Start, string Finish, string Version, string Pending)
{
    public bool AllDay { get; init; }
    public DateTimeOffset From => DateTimeOffset.Parse(Start).ToLocalTime();
    public DateTimeOffset Until => DateTimeOffset.Parse(Finish).ToLocalTime();
    public static string Stamp(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");
    public override string ToString() => AllDay ? $"{From:ddd dd MMM} · All day · {Title}   {Pending}" :
        $"{From:ddd dd MMM  HH:mm} – {Until:HH:mm}   {Title}   {Pending}";
}

public record CalendarLink(string Account, string Calendar, string Id)
{
    public static CalendarLink Of(Appointment item) => new(item.Account, item.Calendar, item.Id);
}

public sealed class CalendarSync(Database store, HttpClient http)
{
    readonly SemaphoreSlim gate = new(1);
    readonly CancellationTokenSource shutdown = new();
    readonly Dictionary<string, DateTimeOffset> retryAfter = [];
    static string LinkKey(long taskId, string kind) => $"calendar_link:{taskId}:{kind}";
    public Task<CalendarLink?> Link(long taskId, string kind) => store.Read(db =>
    {
        var value = db.ExecuteScalar<string>("select value from preferences where key=@key", new { key = LinkKey(taskId, kind) });
        return value == null ? null : JsonSerializer.Deserialize<CalendarLink>(value);
    });
    public Task Unlink(long taskId, string kind) => store.Write(db =>
        db.Execute("delete from preferences where key=@key", new { key = LinkKey(taskId, kind) }));

    public Task<Appointment?> Find(CalendarLink link) => store.Read(db =>
        db.QuerySingleOrDefault<Appointment>("select * from events where account=@Account and calendar=@Calendar and id=@Id", link));

    static void ReplaceLinks(Microsoft.Data.Sqlite.SqliteConnection db, Appointment old, Appointment? next)
    {
        var previous = JsonSerializer.Serialize(CalendarLink.Of(old));
        if (next == null) db.Execute("delete from preferences where key like 'calendar_link:%' and value=@previous", new { previous });
        else db.Execute("update preferences set value=@value where key like 'calendar_link:%' and value=@previous",
            new { previous, value = JsonSerializer.Serialize(CalendarLink.Of(next)) });
    }
    public async Task Shutdown()
    {
        shutdown.Cancel();
        await gate.WaitAsync();
        gate.Release();
    }
    const string Google = "https://www.googleapis.com/calendar/v3/";
    const string Graph = "https://graph.microsoft.com/v1.0/me/";
    static string Encode(string value) => Uri.EscapeDataString(value);
    static string Random() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static string Scope(bool google) => google ? "https://www.googleapis.com/auth/calendar.events https://www.googleapis.com/auth/calendar.calendarlist.readonly" : "offline_access Calendars.ReadWrite User.Read";
    static string TokenUrl(bool google) => google ? "https://oauth2.googleapis.com/token" : "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    static byte[] Protect(string secret) => ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), null, DataProtectionScope.CurrentUser);
    static string Unprotect(byte[] secret) => Encoding.UTF8.GetString(ProtectedData.Unprotect(secret, null, DataProtectionScope.CurrentUser));
    record Credentials(string Refresh, string ClientSecret);
    async Task<JsonNode> Token(bool google, Dictionary<string, string> parameters, CancellationToken cancel)
    {
        using var request = new FormUrlEncodedContent(parameters);
        using var response = await http.PostAsync(TokenUrl(google), request, cancel);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Calendar authorization failed. Check the client configuration or reconnect.");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(cancel))!;
    }

    public async Task Connect(string provider, string client, string secret, string? reconnect = null, CancellationToken cancel = default)
    {
        bool google = provider == "Google";
        if (string.IsNullOrWhiteSpace(client)) throw new ArgumentException("Enter the OAuth client ID.");
        var state = Random();
        var verifier = Random();
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        int port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        string redirect = google ? $"http://127.0.0.1:{port}/" : $"http://localhost:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(redirect);
        listener.Start();
        string authorize = google ? "https://accounts.google.com/o/oauth2/v2/auth" : "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";
        var url = authorize + "?response_type=code&client_id=" + Encode(client) + "&redirect_uri=" + Encode(redirect)
            + "&scope=" + Encode(Scope(google)) + "&state=" + state + "&code_challenge=" + challenge + "&code_challenge_method=S256"
            + (google ? "&access_type=offline&prompt=consent" : "");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
        var query = context.Request.QueryString;
        bool valid = query["state"] == state && !string.IsNullOrEmpty(query["code"]);
        var message = Encoding.UTF8.GetBytes(valid ? "Return to Smart Pomodoro." : "Authorization cancelled.");
        await context.Response.OutputStream.WriteAsync(message);
        context.Response.Close();
        if (!valid) throw new InvalidOperationException("Authorization cancelled.");
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = client,
            ["code"] = query["code"]!,
            ["redirect_uri"] = redirect,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = verifier
        };
        if (google && secret.Length > 0) parameters["client_secret"] = secret;
        var response = await Token(google, parameters, timeout.Token);
        var credentials = new Credentials(response["refresh_token"]?.ToString() ?? throw new InvalidOperationException("No refresh token returned."), secret);
        var identity = await Identity(google, response["access_token"]!.ToString(), timeout.Token);
        await gate.WaitAsync(timeout.Token);
        try
        {
            await store.Write(db =>
            {
                var known = db.ExecuteScalar<string>("select key from preferences where key like 'account_identity:%' and value=@identity", new { identity = identity.Id });
                var id = known?["account_identity:".Length..] ?? reconnect ?? Guid.NewGuid().ToString("N");
                if (reconnect != null && id != reconnect) throw new InvalidOperationException("Choose the original account to reconnect.");
                var previous = db.ExecuteScalar<string>("select value from preferences where key=@key", new { key = "account_identity:" + id });
                if (previous != null && previous != identity.Id) throw new InvalidOperationException("Choose the original account to reconnect.");
                if (reconnect != null && previous == null && db.ExecuteScalar<int>("select count(*) from events where account=@id and pending!=''", new { id }) > 0)
                    throw new InvalidOperationException("Resolve pending changes before reconnecting this older account.");
                var account = new Account(id, provider, client, Protect(JsonSerializer.Serialize(credentials)));
                db.Execute("insert or replace into accounts values(@Id,@Provider,@Client,@Secret)", account);
                Database.Put(db, "account_identity:" + id, identity.Id);
                Database.Put(db, "account_name:" + id, identity.Name);
            });
        }
        finally { gate.Release(); }
        await Sync();
    }

    async Task<(string Id, string Name)> Identity(bool google, string token, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, google ? Google + "users/me/calendarList/primary" : Graph + "?" + "$select=id,displayName,mail,userPrincipalName");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var result = await http.SendAsync(request, cancel);
        result.EnsureSuccessStatusCode();
        var data = JsonNode.Parse(await result.Content.ReadAsStringAsync(cancel))!;
        var id = data["id"]?.ToString() ?? throw new InvalidDataException("Calendar account identity unavailable.");
        var email = google ? id : data["mail"]?.ToString() ?? data["userPrincipalName"]?.ToString() ?? "";
        var name = data[google ? "summary" : "displayName"]?.ToString() ?? "";
        return ((google ? "Google:" : "Microsoft:") + id, name == email ? email : $"{name} {email}".Trim());
    }

    public static (string Client, string CompatibilityValue) Configuration(string provider)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "calendar-public.json");
        if (!File.Exists(path)) throw new InvalidOperationException("Calendar sign-in is not configured in this build. Ask the application owner to configure the public OAuth registration.");
        var providerConfig = JsonNode.Parse(File.ReadAllText(path))?[provider];
        var client = providerConfig?["clientId"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(client)) throw new InvalidOperationException(provider + " sign-in is not configured by the application owner.");
        return (client, providerConfig?["desktopCompatibilityValue"]?.ToString() ?? "");
    }
    public async Task Disconnect(Account account)
    {
        await gate.WaitAsync();
        try
        {
            await store.Write(db =>
            {
                if (db.ExecuteScalar<int>("select count(*) from events where account=@Id and pending!=''", account) > 0)
                    throw new InvalidOperationException("Resolve pending calendar changes before disconnecting.");
                foreach (var item in db.Query<Appointment>("select * from events where account=@Id", account)) ReplaceLinks(db, item, null);
                db.Execute("delete from preferences where key in ('account_name:'||@Id,'account_identity:'||@Id,'account_sync:'||@Id,'account_status:'||@Id)", account);
                db.Execute("delete from events where account=@Id; delete from calendars where account=@Id; delete from accounts where id=@Id", account);
            });
        }
        finally { gate.Release(); }
    }
    public Task DiscardPending(Appointment item) => store.Write(db =>
    {
        if (db.Execute("delete from events where account=@Account and calendar=@Calendar and id=@Id and pending=@Pending and version=@Version and title=@Title and start=@Start and finish=@Finish", item) != 1)
            throw new InvalidOperationException("The pending event changed. Refresh first.");
        if (item.Pending == "Create") ReplaceLinks(db, item, null);
    });

    public async Task<Appointment?> RemoteVersion(Appointment item)
    {
        if (item.Pending == "Create") throw new InvalidOperationException("This event is waiting to be created.");
        await gate.WaitAsync(shutdown.Token);
        try
        {
            var account = (await Accounts()).Single(x => x.Id == item.Account);
            bool google = account.Provider == "Google";
            var token = await Refresh(account, google);
            var path = (google ? Google : Graph) + "calendars/" + Encode(item.Calendar) + "/events/" + Encode(item.Id);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (!google) request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
            using var response = await http.SendAsync(request, shutdown.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(shutdown.Token))!;
            return Parse(data, item.Account, item.Calendar, google);
        }
        finally { gate.Release(); }
    }
    public Task<Account[]> Accounts() => store.Read(db => db.Query<Account>("select * from accounts").ToArray());
    public Task<Calendar[]> Calendars() => store.Read(db => db.Query<Calendar>("select * from calendars order by title").ToArray());
    public Task<Appointment[]> Pending() => store.Read(db => db.Query<Appointment>("select * from events where pending!=''").ToArray());
    static string DayKey(string account, string calendar) => "all_day:" + account + ":" + calendar;
    public Task<Appointment[]> Events() => store.Read(db =>
    {
        var days = db.Query<(string Key, string Value)>("select key,value from preferences where key like 'all_day:%'")
            .ToDictionary(x => x.Key, x => JsonSerializer.Deserialize<HashSet<string>>(x.Value)!);
        return db.Query<Appointment>("""
            select e.* from events e join calendars c on c.account=e.account and c.id=e.calendar
            where c.visible=1 and e.pending!='Delete' order by start
            """).Select(e => days.TryGetValue(DayKey(e.Account, e.Calendar), out var ids) && ids.Contains(e.Id)
                ? e with { AllDay = true } : e).ToArray();
    });

    public async Task Save(Appointment item, string operation, long taskId = 0, string kind = "")
    {
        if (item.Until <= item.From || string.IsNullOrWhiteSpace(item.Title))
            throw new InvalidDataException("Enter a title and an end time after the start.");
        await gate.WaitAsync();
        try
        {
            if (operation == "Delete" && item.Pending == "Create") operation = "Cancel";
            if (operation == "Cancel" || item.Account == "local" && operation == "Delete")
            {
                await store.Write(db =>
                {
                    db.Execute("delete from events where account=@Account and calendar=@Calendar and id=@Id", item);
                    ReplaceLinks(db, item, null);
                });
                return;
            }
            await store.Write(db =>
            {
                if (taskId != 0)
                {
                    var key = LinkKey(taskId, kind);
                    var link = JsonSerializer.Serialize(CalendarLink.Of(item));
                    var previous = db.ExecuteScalar<string>("select value from preferences where key=@key", new { key });
                    if (previous != null && previous != link) throw new InvalidOperationException("This task already has a linked event.");
                    Database.Put(db, key, link);
                }
                db.Execute("""
                    insert or replace into events values(@Account,@Calendar,@Id,@Title,@Start,@Finish,@Version,@Pending)
                """, item with { Pending = operation });
            });
        }
        finally { gate.Release(); }
        if (item.Account != "local") await Sync();
    }

    public async Task Sync()
    {
        await gate.WaitAsync(shutdown.Token);
        try
        {
            var errors = new List<string>();
            foreach (var account in await Accounts())
            {
                try
                {
                    if (retryAfter.TryGetValue(account.Id, out var retry) && retry > DateTimeOffset.UtcNow)
                        throw new InvalidOperationException($"Provider rate limit. Retry after {retry.ToLocalTime():t}.");
                    await SyncAccount(account);
                    await store.Write(db =>
                    {
                        Database.Put(db, "account_sync:" + account.Id, DateTime.Now.ToString("g"));
                        Database.Put(db, "account_status:" + account.Id, "Connected");
                    });
                }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    errors.Add(account.Provider + " " + account.Id[..Math.Min(6, account.Id.Length)] + "  " + ex.Message);
                    await store.Save("account_status:" + account.Id, "Sync failed. " + ex.Message);
                }
            }
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
        }
        finally { gate.Release(); }
    }

    async Task<string> Refresh(Account account, bool google)
    {
        var credentials = JsonSerializer.Deserialize<Credentials>(Unprotect(account.Secret))!;
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = account.Client,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = credentials.Refresh
        };
        if (google && credentials.ClientSecret.Length > 0) fields["client_secret"] = credentials.ClientSecret;
        var response = await Token(google, fields, shutdown.Token);
        string bearer = response["access_token"]!.ToString();
        if (response["refresh_token"] is JsonNode refresh)
        {
            var secret = Protect(JsonSerializer.Serialize(credentials with { Refresh = refresh.ToString() }));
            await store.Write(db => db.Execute("update accounts set secret=@secret where id=@Id", new { secret, account.Id }));
        }
        return bearer;
    }

    async Task SyncAccount(Account account)
    {
        bool google = account.Provider == "Google";
        var bearer = await Refresh(account, google);
        string host = google ? Google : Graph;
        async Task<JsonNode> Send(string url, string method = "GET", object? body = null, string version = "")
        {
            if (!url.StartsWith(host, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected calendar host.");
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (!google) request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\"");
            if (version != "") request.Headers.TryAddWithoutValidation("If-Match", version);
            if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var result = await http.SendAsync(request, shutdown.Token);
            if (result.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                retryAfter[account.Id] = result.Headers.RetryAfter?.Date ?? DateTimeOffset.UtcNow.Add(result.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(5));
                throw new InvalidOperationException("Calendar provider unavailable. Pending changes will retry later.");
            }
            if (result.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict)
                throw new InvalidOperationException("Calendar conflict. Local changes are pending.");
            if (method == "DELETE" && result.StatusCode == HttpStatusCode.NotFound) return new JsonObject();
            result.EnsureSuccessStatusCode();
            if (result.StatusCode == HttpStatusCode.NoContent) return new JsonObject();
            return JsonNode.Parse(await result.Content.ReadAsStringAsync(shutdown.Token))!;
        }
        async Task<List<JsonNode>> Pages(string url)
        {
            var items = new List<JsonNode>();
            string? next = url;
            while (next != null)
            {
                var data = await Send(next);
                items.AddRange(data[google ? "items" : "value"]!.AsArray().Select(x => x!));
                next = google ? data["nextPageToken"] is JsonNode token ? url + (url.Contains('?') ? "&" : "?") + "pageToken=" + Encode(token.ToString()) : null
                    : data["@odata.nextLink"]?.ToString();
            }
            return items;
        }
        var calendars = await Pages(host + (google ? "users/me/calendarList" : "calendars"));
        var ids = calendars.Select(c => c["id"]!.ToString()).ToHashSet();
        await store.Write(db =>
        {
            foreach (var c in calendars)
            {
                string id = c["id"]!.ToString();
                string title = c[google ? "summary" : "name"]?.ToString() ?? id;
                string color = c[google ? "backgroundColor" : "hexColor"]?.ToString() ?? "#087E73";
                db.Execute("""
                    insert into calendars values(@Id,@id2,@title,@color,1)
                    on conflict(account,id) do update set title=excluded.title,color=excluded.color
                    """, new { account.Id, id2 = id, title, color });
            }
            foreach (var old in db.Query<string>("select id from calendars where account=@Id", account).Where(x => !ids.Contains(x)))
                db.Execute("delete from calendars where account=@Id and id=@old", new { account.Id, old });
        });
        foreach (var calendar in ids)
        {
            string path = host + "calendars/" + Encode(calendar) + "/";
            var pending = await store.Read(db => db.Query<Appointment>(
                "select * from events where account=@Id and calendar=@calendar and pending!=''", new { account.Id, calendar }).ToArray());
            foreach (var item in pending)
            {
                var create = item.Pending == "Create";
                string url = path + "events" + (create ? "" : "/" + Encode(item.Id));
                object Time(string date) => google ? new { dateTime = date } : new { dateTime = date.TrimEnd('Z'), timeZone = "UTC" };
                var payload = new Dictionary<string, object>
                {
                    [google ? "summary" : "subject"] = item.Title,
                    ["start"] = Time(item.Start),
                    ["end"] = Time(item.Finish)
                };
                if (create) payload[google ? "id" : "transactionId"] = item.Id;
                var method = create ? "POST" : item.Pending == "Delete" ? "DELETE" : "PATCH";
                if (!create && item.Version == "") throw new InvalidOperationException("Missing event version. Refresh before editing.");
                var result = await Send(url, method, method == "DELETE" ? null : payload, item.Version);
                await store.Write(db =>
                {
                    db.Execute("delete from events where account=@Account and calendar=@Calendar and id=@Id and pending=@Pending and title=@Title and start=@Start and finish=@Finish", item);
                    var updated = method == "DELETE" ? null : Parse(result, account.Id, calendar, google);
                    ReplaceLinks(db, item, updated);
                    if (updated != null) Insert(db, updated);
                });
            }
            var begin = Encode(Appointment.Stamp(DateTimeOffset.Now.AddMonths(-2)));
            var end = Encode(Appointment.Stamp(DateTimeOffset.Now.AddMonths(12)));
            var urlView = path + (google ? $"events?singleEvents=true&timeMin={begin}&timeMax={end}" :
                $"calendarView?startDateTime={begin}&endDateTime={end}");
            var zone = calendars.First(c => c["id"]!.ToString() == calendar)["timeZone"]?.ToString();
            var events = (await Pages(urlView)).Where(e => e["status"]?.ToString() != "cancelled" && e["isCancelled"]?.ToString() != "true")
                .Select(e => Parse(e, account.Id, calendar, google, zone)).ToArray();
            await store.Write(db =>
            {
                db.Execute("delete from events where account=@Id and calendar=@calendar and pending=''", new { account.Id, calendar });
                foreach (var item in events) Insert(db, item);
                Database.Put(db, DayKey(account.Id, calendar), JsonSerializer.Serialize(events.Where(x => x.AllDay).Select(x => x.Id)));
            });
        }
    }

    static void Insert(Microsoft.Data.Sqlite.SqliteConnection db, Appointment item) =>
        db.Execute("insert or ignore into events values(@Account,@Calendar,@Id,@Title,@Start,@Finish,@Version,@Pending)", item);
    static Appointment Parse(JsonNode data, string account, string calendar, bool google, string? calendarZone = null)
    {
        string Time(string field)
        {
            var value = data[field]!;
            if (value["date"] is JsonNode date)
            {
                var day = DateTime.ParseExact(date.ToString(), "yyyy-MM-dd", null);
                var zone = value["timeZone"]?.ToString() ?? calendarZone;
                return Appointment.Stamp(zone == null ? day : TimeZoneInfo.ConvertTimeToUtc(day, TimeZoneInfo.FindSystemTimeZoneById(zone)));
            }
            var text = value["dateTime"]!.ToString();
            return Appointment.Stamp(DateTimeOffset.Parse(text, null, System.Globalization.DateTimeStyles.AssumeUniversal));
        }
        return new(account, calendar, data["id"]!.ToString(), data[google ? "summary" : "subject"]?.ToString() ?? "Busy",
            Time("start"), Time("end"), data[google ? "etag" : "@odata.etag"]?.ToString() ?? "", "")
        {
            AllDay = data["start"]?["date"] != null || data["isAllDay"]?.GetValue<bool>() == true
        };
    }
}
