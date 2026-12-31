using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Pomodoro;

public static class Program
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartPomodoro2");
    public static string Location => Path.Combine(Root, "location.txt");
    public static Database Open(string[] args)
    {
        string? Value(string key)
        {
            var index = Array.IndexOf(args, key);
            return index < 0 ? null : args[index + 1];
        }
        var folder = Value("--data-dir");
        var legacy = Value("--legacy-db");
        if (legacy != null && !File.Exists(legacy)) throw new FileNotFoundException(legacy);
        if (folder == null)
        {
            folder = File.Exists(Location) ? File.ReadAllText(Location).Trim() : Root;
            var old = Path.Combine(Path.GetDirectoryName(Root)!, "SmartPomodoro", "pomodoro_tracker.db");
            if (legacy == null && File.Exists(old)) legacy = old;
        }
        return new Database(folder, legacy);
    }

    internal static Action? AfterExit;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--benchmark") && !args.Contains("--data-dir")) return 1;
        bool isolated = args.Contains("--benchmark") || args.Contains("--migrate") && args.Contains("--data-dir");
        using var mutex = new Mutex(true, isolated ? @"Local\SmartPomodoro2Test" : @"Local\SmartPomodoro2", out bool first);
        if (!first)
        {
            if (isolated) return 1;
            PostMessage((IntPtr)0xffff, RegisterWindowMessage("SmartPomodoro2.Show"), 0, 0);
            return 0;
        }
        try
        {
            if (args.Contains("--migrate"))
            {
                Open(args);
                return 0;
            }
            var result = AppBuilder.Configure<App>().UseWin32().UseSkia()
                .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
                .StartWithClassicDesktopLifetime(args);
            mutex.ReleaseMutex();
            if (result == 0) AfterExit?.Invoke();
            return result;
        }
        catch (Exception ex)
        {
            MessageBox(0, ex.Message, "Smart Pomodoro", 16);
            return 1;
        }
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int MessageBox(nint window, string text, string title, int flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32")] static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
}

public class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = new Shell();
            desktop.MainWindow = window;
            window.Opened += Open;
            async void Open(object? sender, EventArgs e)
            {
                window.Opened -= Open;
                try
                {
                    var store = await Task.Run(() => Program.Open(desktop.Args ?? []));
                    await window.Load(new Studio(store, await store.Settings()));
                    if (desktop.Args?.Contains("--benchmark") == true) await window.Benchmark();
                    else if (desktop.Args?.Contains("--tray") == true && window.TrayAvailable) window.Hide();
                }
                catch (Exception ex) { window.Error(ex); }
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
