using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Pomodoro;

public sealed partial class Shell
{
    string shortcuts = "Global shortcuts require Windows.";
    Window? mini;
    nint handle;
    uint showMessage, restartMessage;
    const uint TrayMessage = 0x8001;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrayData
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, Mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }
    TrayData tray;
    bool trayAvailable, exitPending, closePrompt;
    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint mode, ref TrayData data);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32", SetLastError = true)] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("wtsapi32")] static extern bool WTSRegisterSessionNotification(nint window, uint flags);
    [DllImport("wtsapi32")] static extern bool WTSUnRegisterSessionNotification(nint window);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32")] static extern bool GetLastInputInfo(ref InputInfo info);
    [DllImport("user32")] static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] static extern bool GetCursorPos(out PixelPoint point);
    [DllImport("user32")] static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rect);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint LoadIcon(nint instance, nint id);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
    [StructLayout(LayoutKind.Sequential)] struct InputInfo { public int Size; public uint Tick; }

    static long Idle()
    {
        var info = new InputInfo { Size = 8 };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Tick) : 0;
    }
    void ShowMain()
    {
        Show();
        Navigate(page);
        WindowState = WindowState.Normal;
        Activate();
    }
    void StartDesktop()
    {
        handle = TryGetPlatformHandle()?.Handle ?? 0;
        if (handle == 0 || Application.Current?.ApplicationLifetime == null) return;
        WTSRegisterSessionNotification(handle, 0);
        showMessage = RegisterWindowMessage("SmartPomodoro2.Show");
        restartMessage = RegisterWindowMessage("TaskbarCreated");
        Win32Properties.AddWndProcHookCallback(this, WndProc);
        tray = new TrayData
        {
            Size = Marshal.SizeOf<TrayData>(),
            Window = handle,
            Id = 1,
            Flags = 7,
            Message = TrayMessage,
            Icon = LoadIcon(GetModuleHandle(null), 32512),
            Tip = "Smart Pomodoro"
        };
        if (tray.Icon == 0) tray.Icon = LoadIcon(0, 32512);
        trayAvailable = Shell_NotifyIcon(0, ref tray);
        if (!trayAvailable) vm.Message("Tray unavailable. Use Exit to quit.");
        string Register(int id, uint key, string name)
        {
            if (RegisterHotKey(handle, id, 0x4003, key)) return "Ctrl+Alt+" + name;
            if (RegisterHotKey(handle, id, 0x4006, key)) return "Ctrl+Shift+" + name;
            return "Unavailable (Windows error " + Marshal.GetLastWin32Error() + ")";
        }
        shortcuts = "Toggle timer  " + Register(1, 0x20, "Space") + "   ·   Mini timer  " + Register(2, 0x4D, "M");
        if (shortcuts.Contains("Unavailable")) vm.Message(shortcuts);
    }
    nint WndProc(nint hwnd, uint msg, nint w, nint l, ref bool handled)
    {
        if (exiting || exitPending) return 0;
        if (msg == 0x02B1 && w == 7 || msg == 0x0218 && w == 4)
            Dispatcher.UIThread.Post(async () =>
            {
                try { if (vm.Timer.Running) await vm.Control(msg == 0x02B1 ? "Lock" : "Sleep"); }
                catch (Exception ex) { Error(ex); }
            });
        if (msg == showMessage) Dispatcher.UIThread.Post(ShowMain);
        if (msg == restartMessage)
        {
            tray.Flags = 7;
            trayAvailable = Shell_NotifyIcon(0, ref tray);
            if (!trayAvailable) Dispatcher.UIThread.Post(ShowMain);
        }
        if (msg == 0x312) Dispatcher.UIThread.Post(() => TrayAction((int)w == 1 ? 2 : 3));
        if (msg == TrayMessage)
        {
            if (l == 0x203 || l == 0x405) Dispatcher.UIThread.Post(ShowMain);
            if (l == 0x405 && availableRelease != null) Dispatcher.UIThread.Post(() => Navigate(7));
            if (l == 0x205) Dispatcher.UIThread.Post(TrayMenu);
        }
        return 0;
    }
    void TrayMenu()
    {
        var popup = CreatePopupMenu();
        try
        {
            var entries = new (int Id, string Label, bool Enabled)[]
            {
                (1, "Open Smart Pomodoro", true), (2, vm.Button, true), (4, "Add 5 minutes", vm.CanExtend),
                (3, "Open mini timer", true), (5, "Stop timer", vm.Active), (7, "Settings", true), (6, "Exit application", true)
            };
            foreach (var entry in entries) AppendMenu(popup, entry.Enabled ? 0u : 1u, (nuint)entry.Id, entry.Label);
            GetCursorPos(out var at);
            SetForegroundWindow(handle);
            TrayAction(TrackPopupMenu(popup, 0x102, at.X, at.Y, 0, handle, 0));
        }
        finally { DestroyMenu(popup); }
    }
    async void TrayAction(int action)
    {
        try
        {
            switch (action)
            {
                case 1: ShowMain(); break;
                case 2: await vm.Control("Toggle"); break;
                case 3: Mini(); break;
                case 4: await vm.Control("Extend"); break;
                case 5: await vm.Control("Stop"); break;
                case 6: await Exit(); break;
                case 7: ShowMain(); Navigate(7); break;
            }
        }
        catch (Exception ex) { Error(ex); }
    }
    void Notify(string text, string sound = "reminder_sound")
    {
        if (handle == 0 || vm.Flag("quiet") || exiting) return;
        if (sound == "reminder_sound") PlayAlert(sound);
        tray.Flags = 16;
        tray.Info = text;
        tray.Title = "Smart Pomodoro";
        tray.InfoFlags = 1;
        Shell_NotifyIcon(1, ref tray);
    }
    internal bool TrayAvailable => trayAvailable;
    async Task<bool> Confirm(string text, string action, string? edit = null)
    {
        var dialog = new Window { Title = "Smart Pomodoro", Width = 460, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = Stack(Text(text), Wrap(Button(action, () => dialog.Close(true), true), Button("Cancel", () => dialog.Close(false))));
        if (edit != null) ((WrapPanel)panel.Children[1]).Children.Insert(1, Button(edit, () => dialog.Close(false)));
        panel.Margin = new(20);
        dialog.Content = panel;
        return await dialog.ShowDialog<bool>(this);
    }
    async Task RequestClose()
    {
        if (closePrompt || exitPending) return;
        if (trayAvailable && vm.Flag("close_to_tray")) { Hide(); return; }
        if (vm.Flag("close_exit")) { await Exit(); return; }
        closePrompt = true;
        try
        {
            var dialog = new Window { Title = "Close Smart Pomodoro?", Width = 460, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var remember = new CheckBox { Content = "Remember my choice" };
            var minimize = Button("Minimize to system tray", () => dialog.Close("Tray"));
            minimize.IsEnabled = trayAvailable;
            var panel = Stack(Text("Close Smart Pomodoro?", 18, true), remember,
                Wrap(Button("Exit application", () => dialog.Close("Exit"), true), minimize, Button("Cancel", () => dialog.Close("Cancel"))));
            panel.Margin = new(20);
            dialog.Content = panel;
            var choice = await dialog.ShowDialog<string>(this);
            if (choice is not ("Exit" or "Tray")) return;
            if (remember.IsChecked == true)
            {
                await vm.SetCloseChoice(choice);
            }
            if (choice == "Tray" && trayAvailable) Hide();
            else if (choice == "Exit") await Exit();
        }
        finally { closePrompt = false; }
    }
    async Task Exit()
    {
        if (exiting || exitPending) return;
        exitPending = true;
        pulse.Stop();
        try
        {
            while (busy) await Task.Delay(20);
            await vm.Control("ExitPause");
            await Flush();
            if (mini != null) await SaveMini(mini);
            exiting = true;
            soundQueue?.Cancel();
            soundQueue?.Dispose();
            await alertAudio.Shutdown();
            await backgroundAudio.Shutdown();
            updateCancellation.Cancel();
            await calendar.Shutdown();
            if (maintenanceTask != null) await maintenanceTask;
            if (updateTask != null) await updateTask;
            await vm.Store.Read(_ => true);
            await InstallOnExit();
            mini?.Close();
            if (handle != 0)
            {
                WTSUnRegisterSessionNotification(handle);
                UnregisterHotKey(handle, 1);
                UnregisterHotKey(handle, 2);
                if (trayAvailable) Shell_NotifyIcon(2, ref tray);
                Win32Properties.RemoveWndProcHookCallback(this, WndProc);
            }
            updateHttp.Dispose();
            updateCancellation.Dispose();
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }
        catch (Exception ex)
        {
            exiting = false;
            installRequested = false;
            ShowMain();
            vm.Message("Exit cancelled: could not save safely. Retry Exit after resolving: " + ex.Message);
            pulse.Start();
        }
        finally { exitPending = false; }
    }
    async Task SaveMini(Window window)
    {
        await vm.Set("mini_x", window.Position.X.ToString());
        await vm.Set("mini_y", window.Position.Y.ToString());
        await vm.Set("mini_width", ((int)window.Width).ToString());
        await vm.Set("mini_height", ((int)window.Height).ToString());
    }
    public Window Mini()
    {
        if (mini != null) { mini.Activate(); return mini; }
        var window = new Window
        {
            Title = "Mini timer",
            DataContext = vm,
            Icon = symbol,
            Topmost = vm.Flag("always_on_top"),
            Width = vm.Num("mini_width", 355, 320, 900),
            Height = vm.Num("mini_height", 235, 230, 650),
            MinWidth = 320,
            MinHeight = 230,
            ShowInTaskbar = false,
            Background = surface,
            RequestedThemeVariant = RequestedThemeVariant,
            Opacity = vm.Num("opacity", 100, 40, 100) / 100d,
            SystemDecorations = SystemDecorations.BorderOnly,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var drag = Live("Phase", 14, true);
        drag.PointerPressed += (_, e) => { if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) window.BeginMoveDrag(e); };
        var close = Button("×", window.Close);
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(drag);
        var clock = Live("Clock", 40, true);
        clock.Foreground = accent;
        var buttons = (WrapPanel)Controls(true);
        buttons.Children.Add(Button("Open", ShowMain));
        var contents = Stack(head, clock, Bar("IntervalProgress"), Live("PauseClock"), buttons);
        contents.Spacing = 5;
        contents.Margin = new(15, 9);
        window.Content = Scroll(contents);
        if (int.TryParse(vm.Get("mini_x"), out var x) && int.TryParse(vm.Get("mini_y"), out var y) &&
            Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(x, y))))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new(x, y);
        }
        window.Closed += async (_, _) =>
        {
            mini = null;
            try
            {
                if (!exiting) await SaveMini(window);
            }
            catch (Exception ex) { Error(ex); }
        };
        mini = window;
        window.Show();
        return window;
    }
}
