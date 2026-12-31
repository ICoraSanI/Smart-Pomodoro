using Pomodoro;
using Dapper;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "Pomodoro checks " + Guid.NewGuid());
Directory.CreateDirectory(root);
void Check(bool valid, string name)
{
    if (!valid) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
if (args is ["--desktop"]) { Environment.ExitCode = NativeDesktop.Run(root, Check); return; }
await Regression.Timer(root, Check);
Regression.Audio(root, Check);
if (args is ["--audio", var mp3]) await Regression.NativeAudio(mp3, Check);
await Regression.Updates(root, Check);
var legacy = Path.Combine(root, "pomodoro_tracker.db");
SQLitePCL.Batteries_V2.Init();
using (var db = new SqliteConnection("Data Source=" + legacy))
{
    db.Open();
    using var schema = new StreamReader(typeof(Database).Assembly.GetManifestResourceStream("legacy.sql")!);
    db.Execute(schema.ReadToEnd());
    db.Execute("""
        pragma user_version=1;
        insert into settings values('theme','dark'),('focus_minutes','45'),('telegram_token','test-secret');
        insert into tasks values(8,'Physics',3,2,0,'2026-03-01',2);
        insert into sessions values(1,'Focus','Physics','2026-03-01T10:00:00','2026-03-01T10:25:00',25,1,0,0);
        insert into statistics values('2026-03-01',1,25,0,1,1,1);
        update achievements set unlocked=1 where name='First Pomodoro';
        """);
}
var store = new Database(root, legacy);
Check((await store.Settings())["theme"] == "dark" && (await Work.Load(store)).Single().Id == 8, "migration preferences and tasks");
Check(await store.Read(db => db.ExecuteScalar<int>("select sum(focus) from runs") == 1500000 &&
    db.ExecuteScalar<int>("select sum(unlocked) from achievements") == 1 &&
    db.ExecuteScalar<int>("select sum(total_focus_minutes) from statistics") == 25 &&
    db.ExecuteScalar<string>("select value from settings where key='telegram_token'") != "test-secret"),
    "history, achievements, statistics, protected credentials");
Check(Directory.GetFiles(root, "before-v2-*").Length == 1 && File.Exists(legacy), "backup and source");
var plan = new Plan(120, 25, 5, 15, 4, Mode.Manual);
Check((plan with { Mode = Mode.Smart }).Recommend().Focus == 25 &&
    (plan with { Mode = Mode.Adaptive }).Recommend(40).Focus == 40, "smart and adaptive plans");
var fresh = Focus.Create(plan);
fresh.Advance(60000);
Check(fresh.Status == "Ready" && fresh.Studied == 0, "fresh timer does not auto-start");
var waiting = Focus.Create(plan);
waiting.Toggle();
waiting.Advance(1500000, _ => false);
Check(waiting.Status == "Waiting" && waiting.Current.Kind == "Short break" && waiting.Left == 300000, "manual short break transition");
waiting.Advance(300000);
Check(waiting.Left == 300000, "waiting does not count down");
waiting.Toggle();
waiting.Advance(300000, _ => false);
Check(waiting.Status == "Waiting" && waiting.Current.Kind == "Focus", "manual focus transition");
var edited = Focus.Create(plan);
edited.Toggle();
edited.Advance(2700000);
edited.Toggle();
var originalId = edited.Id;
edited.Replan(plan with { Target = 60 });
Check(edited.Studied == 2400000 && edited.Target == 3600000 && edited.Status == "Paused" && edited.Id == originalId, "reduce target preserves partial study and pause");
edited.Replan(plan);
Check(edited.Target == 7200000 && edited.Studied == 2400000, "increase target preserves progress");
edited.Replan(plan with { Target = 40 }, true);
Check(edited.Status == "Completed" && edited.Target == edited.Studied && edited.Studied == 2400000, "finish reduced target with actual credit");
using (var key = System.Security.Cryptography.RSA.Create(2048))
using (var client = new HttpClient())
{
    var verifier = new ReleaseUpdates(client, key.ExportSubjectPublicKeyInfoPem());
    var manifest = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new ReleaseManifest("2.1.1", "SmartPomodoro-2.1.1-Setup.exe", new string('A', 64), 100, "Test"));
    var signature = key.SignData(manifest, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
    Check(ReleaseUpdates.Newer(verifier.Verify(manifest, signature)), "authenticated update metadata");
    manifest[0] ^= 1;
    bool rejected = false;
    try { verifier.Verify(manifest, signature); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, "tampered update metadata rejected");
}
var timer = Focus.Create(plan);
Check(timer.Count == 5 && timer.Steps.Last().Duration == 1200000 && timer.Remaining == 9000000, "120 minute target and final interval");
timer.Toggle();
timer.Advance(420000);
timer.Toggle();
timer.Advance(300000);
timer.Toggle();
Check(timer.Left == 1080000 && timer.Studied == 420000 && timer.Paused == 300000, "pause and resume at 18 minutes");
timer.Extend();
Check(timer.Left == 1380000 && timer.Target == 7500000 && timer.Remaining == 8880000, "extension");
await timer.Checkpoint(store);
var recovered = Focus.Recover(await store.Settings())!;
Check(recovered.Status == "Paused" && recovered.Left == timer.Left, "recovery");
timer.Advance(timer.Remaining);
Check(timer.Status == "Completed" && timer.Studied == timer.Target && timer.Rested == 1800000, "exact finish");
await timer.Checkpoint(store);
await timer.Checkpoint(store);
Check(await store.Read(db => db.ExecuteScalar<int>("select count(*) from runs")) == 2, "idempotent finish");
var attributed = Focus.Create(plan, new Work { Id = 8, Title = "Physics", Project = "Lab" });
attributed.Toggle();
attributed.Advance(300000);
attributed.Stop();
await attributed.Checkpoint(store);
Check((await Work.Load(store)).Single().Actual == 55, "partial task credit");
var backup = await store.Backup(root);
await store.Save("theme", "light");
await store.Restore(backup);
Check((await store.Settings())["theme"] == "dark", "restore");
await CalendarDouble.Test(store, Check);
await new Work { Title = "Exam", Kind = "Exam", Status = "Done", Due = "2026-04-02", Recurrence = "Weekly" }.Save(store);
Check((await Work.Load(store)).Any(x => x.Due == "2026-04-09" && x.Status == "To do"), "recurring task");
var settings = await store.Settings();
var auto = new Studio(store, settings);
await auto.Control("Toggle");
await auto.Tick(301000);
Check(auto.Timer.Status == "Paused", "idle pause");
auto.Settings["auto_resume"] = "1";
await auto.Tick(0);
Check(auto.Timer.Running, "automatic resume");
await auto.Control("Stop");
var privacy = new Studio(store, settings);
Check(Activity.Capture(privacy, 3, 0, "Editor") == null, "activity disabled");
privacy.Settings["activity_enabled"] = "1";
privacy.Settings["all_day"] = "1";
privacy.Settings["excluded"] = "Editor";
Check(Activity.Capture(privacy, 3, 0, "editor", () => throw new Exception()) == null, "activity exclusions");
var sample = Activity.Capture(privacy, 3, 0, "Reader", () => throw new Exception())!;
Check(sample.Title == "" && sample.Seconds == 3, "title consent");
Check(Activity.Capture(privacy, 3, 65000, "Reader")!.Idle == 3, "idle time");
await Activity.Save(store, [sample]);
foreach (var format in new[] { "CSV", "TXT", "Excel", "PDF", "JSON" })
{
    var exported = await Export.Write(root, "test", format, [["App", "Seconds"], ["Reader", "3"]]);
    var bytes = File.ReadAllBytes(exported);
    Check(format switch
    {
        "Excel" => System.IO.Compression.ZipFile.OpenRead(exported).Entries.Any(e => e.Name == "sheet.xml"),
        "PDF" => System.Text.Encoding.ASCII.GetString(bytes).StartsWith("%PDF"),
        _ => File.ReadAllText(exported).Contains("Reader") && File.ReadAllText(exported).Contains("3")
    }, format + " export");
}
var folder = Path.Combine(root, "scheduled");
await store.Backup(folder, 1);
var latest = await store.Backup(folder, 1);
Check(Directory.GetFiles(folder).Length == 1, "backup retention");
var bad = Path.Combine(root, "bad.pombackup");
File.WriteAllText(bad, "invalid");
try { await store.Restore(bad); throw new Exception("Corrupt backup accepted"); }
catch (InvalidDataException) { }
Check(await store.Read(db => db.ExecuteScalar<int>("select sum(seconds) from activity")) == 3, "corrupt backup rejected");
await store.Restore(latest);
Check(await store.Read(db => db.ExecuteScalar<int>("select sum(seconds) from activity")) == 3, "scheduled restore");
settings = await store.Settings();
AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
var vm = new Studio(store, settings);
var shell = new Shell();
shell.Show();
Wait(shell.Load(vm));
for (int i = 0; i < 30; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
Check(shell.Content is Avalonia.Controls.Grid && vm.Status == "", "dashboard " + vm.Status);
Directory.CreateDirectory("target");
using (var screenshot = shell.CaptureRenderedFrame()!)
    screenshot.Save("target/dashboard.png");
var report = shell.Report(DateTime.Today.AddDays(-3650), DateTime.Today.AddDays(1));
Wait(report);
Check(report.Result.Any(r => r[0] == "Focus minutes" && r[1] == "155") &&
    report.Result.Any(r => r[0] == "Active seconds" && r[1] == "3"), "analytics from ledger");
var floating = shell.Mini();
void Wait(Task task)
{
    while (!task.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    task.GetAwaiter().GetResult();
}
Wait(vm.Control("Toggle"));
Dispatcher.UIThread.RunJobs();
Check(floating.DataContext == vm && shell.DataContext == vm && vm.Timer.Running, "shared timer");
floating.Close();
Check(vm.Timer.Running, "closing mini preserves timer");
Wait(vm.Control("Stop"));
Check(vm.Timer.Status == "Incomplete", "incomplete session");
shell.Navigate(1);
Dispatcher.UIThread.RunJobs();
var fields = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(shell).OfType<Avalonia.Controls.TextBox>().ToArray();
var target = fields.First(x => x.Watermark == "Minutes");
target.Text = "60";
Dispatcher.UIThread.RunJobs();
var apply = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(shell).OfType<Avalonia.Controls.Button>().Single(x => x.Content as string == "Apply plan");
apply.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
for (int i = 0; i < 80 && vm.Timer.Target != 3600000; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
Check(vm.Timer.Target == 3600000 && !vm.Active && vm.Get("target") == "60", "typed target applied without focus loss");
Wait(vm.Control("Toggle"));
var mini = shell.Mini();
Wait(vm.ApplyPlan(plan, null, null));
Check(vm.Timer.Running && vm.Timer.Target == 7200000 && mini.DataContext == vm, "running edit shared with mini timer");
mini.Close();
Wait(vm.Control("Stop"));
foreach (var width in new[] { 720, 1024, 1440 })
{
    shell.Width = width;
    shell.Height = width == 720 ? 520 : 820;
    foreach (var page in Enumerable.Range(0, 8))
    {
        vm.Message("");
        shell.Navigate(page);
        for (int i = 0; i < 15; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        using var rendered = shell.CaptureRenderedFrame();
        Check(vm.Status == "" && rendered != null, $"page {page} at {width} {vm.Status}");
    }
}
vm.Settings["theme"] = "light";
var light = new Shell();
light.Show();
Wait(light.Load(vm));
foreach (var page in Enumerable.Range(0, 8))
{
    light.Navigate(page);
    for (int i = 0; i < 15; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    using var rendered = light.CaptureRenderedFrame();
    Check(vm.Status == "" && rendered != null, $"light theme page {page}");
}
Console.WriteLine(root);
