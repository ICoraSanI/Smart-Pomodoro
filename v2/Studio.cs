using System.ComponentModel;
using Dapper;

namespace Pomodoro;

public sealed partial class Studio : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Changed;
    public event Action<string, string>? Notify;
    public event Action<string>? Sound;
    public Database Store { get; }
    public Dictionary<string, string> Settings { get; }
    public string Get(string key, string fallback = "") => Settings.GetValueOrDefault(key, fallback);
    public int Num(string key, int fallback, int min = 1, int max = 1440) =>
        int.TryParse(Get(key), out int n) ? Math.Clamp(n, min, max) : fallback;
    public bool Flag(string key, bool fallback = false) => Get(key, fallback ? "1" : "0") == "1";
    public async Task Set(string key, string value)
    {
        await Store.Save(key, value);
        Settings[key] = value;
    }

    public async Task SetCloseChoice(string choice)
    {
        string tray = choice == "Tray" ? "1" : "0";
        string exit = choice == "Exit" ? "1" : "0";
        await Store.Write(db =>
        {
            Database.Put(db, "close_to_tray", tray);
            Database.Put(db, "close_exit", exit);
        });
        Settings["close_to_tray"] = tray;
        Settings["close_exit"] = exit;
    }

    public Focus Timer { get; private set; }
    public Plan Plan { get; set; }
    public int? Adaptation { get; private set; }
    public Work? Selected { get; set; }
    public Account[] ConnectedAccounts { get; set; } = [];
    public Work[] Items { get; private set; } = [];
    public string Reason { get; set; } = "Manual";
    public bool Active => Timer.Active;
    public bool CanExtend => Timer.Active && Timer.Studying;
    public bool Paused => Timer.Status == "Paused";
    public string Clock => Focus.Clock(Timer.Left);
    public string Phase => $"{Timer.Current.Kind}   ·   {Timer.Number} of {Timer.Count}   /   {Timer.Status}";
    public string Button => Timer.Status switch
    {
        "Running" => "Pause",
        "Paused" => "Resume",
        "Waiting" when Timer.Studying => "Start next focus session",
        "Waiting" => "Start " + Timer.Current.Kind.ToLowerInvariant(),
        _ => "Start"
    };
    public string PauseClock => Timer.Status == "Paused" ? $"Interrupted  {Focus.Clock(Timer.InterruptionTime)}" : "";
    public string Metrics => $"Focus  {Focus.Clock(Timer.Studied)}  /  {Focus.Clock(Timer.Target)}     Remaining  {Focus.Clock(Timer.Target - Timer.Studied)}";
    public string Details => $"Ends {Timer.Finish:t}   ·   Elapsed {Focus.Clock(Timer.Elapsed)}   ·   Breaks {Focus.Clock(Timer.Rested)}   ·   Paused {Focus.Clock(Timer.Paused)}";
    public string ProgressText => $"{Progress:0}%   ·   {Timer.Item.Title}";
    public double Progress => Timer.Studied * 100d / Timer.Target;
    public double IntervalProgress => Timer.Used * 100d / Timer.Current.Duration;
    public string Schedule => string.Join("   →   ", Timer.Steps.Select((s, i) =>
        (Timer.Index == i ? "● " : "") + $"{s.Kind} {Focus.Clock(s.Duration)}"));
    public string Status { get; private set; } = "";
    public string Monitoring => Flag("activity_enabled") && !Flag("tracking_pause") ? "Tracking on" : "Tracking off";
    public void Message(string text)
    {
        Status = text;
        PropertyChanged?.Invoke(this, new(nameof(Status)));
    }
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));

    readonly TimeProvider time;
    public Studio(Database store, Dictionary<string, string> settings, TimeProvider? clock = null)
    {
        time = clock ?? TimeProvider.System;
        anchor = time.GetTimestamp();
        Store = store;
        Settings = settings;
        Plan = new(Num("target", 120), Num("focus_minutes", 25, 1, 240), Num("short_break_minutes", 5, 1, 120),
            Num("long_break_minutes", 15, 1, 180), Num("long_break_interval", 4, 1, 20), Enum.TryParse<Mode>(Get("plan_mode"), out var mode) ? mode : Mode.Manual);
        Timer = Focus.Recover(settings) ?? Focus.Create(Plan.Recommend());
        if (Timer.Active)
        {
            Selected = Timer.Item;
            Message("Previous study session restored. Resume when ready.");
        }
    }

    public async Task Reload()
    {
        Items = await Work.Load(Store);
        if (Timer.Status == "Ready" && Selected == null && long.TryParse(Get("plan_task"), out var id))
        {
            Selected = Items.FirstOrDefault(x => x.Id == id && x.Status != "Done")?.Attribution(Items);
            Timer = Focus.Create(Plan.Recommend(Adaptation), Selected);
            Refresh();
        }
    }

    public void SetRecommendation(int? historical)
    {
        Adaptation = historical;
        if (Timer.Status == "Ready" && Plan.Mode == Mode.Adaptive) Preview(Plan, Selected, historical);
    }
    public void Preview(Plan plan, Work? item, int? adaptation = null)
    {
        if (Timer.Active) return;
        Selected = item;
        Plan = plan;
        Adaptation = adaptation;
        Timer = Focus.Create(plan.Recommend(adaptation), item);
        Refresh();
    }

    public async Task ApplyPlan(Plan plan, Work? item, int? historical, bool finish = false)
    {
        await timerGate.WaitAsync();
        try
        {
            if (retryCompletion) await SaveTimer();
            if (Timer.Active)
            {
                await TickCore(allowAutoResume: false);
                if (!Timer.Active) return;
            }
            var recommended = plan.Recommend(historical);
            var draft = Timer.Active ? Timer.Copy() : Focus.Create(recommended, item);
            if (draft.Active) draft.Replan(recommended, finish, AutoStart);
            var nextTask = Timer.Active ? Timer.Item : item;
            var values = new Dictionary<string, string> {
                ["target"] = plan.Target.ToString(), ["focus_minutes"] = plan.Focus.ToString(),
                ["short_break_minutes"] = plan.Short.ToString(), ["long_break_minutes"] = plan.Long.ToString(),
                ["long_break_interval"] = plan.Every.ToString(), ["plan_mode"] = plan.Mode.ToString(),
                ["plan_task"] = (nextTask?.Id ?? 0).ToString()
            };
            await draft.Checkpoint(Store, values);
            var previous = Timer.Index;
            Timer = draft;
            Plan = plan;
            Selected = nextTask;
            Adaptation = historical;
            if (draft.Status == "Completed" || draft.Active && draft.Index != previous) AnnounceTransition();
            foreach (var (key, value) in values) Settings[key] = value;
            if (!Timer.Active) anchor = time.GetTimestamp();
            Refresh();
            Changed?.Invoke();
            Message("Study plan saved.");
        }
        finally { timerGate.Release(); }
    }

    long anchor;
    long lastSave;
    double fractionalMilliseconds;
    bool AutoStart(string kind) => Flag(kind switch
    {
        "Focus" => "auto_focus", "Long break" => "auto_long", _ => "auto_short"
    }, true);

    void AnnounceTransition()
    {
        string key = !Timer.Active ? "timer_sound" : Timer.Studying
            ? (Timer.Steps[Timer.Index - 1].Kind == "Long break" ? "long_end" : "short_end")
            : "focus_end";
        string text = !Timer.Active ? "Study target completed. Well done!" : Timer.Studying
            ? "Break finished. Ready for your next focus session."
            : $"Focus session completed. Time for a {Timer.Left / 60000d:0.#}-minute {Timer.Current.Kind.ToLowerInvariant()}.";
        if (Flag("interval_notifications", true)) Notify?.Invoke(text, key);
        Sound?.Invoke(key);
        if (Timer.Running && !Timer.Studying) Sound?.Invoke(Timer.Current.Kind == "Long break" ? "long_start" : "short_start");
    }
    bool retryCompletion;
    readonly SemaphoreSlim timerGate = new(1);
    public async Task Tick(long idle = 0, bool visible = true)
    {
        await timerGate.WaitAsync();
        try { await TickCore(idle, visible); }
        finally { timerGate.Release(); }
    }
    async Task TickCore(long idle = 0, bool visible = true, bool allowAutoResume = true)
    {
        if (!Timer.Active)
        {
            if (retryCompletion) await SaveTimer();
            return;
        }
        var now = time.GetTimestamp();
        double elapsed = time.GetElapsedTime(anchor, now).TotalMilliseconds + fractionalMilliseconds;
        long delta = (long)elapsed;
        fractionalMilliseconds = elapsed - delta;
        anchor = now;
        int previous = Timer.Index;
        string previousStatus = Timer.Status;
        if (delta > 15000 && Timer.Running) { Timer.Toggle("Sleep"); lastSave = 0; }
        Timer.Advance(delta, AutoStart);
        int limit = Num("idle_limit_minutes", 5, 0, 120);
        if (Timer.Running && Timer.Studying && limit > 0 && idle >= limit * 60000)
        {
            Timer.Toggle("Inactivity");
            lastSave = 0;
        }
        else if (allowAutoResume && Timer.Status == "Paused" && Timer.Interruptions[^1].Reason == "Inactivity" &&
            Flag("auto_resume") && idle < 2000)
        {
            Timer.Toggle();
            lastSave = 0;
        }
        if (visible && Timer.Status != "Waiting" || !Timer.Active || previous != Timer.Index || previousStatus != Timer.Status)
        {
            if (previous != Timer.Index || previousStatus != Timer.Status || !Timer.Active) Refresh();
            else
            {
                foreach (var name in new[]{nameof(Clock),nameof(Metrics),nameof(Details),nameof(PauseClock),
                    nameof(Progress),nameof(ProgressText),nameof(IntervalProgress)}) PropertyChanged?.Invoke(this, new(name));
            }
        }

        if (!Timer.Active || previous != Timer.Index || previousStatus != Timer.Status ||
            Timer.Status != "Waiting" && time.GetElapsedTime(lastSave, now).TotalSeconds >= 5)
        {
            await SaveTimer();
            lastSave = now;
        }
        if (!Timer.Active || previous != Timer.Index)
        {
            AnnounceTransition();
            Changed?.Invoke();
        }
        else if (Timer.Status != previousStatus) Changed?.Invoke();
    }

    async Task SaveTimer(IReadOnlyDictionary<string, string>? preferences = null)
    {
        retryCompletion = !Timer.Active;
        await Timer.Checkpoint(Store, preferences);
        retryCompletion = false;
    }

    public async Task Control(string command)
    {
        await timerGate.WaitAsync();
        try { await ControlCore(command); }
        finally { timerGate.Release(); }
    }
    async Task ControlCore(string command)
    {
        if (retryCompletion) await SaveTimer();
        bool wasActive = Timer.Active;
        if (wasActive) await TickCore(allowAutoResume: false);
        if (wasActive && !Timer.Active && command != "Reset") return;
        bool startBreak = Timer.Status == "Waiting" && !Timer.Studying;
        if (command == "Toggle")
        {
            if (!Timer.Active && Timer.Status != "Ready") Preview(Plan, Selected, Adaptation);
            if (Timer.Status == "Ready") fractionalMilliseconds = 0;
            Timer.Toggle(Reason);
        }
        else if (command is "ExitPause" or "Lock" or "Sleep") { if (Timer.Running) Timer.Toggle(command == "ExitPause" ? "Exit" : command); }
        else if (command == "Stop") Timer.Stop();
        else if (command == "Extend") Timer.Extend();
        else if (command == "Reset")
        {
            var reset = Focus.Create(Plan.Recommend(Adaptation), Selected);
            await reset.Checkpoint(Store);
            Timer = reset;
            Refresh();
            Changed?.Invoke();
            return;
        }
        anchor = time.GetTimestamp();
        Refresh();
        await SaveTimer();
        lastSave = anchor;
        if (startBreak && Timer.Running) Sound?.Invoke(Timer.Current.Kind == "Long break" ? "long_start" : "short_start");
        Changed?.Invoke();
    }
}
