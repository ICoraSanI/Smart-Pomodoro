using Dapper;
using NAudio.Wave;
using Pomodoro;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

sealed class Regression
{
    sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    public static async Task Timer(string root, Action<bool, string> check)
    {
        var store = new Database(Path.Combine(root, "timer"));
        var clock = new Clock();
        var vm = new Studio(store, await store.Settings(), clock);
        var plan = new Plan(120, 25, 5, 15, 4, Mode.Manual);
        var work = new Work { Id = 17, Title = "Original task", Subject = "Math" };
        await vm.ApplyPlan(plan, work, null);
        await vm.Tick();
        check(!vm.Active && vm.Button == "Start" && vm.Timer.Left == 1500000, "saved plan stays ready");
        await vm.Control("Toggle");
        clock.Ticks += 4200000000;
        await vm.Tick();
        clock.Ticks += 3000000000;
        await vm.Tick();
        check(vm.Paused && vm.Timer.Left == 1500000, "sleep gap pauses before charging focus");
        await vm.Control("Toggle");
        for (int i = 0; i < 420; i++)
        {
            clock.Ticks += 10000000;
            await vm.Tick();
        }
        await vm.Control("Toggle");
        clock.Ticks += 3000000000;
        await vm.Tick();
        check(vm.Paused && vm.Timer.Left == 1080000 && vm.Timer.Studied == 420000, "manual pause preserves 18 minutes");
        await vm.ApplyPlan(plan with { Target = 60 }, new Work { Id = 22 }, null);
        check(vm.Paused && vm.Timer.Item == work && vm.Timer.Left == 1080000, "active edit preserves original attribution");
        var restored = new Studio(new Database(store.Folder), await store.Settings(), clock);
        check(restored.Paused && restored.Timer.Id == vm.Timer.Id && restored.Timer.Target == 3600000, "reopen edited checkpoint");
        await vm.Control("Toggle");
        await vm.Control("Lock");
        check(vm.Paused && vm.Timer.Interruptions.Last().Reason == "Lock", "lock pauses active timer");
        await vm.Control("Reset");
        check(!vm.Active && Focus.Recover(await store.Settings()) == null, "reset removes checkpoint");
        await vm.SetCloseChoice("Tray");
        await vm.SetCloseChoice("Exit");
        check(!vm.Flag("close_to_tray") && vm.Flag("close_exit"), "exclusive close preference");
        await vm.SetCloseChoice("Ask");
        check(!vm.Flag("close_to_tray") && !vm.Flag("close_exit"), "clear remembered close preference");

        var sounds = new List<string>();
        var messages = new List<string>();
        vm.Sound += sounds.Add;
        vm.Notify += (text, _) => messages.Add(text);
        vm.Settings["auto_short"] = "0";
        vm.Settings["auto_focus"] = "0";
        vm.Settings["auto_long"] = "0";
        vm.Settings["interval_notifications"] = "0";
        await vm.ApplyPlan(plan with { Target = 3, Focus = 1, Short = 1, Long = 1, Every = 2 }, work, null);
        await vm.Control("Toggle");
        async Task Minute()
        {
            for (int i = 0; i < 4; i++)
            {
                clock.Ticks += 150000000;
                await vm.Tick();
            }
        }
        await Minute();
        check(vm.Timer.Status == "Waiting" && vm.Button == "Start short break" && messages.Count == 0 &&
            sounds.SequenceEqual(["focus_end"]), "manual short break and independent sound");
        await vm.Control("Toggle");
        await Minute();
        check(vm.Button == "Start next focus session" && sounds.SequenceEqual(["focus_end", "short_start", "short_end"]), "next focus waits once");
        await vm.Control("Toggle");
        await Minute();
        check(vm.Button == "Start long break" && vm.Timer.Rested == 60000, "long break waits independently");
        var waiting = new Studio(store, await store.Settings(), clock);
        check(waiting.Paused && waiting.Timer.Left == 60000 && waiting.Timer.Current.Kind == "Long break", "waiting checkpoint restores paused");
        await vm.Control("Toggle");
        await vm.ApplyPlan(plan with { Target = 4, Focus = 1, Long = 2 }, work, null);
        check(vm.Timer.Running && vm.Timer.Left == 120000 && vm.Timer.Studied == 120000, "running break edit");
        await vm.Control("Stop");
        var shortened = Focus.Create(plan);
        shortened.Toggle();
        shortened.Advance(1200000);
        shortened.Toggle();
        shortened.Replan(plan with { Focus = 10 });
        check(shortened.Status == "Paused" && shortened.Current.Kind == "Short break" && shortened.Studied == 1200000, "shortened elapsed interval advances without restart");
        var finished = Focus.Create(plan);
        finished.Toggle();
        finished.Advance(4800000);
        try { finished.Replan(plan with { Target = 60 }); throw new Exception("Unconfirmed finish"); }
        catch (InvalidOperationException) { }
        finished.Replan(plan with { Target = 60 }, true);
        check(finished.Studied == 4200000 && finished.Status == "Completed", "70 minutes retained after confirmed reduction");

        await vm.Control("Toggle");
        clock.Ticks += 40000000;
        await vm.Control("Toggle");
        await store.Write(db => db.Execute("create trigger fail_save before insert on preferences begin select raise(abort,'simulated write failure'); end"));
        var previous = vm.Timer.Target;
        try { await vm.ApplyPlan(plan, work, null); throw new Exception("Write unexpectedly succeeded"); }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
        check(vm.Timer.Target == previous && vm.Timer.Studied == 4000 && vm.Paused, "failed plan save preserves active progress");
        await store.Write(db => db.Execute("drop trigger fail_save"));
        await vm.Control("ExitPause");
        check(Focus.Recover(await store.Settings())!.Studied == 4000, "exit retry persists checkpoint");
    }

    public static void Audio(string root, Action<bool, string> check)
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "audio"), "*.wav");
        check(files.Length == 17, "all built-in sound assets included");
        foreach (var path in files)
        {
            using var reader = AudioChannel.Open(path);
            var samples = new LoopingAudio(reader, true);
            var buffer = new float[4096];
            reader.Position = reader.Length - 2;
            check(samples.Read(buffer, 0, buffer.Length) == buffer.Length && buffer.Any(x => x != 0), "loop " + Path.GetFileName(path));
            samples.Volume = 0;
            samples.Read(buffer, 0, buffer.Length);
            check(buffer.All(x => x == 0), "mute " + Path.GetFileName(path));
        }
        var invalid = Path.Combine(root, "invalid.wav");
        File.WriteAllText(invalid, "invalid");
        bool rejected = false;
        try { using var reader = AudioChannel.Open(invalid); }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or EndOfStreamException) { rejected = true; }
        check(rejected, "invalid audio rejected");
        try { using var reader = AudioChannel.Open(Path.Combine(root, "missing.mp3")); throw new Exception("Missing MP3 accepted"); }
        catch (InvalidDataException) { }
        check(true, "missing audio rejected");
    }

    public static async Task NativeAudio(string path, Action<bool, string> check)
    {
        using (var mp3 = AudioChannel.Open(path))
            check(mp3.ToSampleProvider().Read(new float[2048], 0, 2048) > 0, "MP3 decoded by Windows ACM");
        var ambient = new AudioChannel();
        var alert = new AudioChannel();
        var errors = new List<string>();
        ambient.Error += errors.Add;
        alert.Error += errors.Add;
        var wave = Path.Combine(AppContext.BaseDirectory, "audio", "Rain.wav");
        try
        {
            await ambient.Run(() => ambient.Play(wave, 0, true));
            await alert.Run(() => alert.Play(path, 0, false));
            check(ambient.Playing && alert.Playing, "simultaneous native WAV and MP3 output " + string.Join(", ", errors));
            await ambient.Run(ambient.Pause);
            check(ambient.Paused, "native ambient pause");
            await ambient.Run(ambient.Resume);
            check(ambient.Playing, "native ambient resume");
        }
        finally
        {
            await alert.Shutdown();
            await ambient.Shutdown();
        }
        check(!ambient.Playing && !alert.Playing && errors.Count == 0, "native audio shutdown");
    }

    sealed class DownloadHandler : HttpMessageHandler
    {
        public byte[] Bytes = [1, 2, 3];
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) });
        }
    }

    public static async Task Updates(string root, Action<bool, string> check)
    {
        var handler = new DownloadHandler();
        using var http = new HttpClient(handler);
        using var rsa = RSA.Create(2048);
        var updates = new ReleaseUpdates(http, rsa.ExportSubjectPublicKeyInfoPem());
        var release = new ReleaseManifest("2.1.1", "SmartPomodoro-2.1.1-Setup.exe", Convert.ToHexString(SHA256.HashData(handler.Bytes)), 3, "Tests");
        var folder = Path.Combine(root, "updates");
        check(!ReleaseUpdates.Newer(release with { Version = "2.1.0" }), "no update for installed version");
        var payload = JsonSerializer.SerializeToUtf8Bytes(release with { File = "../unsafe.exe" });
        var signature = rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        try { updates.Verify(payload, signature); throw new Exception("Unsafe path accepted"); }
        catch (InvalidDataException) { }
        check(true, "signed invalid metadata rejected");
        var path = await updates.Download(release, folder, null, default);
        await updates.Download(release, folder, null, default);
        check(handler.Count == 1 && File.ReadAllBytes(path).SequenceEqual(handler.Bytes), "verified cached download");
        File.WriteAllBytes(path, [2, 3, 4]);
        handler.Bytes = [4, 5, 6];
        try { await updates.Download(release, folder, null, default); throw new Exception("Corrupt installer accepted"); }
        catch (InvalidDataException) { }
        check(!Directory.EnumerateFiles(folder, "*.part").Any(), "bad checksum and partial download cleanup");
        try { ReleaseUpdates.ValidateInstaller(release, path, new string('A', 64)); throw new Exception("Tampered installer accepted"); }
        catch (InvalidDataException) { }
        check(true, "installer checked again before launch");
        File.WriteAllBytes(path, [1, 2, 3]);
        try { ReleaseUpdates.ValidateInstaller(release, path, new string('A', 64)); throw new Exception("Unsigned installer accepted"); }
        catch (InvalidDataException) { }
        check(true, "unsigned installer blocked by Windows");
    }
}
