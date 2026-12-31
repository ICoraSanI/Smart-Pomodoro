using System.Net;
using System.Text;
using System.Security.Cryptography;
using Dapper;
using Pomodoro;

sealed class CalendarDouble : HttpMessageHandler
{
    public bool Offline;
    public int Writes;
    public bool Conflict;
    public bool RateLimit;
    public bool Revoked;
    public bool AllDay;
    public int Requests;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        Requests++;
        if (Offline) throw new HttpRequestException("offline");
        if (Revoked) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        string path = request.RequestUri!.AbsolutePath;
        bool google = path.Contains("/calendar/v3/");
        if (RateLimit && !path.EndsWith("token")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        if (request.Method != HttpMethod.Get && !path.EndsWith("token")) Writes++;
        if (Conflict && request.Method == HttpMethod.Patch)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
        if (request.Method == HttpMethod.Delete) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        string json = path.EndsWith("token") ? """{"access_token":"fake"}""" :
            path.EndsWith("calendarList") ? """{"items":[{"id":"test","summary":"Google"}]}""" :
            path.EndsWith("calendars") ? """{"value":[{"id":"test","name":"Graph"}]}""" :
            google ? """{"items":[{"id":"a","summary":"Test","start":{"dateTime":"2026-03-01T10:00:00+02:00"},"end":{"dateTime":"2026-03-01T10:30:00+02:00"}}]}""" :
            """{"value":[{"id":"a","subject":"Test","start":{"dateTime":"2026-03-01T08:00:00"},"end":{"dateTime":"2026-03-01T08:30:00"}}]}""";
        if (AllDay && path.EndsWith("/events") && request.Method == HttpMethod.Get)
            json = """{"items":[{"id":"day","summary":"Day","start":{"date":"2026-03-08","timeZone":"America/New_York"},"end":{"date":"2026-03-09","timeZone":"America/New_York"}}]}""";
        if (path.EndsWith("/events/a") && request.Method == HttpMethod.Get)
            json = """{"id":"a","summary":"Remote","etag":"v2","start":{"dateTime":"2026-03-01T10:00:00+02:00"},"end":{"dateTime":"2026-03-01T10:30:00+02:00"}}""";
        if (request.Method == HttpMethod.Patch || request.Method == HttpMethod.Post && !path.EndsWith("token"))
            json = System.Text.Json.Nodes.JsonNode.Parse(json)![google ? "items" : "value"]![0]!.ToString();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }
    public static async Task Test(Database store, Action<bool, string> check)
    {
        var fake = new CalendarDouble();
        using var http = new HttpClient(fake);
        var sync = new CalendarSync(store, http);
        var secret = ProtectedData.Protect(Encoding.UTF8.GetBytes("""{"Refresh":"fake","ClientSecret":"fake"}"""), null, DataProtectionScope.CurrentUser);
        await store.Write(db =>
        {
            foreach (var provider in new[] { "Google", "Microsoft" })
                db.Execute("insert into accounts values(@provider,@provider,'fake',@secret)", new { provider, secret });
        });
        await sync.Sync();
        await sync.Sync();
        var events = await sync.Events();
        check(events.Length == 2 && events[0].Start == events[1].Start && fake.Writes == 0, "calendar deduplication, UTC and read-only refresh");
        fake.Offline = true;
        try { await sync.Sync(); } catch (InvalidOperationException) { }
        check((await sync.Events()).Length == 2, "offline cache");
        var original = events.Single(x => x.Account == "Google") with { Version = "\"v1\"" };
        try { await sync.Save(original with { Title = "Edited" }, "Edit"); } catch (InvalidOperationException) { }
        check((await sync.Pending()).Single().Title == "Edited", "offline calendar edit queued");
        fake.Offline = false;
        fake.Conflict = true;
        try { await sync.Sync(); } catch (InvalidOperationException) { }
        check((await sync.Pending()).Length == 1, "calendar conflict preserved");
        var remote = await sync.RemoteVersion((await sync.Pending()).Single());
        check(remote?.Title == "Remote" && remote.Version == "v2" && (await sync.Pending()).Length == 1, "conflict comparison is read only");
        fake.Conflict = false;
        await sync.Sync();
        check((await sync.Pending()).Length == 0 && (await sync.Events()).Length == 2, "calendar replay");
        await sync.Save(original with { Id = Guid.NewGuid().ToString("N") }, "Create");
        await sync.Save(original, "Delete");
        check(fake.Writes == 4, "intentional remote calendar writes");
        var local = original with { Account = "local", Calendar = "study", Id = "task", Title = "Physics" };
        await sync.Save(local, "", 8, "Task");
        var linked = await sync.Link(8, "Task");
        check(linked != null && await sync.Find(linked) == local, "task calendar link");
        await sync.Save(local with { Title = "Updated task" }, "", 8, "Task");
        check((await sync.Find(linked!))?.Title == "Updated task", "linked task event update");
        await sync.Unlink(8, "Task");
        check(await sync.Link(8, "Task") == null && await sync.Find(linked!) != null, "unlink keeps event");
        await sync.Save(local, "Delete");
        fake.AllDay = true;
        await sync.Sync();
        var day = (await sync.Events()).Single(x => x.AllDay);
        check(day.Until - day.From == TimeSpan.FromHours(23), "all day event across daylight saving change");
        fake.Revoked = true;
        try { await sync.Sync(); } catch (InvalidOperationException) { }
        check((await store.Settings())["account_status:Google"].Contains("reconnect") && (await sync.Events()).Length == 2, "revoked access retains cached data");
        fake.Revoked = false;
        fake.RateLimit = true;
        try { await sync.Sync(); } catch (InvalidOperationException) { }
        int count = fake.Requests;
        try { await sync.Sync(); } catch (InvalidOperationException) { }
        check(fake.Requests == count, "provider backoff prevents immediate retry");
        foreach (var account in await sync.Accounts()) await sync.Disconnect(account);
        check((await sync.Accounts()).Length == 0 && fake.Writes == 4, "disconnect removes local credentials only");
    }
}
