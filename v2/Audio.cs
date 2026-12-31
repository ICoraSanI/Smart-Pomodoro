using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NAudio.Wave;

namespace Pomodoro;

public sealed class LoopingAudio(WaveStream reader, bool loop) : ISampleProvider
{
    readonly ISampleProvider samples = reader.ToSampleProvider();
    public float Volume { get; set; } = 1;
    public WaveFormat WaveFormat => samples.WaveFormat;
    public int Read(float[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = samples.Read(buffer, offset + total, count - total);
            total += read;
            if (read > 0) continue;
            if (!loop || reader.Position == 0) break;
            reader.Position = 0;
        }
        for (int i = offset; i < offset + total; i++) buffer[i] *= Volume;
        return total;
    }
}

public sealed class AudioChannel
{
    readonly SemaphoreSlim gate = new(1);
    WaveOutEvent? output;
    WaveStream? reader;
    LoopingAudio? audio;
    bool closed;
    public bool Playing => output?.PlaybackState == PlaybackState.Playing;
    public bool Paused => output?.PlaybackState == PlaybackState.Paused;
    public event Action<string>? Error;

    public async Task Run(Action action)
    {
        await gate.WaitAsync();
        try { if (!closed) await Task.Run(action); }
        catch (Exception ex) { Error?.Invoke(ex.Message); }
        finally { gate.Release(); }
    }

    public static WaveStream Open(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".wav" or ".mp3") || !File.Exists(path))
            throw new InvalidDataException("Choose an existing MP3 or WAV file.");
        WaveStream file = Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            ? new Mp3FileReaderBase(path, format => new AcmMp3FrameDecompressor(format))
            : new WaveFileReader(path);
        if (file.Length > 0) return file;
        file.Dispose();
        throw new InvalidDataException("Audio file is empty.");
    }

    public void Play(string path, int volume, bool loop)
    {
        Stop();
        try
        {
            reader = Open(path);
            audio = new LoopingAudio(reader, loop);
            Volume(volume);
            var device = new WaveOutEvent { DesiredLatency = 150 };
            output = device;
            device.PlaybackStopped += (_, e) =>
            {
                if (e.Exception != null) Error?.Invoke(e.Exception.Message);
                _ = Run(() => { if (output == device) Stop(); });
            };
            device.Init(audio);
            device.Play();
        }
        catch { Stop(); throw; }
    }

    public void Volume(int value)
    {
        if (audio != null) audio.Volume = Math.Clamp(value, 0, 100) / 100f;
    }
    public void Pause() => output?.Pause();
    public void Resume() => output?.Play();
    public void Stop()
    {
        var device = output;
        output = null;
        device?.Dispose();
        reader?.Dispose();
        reader = null;
        audio = null;
    }
    public Task Shutdown() => Run(() => { closed = true; Stop(); });
}

public sealed partial class Shell
{
    readonly AudioChannel alertAudio = new();
    readonly AudioChannel backgroundAudio = new();
    static readonly string[] effects = ["Bell", "Classic bell", "Digital", "Success", "Piano", "Click", "Double bell", "Celebration", "Soft alert", "Deep bell"];
    static readonly string[] ambience = ["Rain", "Ocean", "Fireplace", "Forest", "Coffee shop", "White noise", "Brown noise"];
    static readonly (string Key, string Label, string Default)[] alerts =
    [
        ("task_sound", "Task completed", "Success"), ("focus_end", "Focus completed", "Bell"),
        ("short_start", "Short break started", "Piano"), ("short_end", "Short break completed", "Double bell"),
        ("long_start", "Long break started", "Soft alert"), ("long_end", "Long break completed", "Deep bell"),
        ("timer_sound", "Study target completed", "Celebration"), ("reminder_sound", "Calendar reminder", "Digital")
    ];
    bool autoPaused;
    bool manualPause;
    bool wasFocusing;
    Task? pendingAlert;
    CancellationTokenSource? soundQueue;
    static string BuiltInSound(string name) => Path.Combine(AppContext.BaseDirectory, "audio", name + ".wav");
    string SoundPath(string key, string fallback)
    {
        var custom = vm.Get(key);
        if (custom.Length > 0 && File.Exists(custom)) return custom;
        if (custom.Length > 0) vm.Message("Audio file missing. Using " + fallback + ".");
        return BuiltInSound(fallback);
    }

    void IntervalSound(string key)
    {
        if (vm.Flag("interval_sounds", true)) PlayAlert(key);
    }
    async void PlayAlert(string key)
    {
        if (handle == 0 || exiting || vm.Flag("quiet") || vm.Flag("alert_mute") || vm.Flag(key + "_mute")) return;
        var fallback = alerts.First(x => x.Key == key).Default;
        string path = SoundPath(key, vm.Get(key + "_name", fallback));
        int volume = vm.Num("alert_volume", 60, 0, 100) * vm.Num(key + "_volume", 100, 0, 100) / 100;
        if (key is "short_start" or "long_start")
        {
            var cancellation = soundQueue?.Token ?? CancellationToken.None;
            try
            {
                if (pendingAlert != null) await pendingAlert;
                while (alertAudio.Playing) await Task.Delay(80, cancellation);
                cancellation.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { return; }
            if (exiting || vm.Flag("alert_mute") || vm.Flag(key + "_mute") || !vm.Flag("interval_sounds", true)) return;
        }
        else
        {
            soundQueue?.Cancel();
            soundQueue?.Dispose();
            soundQueue = new();
        }
        pendingAlert = alertAudio.Run(() => alertAudio.Play(path, volume, false));
        await pendingAlert;
    }

    void PlayAmbient()
    {
        var path = SoundPath("ambient_file", vm.Get("ambient_sound", "Rain"));
        var volume = vm.Flag("ambient_mute") ? 0 : vm.Num("ambient_volume", 30, 0, 100);
        var loop = vm.Flag("ambient_loop", true);
        autoPaused = manualPause = false;
        _ = backgroundAudio.Run(() => backgroundAudio.Play(path, volume, loop));
    }

    void UpdateAmbient()
    {
        if (handle == 0 || exiting || !vm.Flag("ambient_enabled")) return;
        bool focusing = vm.Timer.Running && vm.Timer.Studying;
        bool start = focusing && !wasFocusing;
        wasFocusing = focusing;
        if (!vm.Active)
        {
            autoPaused = manualPause = false;
            if (vm.Flag("ambient_stop", true)) _ = backgroundAudio.Run(backgroundAudio.Stop);
        }
        else if ((!vm.Timer.Running && vm.Flag("ambient_pause", true)) || (!vm.Timer.Studying && vm.Flag("ambient_break", true)))
        {
            if (!manualPause && !autoPaused)
            {
                autoPaused = true;
                _ = backgroundAudio.Run(backgroundAudio.Pause);
            }
        }
        else if (focusing && autoPaused && vm.Flag("ambient_resume", true))
        {
            autoPaused = false;
            if (backgroundAudio.Paused) _ = backgroundAudio.Run(backgroundAudio.Resume);
            else if (!manualPause && vm.Flag("ambient_start", true)) PlayAmbient();
        }
        else if (start && !manualPause && !backgroundAudio.Playing && !backgroundAudio.Paused && vm.Flag("ambient_start", true))
            PlayAmbient();
    }

    async Task ImportSound(string key)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType("Audio") { Patterns = ["*.mp3", "*.wav"] }]
        });
        var source = files.FirstOrDefault()?.TryGetLocalPath();
        if (source == null) return;
        var dir = Path.Combine(vm.Store.Folder, "audio");
        var destination = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(source).ToLowerInvariant());
        await Task.Run(() =>
        {
            using var reader = AudioChannel.Open(source);
            if (reader.ToSampleProvider().Read(new float[1024], 0, 1024) == 0) throw new InvalidDataException("Unsupported audio file.");
            Directory.CreateDirectory(dir);
            File.Copy(source, destination);
        });
        await vm.Set(key, destination);
        vm.Message("Audio imported.");
        Navigate(7);
    }

    Control SoundSettings()
    {
        CheckBox Option(string label, string key, bool fallback = false)
        {
            var box = new CheckBox { Content = label, IsChecked = vm.Flag(key, fallback) };
            box.Click += async (_, _) =>
            {
                try
                {
                    await vm.Set(key, box.IsChecked == true ? "1" : "0");
                    if (key == "ambient_enabled" && !vm.Flag(key))
                    {
                        wasFocusing = autoPaused = manualPause = false;
                        await backgroundAudio.Run(backgroundAudio.Stop);
                    }
                    if (key == "ambient_mute")
                    {
                        int level = vm.Flag(key) ? 0 : vm.Num("ambient_volume", 30, 0, 100);
                        await backgroundAudio.Run(() => backgroundAudio.Volume(level));
                    }
                    if (key == "alert_mute" || key.EndsWith("_sound_mute") || key.EndsWith("_end_mute") || key.EndsWith("_start_mute"))
                        await alertAudio.Run(alertAudio.Stop);
                }
                catch (Exception ex) { Error(ex); }
            };
            return box;
        }
        var ambient = Choice(ambience, vm.Get("ambient_sound", "Rain"));
        var alert = Number(vm.Num("alert_volume", 60, 0, 100), 0, 100);
        var volume = Number(vm.Num("ambient_volume", 30, 0, 100), 0, 100);
        var panel = Stack(Option("Play interval notification sounds", "interval_sounds", true),
            Wrap(Field("Notification volume %", alert), Option("Mute all notification sounds", "alert_mute"),
                Async("Save volume", () => vm.Set("alert_volume", Value(alert).ToString()))));
        foreach (var (key, label, fallback) in alerts)
        {
            var effect = Choice(effects, vm.Get(key + "_name", fallback));
            var level = Number(vm.Num(key + "_volume", 100, 0, 100), 0, 100);
            var custom = vm.Get(key);
            panel.Children.Add(Text(label + (custom == "" ? "" : " · Custom " + Path.GetFileName(custom)), 14, true));
            panel.Children.Add(Wrap(effect, level, Option("Mute", key + "_mute"),
                Async("Save", async () =>
                {
                    await vm.Set(key + "_name", Value(effect));
                    await vm.Set(key + "_volume", Value(level).ToString());
                    await vm.Set(key, "");
                    Navigate(7);
                }), Async("Import", () => ImportSound(key)), Button("Preview", () => PlayAlert(key)),
                Async("Default", async () =>
                {
                    await vm.Set(key, "");
                    await vm.Set(key + "_name", fallback);
                    await vm.Set(key + "_volume", "100");
                    await vm.Set(key + "_mute", "0");
                    Navigate(7);
                })));
        }
        return Stack(Card("Sounds & notifications", panel),
            Card("Background audio", Option("Enable background audio", "ambient_enabled"),
                Wrap(Option("Start with focus", "ambient_start", true), Option("Pause during breaks", "ambient_break", true),
                    Option("Pause with timer", "ambient_pause", true), Option("Resume with focus", "ambient_resume", true),
                    Option("Stop when finished", "ambient_stop", true), Option("Loop", "ambient_loop", true), Option("Mute", "ambient_mute")),
                Wrap(Field("Sound", ambient), Field("Volume %", volume),
                    Async("Save background", async () =>
                    {
                        await vm.Set("ambient_sound", Value(ambient));
                        await vm.Set("ambient_volume", Value(volume).ToString());
                        await vm.Set("ambient_file", "");
                        if (backgroundAudio.Playing) PlayAmbient();
                        Navigate(7);
                    }), Async("Import", () => ImportSound("ambient_file"))),
                Text(vm.Get("ambient_file") == "" ? "Built-in sound" : "Custom " + Path.GetFileName(vm.Get("ambient_file"))),
                Wrap(Button("Play / preview", PlayAmbient), Async("Pause", async () =>
                {
                    manualPause = true;
                    autoPaused = false;
                    await backgroundAudio.Run(backgroundAudio.Pause);
                }), Async("Resume", async () =>
                {
                    manualPause = autoPaused = false;
                    await backgroundAudio.Run(backgroundAudio.Resume);
                }), Async("Stop", async () =>
                {
                    manualPause = true;
                    autoPaused = false;
                    await backgroundAudio.Run(backgroundAudio.Stop);
                }))));
    }
}
