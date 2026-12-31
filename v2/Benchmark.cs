using System.Diagnostics;
using System.Text.Json;

namespace Pomodoro;

public sealed partial class Shell
{
    public async Task Benchmark()
    {
        using var process = Process.GetCurrentProcess();
        var startup = (DateTime.Now - process.StartTime).TotalMilliseconds;
        var results = new List<object>();
        async Task Measure(string phase, int seconds)
        {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            var initial = process.WorkingSet64;
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            process.Refresh();
            results.Add(new
            {
                phase,
                seconds = watch.Elapsed.TotalSeconds,
                cpuPercent = (process.TotalProcessorTime - cpu).TotalMilliseconds * 100 / watch.Elapsed.TotalMilliseconds,
                initial,
                workingSet = process.WorkingSet64,
                privateBytes = process.PrivateMemorySize64,
                handles = process.HandleCount,
                focus = vm.Timer.Studied,
                status = vm.Status
            });
        }
        await Task.Delay(5000);
        await Measure("Idle", 30);
        await vm.Control("Toggle");
        await Measure("Active", 30);
        Hide();
        await Measure("Background", 300);
        await vm.Control("Stop");
        await File.WriteAllTextAsync(Path.Combine(vm.Store.Folder, "benchmark.json"),
            JsonSerializer.Serialize(new { startup, shortcuts, results }, new JsonSerializerOptions { WriteIndented = true }));
        await Exit();
    }
}
