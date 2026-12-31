using System.Text.Json;
using Dapper;

namespace Pomodoro;

public enum Mode { Manual, Smart, CalendarAware, Adaptive }
public record Plan(int Target, int Focus, int Short, int Long, int Every, Mode Mode)
{
    public Plan Recommend(int? historical = null)
    {
        if (Target is < 1 or > 1440 || Focus is < 1 or > 240 || Short is < 1 or > 120 ||
            Long is < 1 or > 180 || Every is < 1 or > 20) throw new ArgumentOutOfRangeException();
        if (Mode == Mode.Manual) return this;
        int length = Mode == Mode.Adaptive && historical.HasValue ? historical.Value :
            Math.Min(Focus, Target < 45 ? 20 : Target < 90 ? 30 : 50);
        return this with { Focus = length, Short = Math.Max(Short, length / 6), Long = Math.Max(Long, length / 3) };
    }

    public List<Interval> Build()
    {
        if (Target < 1 || Focus < 1 || Every < 1 || Short < 1 || Long < 1) throw new ArgumentOutOfRangeException();
        var list = new List<Interval>();
        int remaining = Target;
        for (int i = 1; remaining > 0; i++)
        {
            int length = Math.Min(remaining, Focus);
            list.Add(new("Focus", length * 60000));
            remaining -= length;
            if (remaining > 0)
                list.Add(i % Every == 0 ? new("Long break", Long * 60000) : new("Short break", Short * 60000));
        }
        return list;
    }
}
public record Interval(string Kind, int Duration);
public record Interruption(DateTimeOffset Start, string Reason, long Duration);
public record Run(string Id, string Started, string Ended, long TaskId, string Title, string Subject,
    string Project, long Target, long Focus, long Breaks, long Paused, string Status, long Intervals, string Interruptions);

public sealed class Focus
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Started { get; set; }
    public DateTimeOffset Saved { get; set; }
    public Work Item { get; set; } = new() { Title = "General focus" };
    public List<Interval> Steps { get; set; } = [];
    public int Index { get; set; }
    public long Used { get; set; }
    public long Studied { get; set; }
    public long Rested { get; set; }
    public List<Interruption> Interruptions { get; set; } = [];
    public string Status { get; set; } = "Ready";
    public bool Active => Status is "Running" or "Paused" or "Waiting";
    public bool Running => Status == "Running";
    public bool Studying => Current.Kind == "Focus";
    public Interval Current => Steps[Index];
    public long Left => Current.Duration - Used;
    public long Target => Steps.Where(s => s.Kind == "Focus").Sum(s => (long)s.Duration);
    public long Paused => Interruptions.Sum(i => i.Duration);
    public long Remaining => Steps.Skip(Index).Sum(s => (long)s.Duration) - Used;
    public long Elapsed => Paused + Studied + Rested;
    public int Count => Steps.Count(s => s.Kind == "Focus");
    public int Number => Steps.Take(Index + 1).Count(s => s.Kind == "Focus");
    public long InterruptionTime => Status == "Paused" ? Interruptions[^1].Duration : 0;
    public DateTimeOffset Finish => DateTimeOffset.Now.AddMilliseconds(Remaining);
    public static Focus Create(Plan plan, Work? item = null) =>
        new() { Steps = plan.Build(), Item = item ?? new Work { Title = "General focus" } };

    public void Toggle(string reason = "Manual")
    {
        if (Running)
        {
            Status = "Paused";
            Interruptions.Add(new(DateTimeOffset.Now, reason, 0));
        }
        else if (Status is "Ready" or "Paused" or "Waiting")
        {
            if (Status == "Ready") Started = DateTimeOffset.Now;
            Status = "Running";
        }
    }

    public void Advance(long milliseconds, Func<string, bool>? autoStart = null)
    {
        if (milliseconds <= 0 || !Active || Status == "Waiting") return;
        if (!Running)
        {
            var last = Interruptions[^1];
            Interruptions[^1] = last with { Duration = last.Duration + milliseconds };
            return;
        }
        while (milliseconds > 0 && Running)
        {
            long delta = Math.Min(milliseconds, Left);
            if (Studying) Studied += delta;
            else Rested += delta;
            Used += delta;
            milliseconds -= delta;
            if (Left > 0) break;
            if (Index == Steps.Count - 1) Status = "Completed";
            else
            {
                Index++;
                Used = 0;
                if (autoStart?.Invoke(Current.Kind) == false) Status = "Waiting";
            }
        }
    }

    public Focus Copy()
    {
        var copy = (Focus)MemberwiseClone();
        copy.Steps = [..Steps];
        copy.Interruptions = [..Interruptions];
        return copy;
    }

    public void Replan(Plan plan, bool finish = false, Func<string, bool>? autoStart = null)
    {
        if (!Active) throw new InvalidOperationException("No active plan to edit.");
        plan.Recommend(); // validate inputs
        long target = plan.Target * 60000L;
        if (target <= Studied)
        {
            if (!finish) throw new InvalidOperationException("Confirm finishing the completed target first.");
            var completed = Steps.Take(Index).ToList();
            if (Used > 0) completed.Add(Current with { Duration = (int)Used });
            Steps = completed;
            Index = Steps.Count - 1;
            Used = Current.Duration;
            Status = "Completed";
            return;
        }
        var result = Steps.Take(Index).ToList();
        long remaining = target - Studied;
        int focusCount = result.Count(x => x.Kind == "Focus");
        bool expired = false;
        if (Studying)
        {
            int additional = (int)Math.Min(remaining, Math.Max(0L, plan.Focus * 60000L - Used));
            expired = additional == 0;
            result.Add(new("Focus", (int)Used + additional));
            remaining -= additional;
            focusCount++;
        }
        else
        {
            int duration = (Current.Kind == "Long break" ? plan.Long : plan.Short) * 60000;
            expired = Used >= duration;
            result.Add(Current with { Duration = (int)Math.Max(Used, duration) });
        }
        bool needsBreak = Studying;
        while (remaining > 0)
        {
            if (needsBreak) result.Add(focusCount % plan.Every == 0 ? new("Long break", plan.Long * 60000) : new("Short break", plan.Short * 60000));
            int duration = (int)Math.Min(remaining, plan.Focus * 60000L);
            result.Add(new("Focus", duration));
            remaining -= duration;
            focusCount++;
            needsBreak = true;
        }
        Steps = result;
        if (expired)
        {
            Index++;
            Used = 0;
            if (Running && autoStart?.Invoke(Current.Kind) == false) Status = "Waiting";
        }
    }

    public void Extend()
    {
        if (Active && Studying && Target <= 86400000 - 300000)
            Steps[Index] = Current with { Duration = Current.Duration + 300000 };
    }

    public void Stop()
    {
        if (Active) Status = "Incomplete";
    }

    public Task Checkpoint(Database store, IReadOnlyDictionary<string, string>? preferences = null)
    {
        Saved = DateTimeOffset.Now;
        var snapshot = JsonSerializer.Serialize(this);
        var run = new Run(Id, Started.LocalDateTime.ToString("s"), Saved.LocalDateTime.ToString("s"),
            Item.Id, Item.Title, Item.Subject, Item.Project, Target, Studied, Rested, Paused, Status,
            Number - (Studying && Left > 0 ? 1 : 0), JsonSerializer.Serialize(Interruptions));
        return store.Write(db =>
        {
            if (preferences != null) foreach (var (key, value) in preferences) Database.Put(db, key, value);
            if (run.Status is "Running" or "Paused" or "Waiting") Database.Put(db, "checkpoint", snapshot);
            else
            {
                db.Execute("delete from preferences where key='checkpoint'");
                if (run.Status is "Completed" or "Incomplete")
                    db.Execute("""
                        insert or ignore into runs values(@Id,@Started,@Ended,@TaskId,@Title,@Subject,
                        @Project,@Target,@Focus,@Breaks,@Paused,@Status,@Intervals,@Interruptions)
                        """, run);
            }
        });
    }

    public static Focus? Recover(Dictionary<string, string> settings)
    {
        if (!settings.TryGetValue("checkpoint", out var json)) return null;
        var focus = JsonSerializer.Deserialize<Focus>(json)!;
        if (focus.Running || focus.Status == "Waiting")
        {
            focus.Status = "Paused";
            focus.Interruptions.Add(new(DateTimeOffset.Now, "Recovery", 0));
        }
        else if (focus.Status == "Paused" && focus.Interruptions.Count > 0 && focus.Interruptions[^1].Reason == "Inactivity")
            focus.Interruptions.Add(new(DateTimeOffset.Now, "Recovery", 0));
        focus.Advance(Math.Max(0, (long)(DateTimeOffset.Now - focus.Saved).TotalMilliseconds));
        return focus;
    }

    public static string Clock(long ms)
    {
        var t = TimeSpan.FromSeconds(Math.Ceiling(ms / 1000d));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : t.ToString(@"mm\:ss");
    }
}
