using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Microsoft.Win32;

namespace Pomodoro;

public sealed partial class Shell
{
    Control SettingsPage()
    {
        CheckBox Flag(string label, string key, bool fallback = false)
        {
            var box = new CheckBox { Content = label, IsChecked = vm.Flag(key, fallback) };
            box.Click += async (_, _) =>
            {
                try
                {
                    if (key is "close_to_tray" or "close_exit")
                    {
                        await vm.SetCloseChoice(box.IsChecked != true ? "Ask" : key == "close_exit" ? "Exit" : "Tray");
                        Navigate(7);
                    }
                    else await vm.Set(key, box.IsChecked == true ? "1" : "0");
                    vm.Refresh();
                    if (key == "efficiency") Navigate(7);
                }
                catch (Exception ex) { Error(ex); }
            };
            return box;
        }
        var theme = Choice(["light", "dark"], vm.Get("theme"));
        var color = Choice(["Emerald", "Blue", "Violet", "Rose", "Amber"], vm.Get("accent_color"));
        var opacity = Number(vm.Num("opacity", 100, 40, 100), 40, 100);
        var idle = Number(vm.Num("idle_limit_minutes", 5, 0, 120), 0, 120);
        var reminders = Number(vm.Num("reminder", 10, 0, 120), 0, 120);
        var warn = Number(vm.Num("warn_minutes", 10), 1, 120);
        var day = Number(vm.Num("day_goal", 120));
        var week = Number(vm.Num("week_goal", 600), 1, 10080);
        var reasons = Input("Interruption categories", vm.Get("reasons", "Manual,Call,Visitor,Other"), 320);
        var exclude = Input("Application names", vm.Get("excluded"), 320);
        var folder = Input("Export folder", vm.Get("folder"), 350);
        var log = Choice(["CSV", "JSON", "TXT"], vm.Get("log_format"));
        var report = Choice(["PDF", "Excel", "CSV", "JSON"], vm.Get("report_format"));
        var frequency = Choice(["Off", "Daily", "Weekly"], vm.Get("frequency"));
        var retention = Number(vm.Num("retention", 14), 1, 365);
        var startup = new CheckBox { Content = "Launch at Windows sign-in", IsChecked = vm.Flag("startup") };
        startup.Click += async (_, _) =>
        {
            try
            {
                using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (startup.IsChecked == true) run.SetValue("SmartPomodoro2", $"\"{Environment.ProcessPath}\" --tray");
                else run.DeleteValue("SmartPomodoro2", false);
                await vm.Set("startup", startup.IsChecked == true ? "1" : "0");
            }
            catch (Exception ex) { Error(ex); }
        };
        async Task<string?> Pick()
        {
            var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            return result.FirstOrDefault()?.TryGetLocalPath();
        }
        var save = Async("Save settings", async () =>
        {
            var settings = new Dictionary<string, string>
            {
                ["theme"] = Value(theme),
                ["accent_color"] = Value(color),
                ["opacity"] = Value(opacity).ToString(),
                ["idle_limit_minutes"] = Value(idle).ToString(),
                ["reminder"] = Value(reminders).ToString(),
                ["warn_minutes"] = Value(warn).ToString(),
                ["day_goal"] = Value(day).ToString(),
                ["week_goal"] = Value(week).ToString(),
                ["reasons"] = reasons.Text ?? "Manual",
                ["excluded"] = exclude.Text ?? "",
                ["folder"] = folder.Text ?? "",
                ["log_format"] = Value(log),
                ["report_format"] = Value(report),
                ["frequency"] = Value(frequency),
                ["retention"] = Value(retention).ToString()
            };
            await vm.Store.Write(db => { foreach (var (key, value) in settings) Database.Put(db, key, value); });
            foreach (var (key, value) in settings) vm.Settings[key] = value;
            ApplyTheme();
            rail.Child = null;
            ResizeRail();
            if (mini != null)
            {
                mini.Opacity = Value(opacity) / 100d;
                mini.Topmost = vm.Flag("always_on_top");
                mini.Background = surface;
                mini.RequestedThemeVariant = RequestedThemeVariant;
            }
            vm.Message("Settings saved");
        }, true);
        var backup = Async("Back up now", async () =>
        {
            var dir = await Pick();
            if (dir != null) vm.Message(await vm.Store.Backup(dir));
        });
        var restore = Async("Restore backup", async () =>
        {
            if (vm.Timer.Active) throw new InvalidOperationException("Stop the session before restoring.");
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                FileTypeFilter = [new FilePickerFileType("Study backup") { Patterns = ["*.pombackup"] }]
            });
            var file = files.FirstOrDefault()?.TryGetLocalPath();
            if (file == null) return;
            await Flush();
            await vm.Store.Restore(file);
            await Restart();
        });
        var location = Async("Copy to new folder", async () =>
        {
            if (vm.Timer.Active) throw new InvalidOperationException("Stop the session before changing storage.");
            var dir = await Pick();
            if (dir == null) return;
            await Flush();
            await vm.Store.Relocate(dir);
            Directory.CreateDirectory(Program.Root);
            await File.WriteAllTextAsync(Program.Location + ".tmp", dir);
            File.Move(Program.Location + ".tmp", Program.Location, true);
            await Exit();
        });
        return Scroll(Stack(save, Card("Appearance", Wrap(Field("Theme", theme), Field("Accent", color), Field("Mini opacity %", opacity)),
            Wrap(Flag("Mini always on top", "always_on_top"), Flag("Minimize to tray", "tray_minimize"), Flag("Reduce motion", "reduce_motion"), startup),
            Text(shortcuts)),
            Card("General", Flag("Minimize to system tray when closing", "close_to_tray"), Flag("Remember exit without asking", "close_exit")),
            Card("Timer transitions", Flag("Automatically start short breaks", "auto_short", true), Flag("Automatically start long breaks", "auto_long", true), Flag("Automatically start next focus interval", "auto_focus", true), Flag("Show interval notifications", "interval_notifications", true)),
            Card("Performance", Flag("Efficiency mode (reduce animation and background polling)", "efficiency")),
            Card("Calendar & connected accounts", AccountControls(vm.ConnectedAccounts)),
            SoundSettings(), UpdateSettings(),
            Card("Focus", Wrap(Field("Daily target", day), Field("Weekly target", week), Field("Idle pause · 0 off", idle), Field("Reminder minutes", reminders)),
                Wrap(Flag("Resume after inactivity", "auto_resume"), Flag("Mute notifications", "quiet")), Field("Pause reasons · comma separated", reasons)),
            Card("Activity privacy", Wrap(Flag("Enable tracking", "activity_enabled"), Flag("All day", "all_day"), Flag("Include window titles", "titles")),
                Wrap(Flag("Distraction alerts", "warn"), Field("Alert interval", warn)), Field("Excluded applications · comma separated", exclude)),
            Card("Exports", Wrap(folder, Async("Browse", async () => folder.Text = await Pick() ?? folder.Text)),
                Wrap(Field("Schedule", frequency), Field("Activity", log), Field("Report", report))),
            Card("About", Text("Smart Pomodoro " + ReleaseUpdates.Installed.ToString(3))),
            Card("Storage & backup", Text(vm.Store.Path), Wrap(Flag("Daily backup", "backup"), Field("Keep backups", retention)),
                Wrap(backup, restore, location), Text("Moving storage exits the app. Reopen to use the new location."))));
    }

    async Task Restart()
    {
        var store = vm.Store;
        vm.Notify -= Notify;
        vm.Sound -= IntervalSound;
        vm.Changed -= OnTimerChanged;
        vm = new Studio(store, await store.Settings());
        vm.Notify += Notify;
        vm.Sound += IntervalSound;
        vm.Changed += OnTimerChanged;
        await vm.Reload();
        DataContext = vm;
        ApplyTheme();
        mini?.Close();
        Navigate(0);
        vm.Message("Backup restored");
    }
}
