using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Dapper;
using System.Text.Json;

namespace Pomodoro;

public sealed partial class Shell
{
    Task<Run[]> Runs(DateTime start, DateTime end) => vm.Store.Read(db => db.Query<Run>(
        "select * from runs where ended>=@start and ended<@end order by ended desc",
        new { start = start.ToString("s"), end = end.ToString("s") }).ToArray());

    async Task<int?> Recommendation()
    {
        var durations = await vm.Store.Read(db => db.Query<double>("""
            select focus/60000.0/intervals from runs where status='Completed' and intervals>0 and paused=0
            order by ended desc limit 20
            """).ToArray());
        return durations.Length == 0 ? null : Math.Clamp((int)Math.Round(durations.Average()), 10, 90);
    }

    public async Task<List<string[]>> Report(DateTime start, DateTime end, string filter = "")
    {
        var runs = (await Runs(start, end)).Where(r => filter == "" || (r.Subject + " " + r.Title + " " + r.Project)
            .Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        var previous = await Runs(start - (end - start), start);
        var activity = await vm.Store.Read(db => db.Query<Sample>(
            "select * from activity where stamp>=@start and stamp<@end", new { start = start.ToString("s"), end = end.ToString("s") }).ToArray());
        if (filter != "") activity = activity.Where(a => runs.Any(r => r.Id == a.Session)).ToArray();
        long studied = runs.Sum(r => r.Focus);
        var daysStudied = runs.Where(r => r.Focus > 0).Select(r => r.Ended[..10]).ToHashSet();
        int streak = 0;
        var lastDay = end.AddDays(-1);
        if (!daysStudied.Contains(lastDay.ToString("yyyy-MM-dd"))) lastDay = lastDay.AddDays(-1);
        for (var day = lastDay; day >= start && daysStudied.Contains(day.ToString("yyyy-MM-dd")); day = day.AddDays(-1)) streak++;
        var weekStart = end.AddDays(-7);
        var currentWeek = await Runs(weekStart, end);
        long sevenDays = currentWeek.Where(r => filter == "" || (r.Subject + " " + r.Title + " " + r.Project)
            .Contains(filter, StringComparison.CurrentCultureIgnoreCase)).Sum(r => r.Focus);
        var goal = vm.Num("day_goal", 120);
        var days = (end - start).Days;
        var active = activity.Sum(a => a.Seconds);
        var productive = activity.Where(a => a.Category == "Productive").Sum(a => a.Seconds);
        var score = active > 0 ? $"{productive * 100d / active:0.#}%" : "No active samples";
        string M(long duration) => $"{duration / 60000d:0.##}";
        var rows = new List<string[]>(new string[][] {
            ["Metric","Value"],["Period",$"{start:yyyy-MM-dd} – {end.AddDays(-1):yyyy-MM-dd}"],
            ["Focus minutes",M(studied)],["Planned minutes",M(runs.Where(r=>r.Status!="Break").Sum(r=>r.Target))],
            ["Completed",runs.Count(r=>r.Status=="Completed").ToString()],
            ["Incomplete",runs.Count(r=>r.Status=="Incomplete").ToString()],
            ["Interrupted (legacy)",runs.Count(r=>r.Status=="Interrupted").ToString()],
            ["Pause minutes",M(runs.Sum(r=>r.Paused))],["Break minutes",M(runs.Sum(r=>r.Breaks))],
            ["Previous period minutes",M(previous.Where(r=>filter=="" || (r.Subject+" "+r.Title+" "+r.Project)
                .Contains(filter,StringComparison.CurrentCultureIgnoreCase)).Sum(r=>r.Focus))],
            ["Study streak",streak+" days"],["Days studied",daysStudied.Count.ToString()],
            ["Daily goal",goal+" min"],["Weekly goal",vm.Num("week_goal",600)+" min"],
            ["Last 7 days",M(sevenDays)+" min"],
            ["Weekly goal remaining",M(Math.Max(0,vm.Num("week_goal",600)*60000L-sevenDays))+" min"],
            ["Target progress",$"{studied/60000d*100/(days==7?vm.Num("week_goal",600):goal*days):0.#}%"],
            ["Active seconds",active.ToString()],["Idle seconds",activity.Sum(a=>a.Idle).ToString()],
            ["Productivity",score],["Score formula","Productive seconds divided by active seconds"],
            ["Suggested focus",(await Recommendation() ?? vm.Plan.Focus)+" min"],
            ["Recommendation","Mean interval of up to 20 recent uninterrupted completed plans, capped at 10–90 min"]
        });
        foreach (var (label, key) in new (string, Func<Run, string>)[]{("Task",r=>r.Title),("Subject",r=>r.Subject),
            ("Project",r=>r.Project),("Hour",r=>r.Started.Length>=13?r.Started[11..13]+":00":""),("Day",r=>r.Ended[..10])})
            foreach (var group in runs.Where(r => r.Focus > 0 && key(r) != "").GroupBy(key).OrderByDescending(g => g.Sum(r => r.Focus)))
                rows.Add([label + " · " + group.Key, M(group.Sum(r => r.Focus)) + " min"]);
        foreach (var group in activity.GroupBy(a => a.App + " · " + a.Category).OrderByDescending(g => g.Sum(a => a.Seconds)))
            rows.Add([group.Key, group.Sum(a => a.Seconds + a.Idle) + " s"]);
        foreach (var group in activity.Where(a => a.Category == "Distracting").GroupBy(a => a.Stamp[11..13]).OrderByDescending(g => g.Sum(a => a.Seconds)))
            rows.Add(["Distractions · " + group.Key + ":00", group.Sum(a => a.Seconds) + " s"]);
        foreach (var group in runs.SelectMany(r => JsonSerializer.Deserialize<Interruption[]>(r.Interruptions)!).GroupBy(i => i.Reason))
            rows.Add([group.Key, group.Count() + " interruptions · " + M(group.Sum(i => i.Duration)) + " min"]);
        return rows;
    }
    async Task ExportReport(DateTime start, DateTime end, string format, string filter = "") =>
        vm.Message(await Export.Write(vm.Get("folder"), "report", format, await Report(start, end, filter)));

    async Task<Control> AnalyticsPage()
    {
        var period = Choice(["Day", "Week", "Month", "Year"], "Week");
        var format = Choice(["CSV", "JSON", "Excel", "PDF"], "PDF");
        var input = Input("Task, project or subject");
        var date = new CalendarDatePicker { SelectedDate = DateTime.Today };
        var body = new ContentControl();
        (DateTime, DateTime) Range()
        {
            var end = (date.SelectedDate ?? DateTime.Today).AddDays(1);
            return (period.SelectedIndex switch { 0 => end.AddDays(-1), 1 => end.AddDays(-7), 2 => end.AddMonths(-1), _ => end.AddYears(-1) }, end);
        }
        async Task Render()
        {
            var (start, end) = Range();
            var data = await Report(start, end, input.Text ?? "");
            var heat = new WrapPanel();
            var days = data.Where(x => x[0].StartsWith("Day · ")).ToDictionary(x => x[0][6..], x => x[1]);
            for (var day = start; day < end; day = day.AddDays(1))
            {
                var value = days.GetValueOrDefault(day.ToString("yyyy-MM-dd"), "0 min");
                var tile = new Border
                {
                    Width = 19,
                    Height = 19,
                    Margin = new(2),
                    CornerRadius = new(4),
                    Background = accent,
                    Opacity = Math.Clamp(double.Parse(value.Split(' ')[0]) / vm.Num("day_goal", 120), 0.08, 1)
                };
                ToolTip.SetTip(tile, $"{day:d}   {value}");
                heat.Children.Add(tile);
            }
            var list = new ListBox { Height = 480, ItemsSource = data.Skip(1).Select(x => x[0] + "     " + x[1]).ToArray() };
            var chart = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            for (var day = end.AddDays(-Math.Min(14, (end - start).Days)); day < end; day = day.AddDays(1))
            {
                string value = days.GetValueOrDefault(day.ToString("yyyy-MM-dd"), "0 min");
                var bar = new Border
                {
                    Width = 22,
                    Height = Math.Clamp(double.Parse(value.Split(' ')[0]) * 90 / vm.Num("day_goal", 120), 2, 120),
                    Background = accent,
                    CornerRadius = new(4),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom
                };
                ToolTip.SetTip(bar, $"{day:d}   {value}");
                chart.Children.Add(bar);
            }
            body.Content = Stack(Card("Recent focus", chart), Card("Study heatmap", heat), Card("Report", list));
        }
        await Render();
        return Scroll(Stack(Wrap(period, date, input, Async("Apply", Render, true), format, Async("Export", async () =>
        {
            var (start, end) = Range();
            await ExportReport(start, end, Value(format), input.Text ?? "");
        })), body));
    }

    async Task<Control> HistoryPage()
    {
        var search = Input("Search sessions");
        var filter = Choice(["All", "Completed", "Incomplete", "Interrupted", "Break"], "All");
        var list = new ListBox();
        async Task Load()
        {
            string text = search.Text ?? "", status = Value(filter);
            var rows = await vm.Store.Read(db => db.Query<Run>("""
                select * from runs where instr(lower(title),lower(@text))>0 and (@status='All' or status=@status)
                order by ended desc
                """, new { text, status }).ToArray());
            list.ItemsSource = rows.Select(r => $"{r.Ended}    {r.Title}    {r.Status}    {r.Focus / 60000d:0.#} min    Paused {r.Paused / 60000d:0.#} min").ToArray();
        }
        await Load();
        var tools = Wrap(search, filter, Async("Search", Load));
        DockPanel.SetDock(tools, Dock.Top);
        return new DockPanel { Children = { tools, list } };
    }
}
