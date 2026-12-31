using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Dapper;
using Avalonia.Controls;

namespace Pomodoro;

public record Sample(string Stamp, string Session, string Task, string Project, string App, string Category, string Title, long Seconds, long Idle);

public static class Activity
{
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out int process);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint hwnd, StringBuilder title, int size);
    public static Sample? Capture(Studio vm, int seconds, long idle, string? application = null, Func<string>? title = null)
    {
        if (!vm.Flag("activity_enabled") || vm.Flag("tracking_pause") || seconds <= 0) return null;
        var timer = vm.Timer;
        if (!vm.Flag("all_day") && !timer.Running) return null;
        bool inactive = idle >= 60000;
        if (inactive) application = "Idle";
        if (application == null)
        {
            var handle = GetForegroundWindow();
            if (handle == 0) return null;
            GetWindowThreadProcessId(handle, out int id);
            try
            {
                using var process = Process.GetProcessById(id);
                application = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return null; }
            title = () =>
            {
                var buffer = new StringBuilder(256);
                GetWindowText(handle, buffer, 256);
                return buffer.ToString();
            };
        }
        if (vm.Get("excluded").Split(',', StringSplitOptions.TrimEntries).Contains(application, StringComparer.OrdinalIgnoreCase)) return null;
        var category = inactive ? "Idle" : vm.Get("category_" + application.ToLowerInvariant(), "Neutral");
        return new(DateTime.Now.ToString("s"), timer.Active ? timer.Id : "", timer.Active ? timer.Item.Title : "",
            timer.Active ? timer.Item.Project : "", application, category,
            !inactive && vm.Flag("titles") ? title?.Invoke() ?? "" : "", inactive ? 0 : seconds, inactive ? seconds : 0);
    }
    public static Task Save(Database db, IEnumerable<Sample> samples) => db.Write(c => c.Execute("""
        insert into activity values(@Stamp,@Session,@Task,@Project,@App,@Category,@Title,@Seconds,@Idle)
        """, samples));
}

public sealed partial class Shell
{
    readonly List<Sample> samples = [];
    long lastActivity = Stopwatch.GetTimestamp();
    DateTime lastWarning, lastSync, lastMaintenance;
    Task? maintenanceTask;
    readonly HashSet<string> reminders = [];
    async Task BackgroundWork()
    {
        PeriodicUpdateCheck();
        var now = DateTime.Now;
        var elapsed = Stopwatch.GetElapsedTime(lastActivity);
        if (elapsed.TotalSeconds >= (vm.Timer.Running ? 3 : 12))
        {
            lastActivity = Stopwatch.GetTimestamp();
            var sample = elapsed.TotalSeconds > 20 || !vm.Flag("activity_enabled") ? null : Activity.Capture(vm, (int)Math.Round(elapsed.TotalSeconds), Idle());
            if (sample != null)
            {
                samples.Add(sample);
                if (sample.Category == "Distracting" && vm.Timer.Running && vm.Timer.Studying && vm.Flag("warn") &&
                    (now - lastWarning).TotalMinutes >= vm.Num("warn_minutes", 10))
                {
                    Notify("Distraction detected  ·  " + sample.App);
                    lastWarning = now;
                }
            }
            if (samples.Count >= 5 || samples.Count > 0 && sample == null) await Flush();
        }
        if ((maintenanceTask == null || maintenanceTask.IsCompleted) && (now - lastMaintenance).TotalSeconds >= (vm.Flag("efficiency") ? 120 : 60))
        {
            lastMaintenance = now;
            maintenanceTask = Maintenance(now);
        }
    }

    async Task Flush()
    {
        if (samples.Count == 0) return;
        var batch = samples.ToArray();
        samples.Clear();
        try { await Activity.Save(vm.Store, batch); }
        catch { samples.InsertRange(0, batch); throw; }
    }

    async Task Maintenance(DateTime now)
    {
        try
        {
            foreach (var e in await calendar.Events())
                if (e.From > now && e.From <= now.AddMinutes(vm.Num("reminder", 10, 0, 120)) &&
                    reminders.Add(e.Account + e.Calendar + e.Id + e.Start)) Notify("Upcoming  ·  " + e.Title + " at " + e.From.ToString("t"));
            if (vm.ConnectedAccounts.Length > 0 && (now - lastSync).TotalMinutes >= (vm.Flag("efficiency") ? 30 : 15))
            {
                lastSync = now;
                _ = SyncCalendars();
            }
            var stamp = now.ToString("yyyy-MM-dd");
            if (vm.Flag("backup") && vm.Get("last_backup") != stamp)
            {
                await vm.Store.Backup(Path.Combine(vm.Store.Folder, "backups"), vm.Num("retention", 14, 1, 365));
                await vm.Set("last_backup", stamp);
            }
            if (vm.Get("folder") != "" && vm.Get("frequency") is "Daily" or "Weekly")
            {
                int days = vm.Get("frequency") == "Daily" ? 1 : 7;
                if (!DateTime.TryParse(vm.Get("last_export"), out var last) || (now.Date - last).TotalDays >= days)
                {
                    await ExportActivity(now.Date.AddDays(-days), now.Date);
                    await ExportReport(now.Date.AddDays(-days), now.Date, vm.Get("report_format", "PDF"));
                    await vm.Set("last_export", stamp);
                }
            }
        }
        catch (Exception ex) { Error(ex); }
    }

    async Task SyncCalendars()
    {
        try { await calendar.Sync(); }
        catch (Exception ex) { if (!exiting) Error(ex); }
        finally { if (!exiting) await RefreshAccountInfo(); }
    }

    async Task<Control> ActivityPage()
    {
        await Flush();
        var rows = await vm.Store.Read(db => db.Query<Sample>("select * from activity order by stamp desc limit 500").ToArray());
        var groups = rows.GroupBy(x => x.App).OrderByDescending(g => g.Sum(x => x.Seconds));
        var apps = Stack();
        foreach (var group in groups)
        {
            var cat = Choice(["Productive", "Neutral", "Distracting", "Idle"], vm.Get("category_" + group.Key.ToLowerInvariant(), group.First().Category));
            cat.IsEnabled = group.Key != "Idle";
            cat.SelectionChanged += async (_, _) =>
            {
                try { await vm.Set("category_" + group.Key.ToLowerInvariant(), Value(cat)); }
                catch (Exception ex) { Error(ex); }
            };
            apps.Children.Add(Wrap(Text(group.Key + "   " + Pomodoro.Focus.Clock(group.Sum(x => x.Seconds + x.Idle) * 1000L)), cat));
        }
        var timeline = new ListBox { ItemsSource = rows.Select(x => $"{x.Stamp}   {x.Task}   {x.App}   {x.Category}   {x.Seconds + x.Idle}s   {x.Title}").ToArray(), Height = 300 };
        var pause = Async(vm.Flag("tracking_pause") ? "Resume" : "Pause", async () =>
        {
            await vm.Set("tracking_pause", vm.Flag("tracking_pause") ? "0" : "1");
            Navigate(4);
        });
        return Scroll(Stack(Card("Monitoring", Live("Monitoring", 18, true), Row(pause, Button("Settings", () => Navigate(7)),
            Async("Export", () => ExportActivity(DateTime.Today.AddDays(-7), DateTime.Now))),
            Text("Local only. Activity uses foreground application names. Window titles require separate consent.")),
            Card("Recent activity", apps), Card("Timeline · last 500 samples", timeline)));
    }

    async Task ExportActivity(DateTime start, DateTime end)
    {
        var rows = await vm.Store.Read(db => db.Query<Sample>("select * from activity where stamp>=@start and stamp<@end",
            new { start = start.ToString("s"), end = end.ToString("s") }).ToArray());
        var runs = await Runs(start, end);
        var data = new List<string[]> { new string[] { "Timestamp", "Session", "Task", "Project", "Application", "Category", "Title", "Active seconds", "Idle seconds", "Interruption" } };
        data.AddRange(rows.Select(r => new[] { r.Stamp, r.Session, r.Task, r.Project, r.App, r.Category, r.Title, r.Seconds.ToString(), r.Idle.ToString(), "" }));
        foreach (var run in runs)
            foreach (var interruption in System.Text.Json.JsonSerializer.Deserialize<Interruption[]>(run.Interruptions)!)
                data.Add([interruption.Start.ToString("s"), run.Id, run.Title, run.Project, "", "", "", "0", "0", interruption.Reason + " " + interruption.Duration / 1000 + "s"]);
        vm.Message(await Export.Write(vm.Get("folder"), "activity", vm.Get("log_format", "CSV"), data));
    }
}
