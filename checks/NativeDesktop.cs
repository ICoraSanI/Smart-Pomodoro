using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Pomodoro;
using System.Runtime.InteropServices;

sealed class NativeDesktop
{
    public sealed class TestApplication : Application
    {
        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
    }

    [DllImport("user32")] static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);

    [STAThread]
    public static int Run(string root, Action<bool, string> check)
    {
        var store = new Database(root);
        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure<TestApplication>().UseWin32().UseSkia()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .SetupWithLifetime(lifetime);
        var shell = new Shell();
        lifetime.MainWindow = shell;
        shell.Opened += Open;
        async void Open(object? sender, EventArgs e)
        {
            shell.Opened -= Open;
            try
            {
                var vm = new Studio(store, await store.Settings());
                await shell.Load(vm);
                await vm.Set("idle_limit_minutes", "0");
                await Task.Delay(300);
                check(vm.Timer.Status == "Ready", "native launch stays ready");
                await vm.Control("Toggle");
                var mini = shell.Mini();
                shell.Close();
                await Task.Delay(300);
                var dialog = lifetime.Windows.Single(x => x.Title == "Close Smart Pomodoro?");
                Click(dialog, "Cancel");
                await Task.Delay(100);
                check(shell.IsVisible && vm.Timer.Running, "native close dialog cancel");
                await vm.SetCloseChoice("Tray");
                shell.Close();
                await Task.Delay(300);
                if (!shell.IsVisible)
                {
                    check(vm.Timer.Running && mini.IsVisible, "native tray hide keeps timer and mini");
                    PostMessage(shell.TryGetPlatformHandle()!.Handle, 0x8001, 1, 0x203);
                    await Task.Delay(300);
                    check(shell.IsVisible && vm.Timer.Running && shell.DataContext == vm, "native tray callback restores same running session");
                }
                else Console.WriteLine("SKIP tray unavailable");
                await vm.SetCloseChoice("Exit");
                shell.Close();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); lifetime.Shutdown(1); }
        }
        var code = lifetime.Start([]);
        if (code != 0) return code;
        var recovered = Focus.Recover(store.Settings().GetAwaiter().GetResult());
        check(recovered?.Status == "Paused" && recovered.Studied > 0, "native exit saves paused session");
        return 0;
    }

    static void Click(Window window, string label)
    {
        var button = window.GetVisualDescendants().OfType<Button>().Single(x => x.Content as string == label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
