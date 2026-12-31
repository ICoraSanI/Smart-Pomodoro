using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Pomodoro;

public sealed partial class Shell : Window
{
    static readonly string[] Pages = ["Dashboard", "Focus Timer", "Calendar", "Tasks & Projects", "Activity Tracking", "Analytics", "History", "Settings"];
    static readonly string[] Icons = ["\uE80F", "\uE916", "\uE787", "\uE73A", "\uE9D9", "\uE9D2", "\uE81C", "\uE713"];
    readonly ContentControl body = new();
    StackPanel menu = new() { Spacing = 6 };
    readonly TextBlock heading = Text("Smart Pomodoro", 28, true);
    readonly TextBlock status = Text("", 13);
    readonly Border rail = new() { Padding = new(14, 24), Width = 215 };
    readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly WindowNotificationManager notices;
    Studio vm = null!;
    int page;
    bool exiting;
    bool busy;
    IBrush accent = Brushes.Teal, surface = Brushes.White, ink = Brushes.Black, muted = Brushes.Gray;
    readonly WindowIcon symbol = new(typeof(Shell).Assembly.GetManifestResourceStream("icon")!);
    public Shell()
    {
        Title = "Smart Pomodoro";
        Icon = symbol;
        Width = 1180;
        Height = 810;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        notices = new WindowNotificationManager(this) { MaxItems = 3 };
        Content = new Border { Padding = new(32), Child = Text("Opening your study space…", 22) };
        Closing += async (_, e) =>
        {
            if (exiting) return;
            if (vm == null) { (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(); return; }
            e.Cancel = true;
            try { await RequestClose(); } catch (Exception ex) { Error(ex); }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized && vm != null && vm.Flag("tray_minimize") && trayAvailable)
                Hide();
        };
        pulse.Tick += async (_, _) =>
        {
            if (busy || exiting || exitPending || handle == 0) return;
            busy = true;
            try { await vm.Tick(vm.Timer.Active && handle != 0 ? Idle() : 0, IsVisible || mini != null); await BackgroundWork(); }
            catch (Exception ex) { Error(ex); }
            finally { busy = false; }
        };
    }

    void AudioError(string error) => Dispatcher.UIThread.Post(() => vm.Message("Audio unavailable. " + error));

    public void Error(Exception ex)
    {
        if (vm == null) Content = new Border { Padding = new(30), Child = Text(ex.Message, 18) };
        else vm.Message(ex.Message);
    }

    public async Task Load(Studio studio)
    {
        vm = studio;
        DataContext = vm;
        vm.Notify += Notify;
        vm.Sound += IntervalSound;
        vm.Changed += OnTimerChanged;
        try
        {
            calendar = new CalendarSync(vm.Store, http);
            alertAudio.Error += AudioError;
            backgroundAudio.Error += AudioError;
            await vm.Reload();
            vm.ConnectedAccounts = await calendar.Accounts();
            if (vm.Plan.Mode == Mode.Adaptive) vm.SetRecommendation(await Recommendation());
            ApplyTheme();
            status.Bind(TextBlock.TextProperty, new Binding("Status"));
            var top = new DockPanel { Margin = new(0, 0, 0, 22) };
            var actions = Row(Live("Monitoring", 13), Button("Mini timer", () => Mini()));
            DockPanel.SetDock(actions, Dock.Right);
            top.Children.Add(actions);
            top.Children.Add(heading);
            var main = new DockPanel { Margin = new(26, 22) };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(status, Dock.Bottom);
            main.Children.Add(top);
            main.Children.Add(status);
            main.Children.Add(body);
            var grid = new Grid { ColumnDefinitions = new("Auto,*") };
            grid.Children.Add(rail);
            Grid.SetColumn(main, 1);
            grid.Children.Add(main);
            Content = grid;
            SizeChanged += (_, _) => ResizeRail();
            ResizeRail();
            Navigate(0);
            StartDesktop();
            if (handle != 0)
            {
                pulse.Start();
                PeriodicUpdateCheck();
            }
        }
        catch (Exception ex) { Error(ex); }
    }

    async void OnTimerChanged()
    {
        try
        {
            UpdateAmbient();
            if (!vm.Timer.Active) await vm.Reload();
            if (page == 1) planRefresh?.Invoke();
            if (IsVisible && page == 0 && !vm.Timer.Active) Navigate(page);
            if (vm.Timer.Active && vm.Plan.Mode == Mode.CalendarAware)
            {
                var conflict = await Conflict(vm.Timer.Remaining);
                if (conflict.StartsWith("Overlaps")) vm.Message(conflict);
            }
        }
        catch (Exception ex) { Error(ex); }
    }

    void ApplyTheme()
    {
        bool dark = vm.Get("theme") == "dark";
        RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Background = Brush.Parse(dark ? "#141924" : "#F2F5F9");
        surface = Brush.Parse(dark ? "#202938" : "#FFFFFF");
        ink = Brush.Parse(dark ? "#F1F6FC" : "#17253B");
        muted = Brush.Parse(dark ? "#A6B4C7" : "#56687F");
        accent = Brush.Parse(vm.Get("accent_color") switch
        {
            "Blue" => "#3464DC",
            "Violet" => "#7954C9",
            "Rose" => "#BE4069",
            "Amber" => "#AC5B10",
            _ => "#087E73"
        });
        if (dark && vm.Get("accent_color", "Emerald") == "Emerald") accent = Brush.Parse("#168F83");
        rail.Background = surface;
        heading.Foreground = ink;
        status.Foreground = muted;
    }

    void ResizeRail()
    {
        bool compact = Bounds.Width < 940;
        if (rail.Child != null && compact == (rail.Width == 76)) return;
        rail.Width = compact ? 76 : 215;
        menu = new StackPanel { Spacing = 6 };
        for (int i = 0; i < Pages.Length; i++)
        {
            int target = i;
            var content = Row(new TextBlock { Text = Icons[i], FontFamily = new("Segoe MDL2 Assets"), FontSize = 17, VerticalAlignment = VerticalAlignment.Center });
            if (!compact) content.Children.Add(Text(Pages[i], 14));
            var button = Button("", () => Navigate(target));
            button.Content = content;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Height = 44;
            button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            ToolTip.SetTip(button, Pages[i]);
            menu.Children.Add(button);
        }
        var brand = Text(compact ? "P" : "Pomodoro", 22, true);
        brand.Foreground = ink;
        brand.Margin = new(10, 0, 0, 32);
        var nav = new DockPanel();
        DockPanel.SetDock(brand, Dock.Top);
        nav.Children.Add(brand);
        var exit = Button(compact ? "×" : "Exit", async () => await Exit());
        DockPanel.SetDock(exit, Dock.Bottom);
        nav.Children.Add(exit);
        nav.Children.Add(new ScrollViewer { Content = menu });
        rail.Child = nav;
        Highlight();
    }

    void Highlight()
    {
        for (int i = 0; i < menu.Children.Count; i++)
        {
            var b = (Button)menu.Children[i];
            b.Background = i == page ? accent : Brushes.Transparent;
            b.Foreground = i == page ? Brushes.White : muted;
        }
    }

    Action? planRefresh;
    int revision;
    public async void Navigate(int index)
    {
        planRefresh = null;
        page = index;
        int version = ++revision;
        heading.Text = Pages[index];
        Highlight();
        try
        {
            Control content = index switch
            {
                0 => await Dashboard(),
                1 => TimerPage(),
                2 => await CalendarPage(),
                3 => TasksPage(),
                4 => await ActivityPage(),
                5 => await AnalyticsPage(),
                6 => await HistoryPage(),
                _ => SettingsPage()
            };
            if (version == revision) body.Content = content;
        }
        catch (Exception ex) { Error(ex); }
    }

    static TextBlock Text(string text, double size = 14, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    TextBlock Live(string property, double size = 14, bool bold = false)
    {
        var label = Text("", size, bold);
        label.Bind(TextBlock.TextProperty, new Binding(property) { Source = vm });
        return label;
    }
    static StackPanel Stack(params Control[] controls)
    {
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.AddRange(controls);
        return stack;
    }
    static StackPanel Row(params Control[] controls)
    {
        var row = Stack(controls);
        row.Orientation = Orientation.Horizontal;
        row.Spacing = 8;
        return row;
    }
    static WrapPanel Wrap(params Control[] controls)
    {
        var wrap = new WrapPanel();
        foreach (var c in controls)
        {
            c.Margin = new(0, 0, 8, 8);
            wrap.Children.Add(c);
        }
        return wrap;
    }
    static ScrollViewer Scroll(Control child) => new() { Content = child, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    Button Button(string label, Action action, bool primary = false)
    {
        var b = new Button { Content = label, Padding = new(14, 9), CornerRadius = new(8), FontSize = 14 };
        if (primary) { b.Background = accent; b.Foreground = Brushes.White; }
        b.Click += (_, _) => action();
        return b;
    }
    Button Async(string label, Func<Task> action, bool primary = false)
    {
        var b = Button(label, async () =>
        {
            try { await action(); }
            catch (Exception ex) { Error(ex); }
        }, primary);
        return b;
    }
    static TextBox Input(string label, string value = "", double width = 190) => new()
    {
        Watermark = label,
        Text = value,
        Width = width,
        HorizontalAlignment = HorizontalAlignment.Left
    };
    static ComboBox Choice(IEnumerable<string> options, string selected, double width = 155)
    {
        var box = new ComboBox { ItemsSource = options.ToArray(), Width = width };
        box.SelectedItem = selected;
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
        return box;
    }
    static string Value(ComboBox box) => box.SelectedItem?.ToString() ?? "";
    static NumericUpDown Number(int value, int min = 1, int max = 1440) => new()
    {
        Value = value,
        Minimum = min,
        Maximum = max,
        Increment = 1,
        FormatString = "0",
        Width = 110
    };
    static int Value(NumericUpDown box) => (int)(box.Value ?? box.Minimum);
    static StackPanel Field(string title, Control input) => Stack(Text(title, 13), input);
    Border Card(string title, params Control[] content)
    {
        var stack = Stack(Text(title, 17, true));
        stack.Children.AddRange(content);
        return new Border { Background = surface, CornerRadius = new(18), Padding = new(22), Child = stack, Margin = new(0, 0, 0, 14) };
    }
    ProgressBar Bar(string property)
    {
        var bar = new ProgressBar { Height = 7, Foreground = accent, Maximum = 100 };
        if (!vm.Flag("reduce_motion") && !vm.Flag("efficiency"))
            bar.Transitions = new Avalonia.Animation.Transitions {
                new Avalonia.Animation.DoubleTransition { Property=RangeBase.ValueProperty,Duration=TimeSpan.FromMilliseconds(180) }
            };
        bar.Bind(RangeBase.ValueProperty, new Binding(property) { Source = vm });
        return bar;
    }
    Control Controls(bool mini = false)
    {
        var toggle = Async("", () => vm.Control("Toggle"), true);
        toggle.Bind(ContentControl.ContentProperty, new Binding("Button") { Source = vm });
        var extend = Async("+5 min", () => vm.Control("Extend"));
        var stop = Async("Stop", () => vm.Control("Stop"));
        extend.Bind(IsEnabledProperty, new Binding("CanExtend") { Source = vm });
        stop.Bind(IsEnabledProperty, new Binding("Active") { Source = vm });
        var row = Wrap(toggle, extend, stop);
        if (!mini) row.Children.Add(Async("Reset", async () => { if (!vm.Active || await Confirm("Discard this study plan?", "Reset plan")) await vm.Control("Reset"); }));
        return row;
    }

    Control TimerDisplay()
    {
        var clock = Live("Clock", 64, true);
        clock.Foreground = vm.Get("theme") == "dark" ? ink : accent;
        var title = Live("Phase", 15, true);
        var pause = Live("PauseClock");
        pause.Bind(IsVisibleProperty, new Binding("Paused") { Source = vm });
        var block = Stack(title, clock, Bar("Progress"), Live("ProgressText"), pause, Controls());
        block.Spacing = 9;
        return block;
    }

    async Task<Control> Dashboard()
    {
        var stats = await vm.Store.Read(db => Dapper.SqlMapper.Query<(string, long)>(db,
            "select substr(ended,1,10),sum(focus) from runs where focus>0 group by 1 order by 1 desc").ToArray());
        var today = DateTime.Today;
        long day = stats.FirstOrDefault(x => x.Item1 == today.ToString("yyyy-MM-dd")).Item2;
        long week = stats.Where(x => string.CompareOrdinal(x.Item1, today.AddDays(-6).ToString("yyyy-MM-dd")) >= 0).Sum(x => x.Item2);
        var dates = stats.Select(x => x.Item1).ToHashSet();
        int streak = 0;
        for (var date = day > 0 ? today : today.AddDays(-1); dates.Contains(date.ToString("yyyy-MM-dd")); date = date.AddDays(-1)) streak++;
        var tasks = vm.Items.Where(x => x.Status != "Done").Take(4).Select(x => Text(x.Title + (x.Due == "" ? "" : "   ·   " + x.Due))).ToArray();
        ProgressBar Goal(long time, int minutes) => new() { Value = Math.Min(100, time / 600d / minutes), Height = 7, Foreground = accent };
        var taskList = tasks.Length == 0 ? Text("No open tasks") : (Control)Stack(tasks);
        var cards = new Dictionary<string, Border>
        {
            ["Timer"] = Card("Focus timer", TimerDisplay(), Button(vm.Active ? "View plan" : "Edit plan", () => Navigate(1))),
            ["Today"] = Card("Today", Text(Pomodoro.Focus.Clock(day), 36, true), Text($"of {vm.Num("day_goal", 120)} minutes"), Goal(day, vm.Num("day_goal", 120)), Text($"{streak} day streak", 16, true)),
            ["Week"] = Card("Last 7 days", Text(Pomodoro.Focus.Clock(week), 36, true), Text($"of {vm.Num("week_goal", 600)} minutes"), Goal(week, vm.Num("week_goal", 600)), Button("Analytics", () => Navigate(5))),
            ["Tasks"] = Card("Up next", taskList, Button("Manage tasks", () => Navigate(3))),
            ["Calendar"] = Card("Calendar", Text(await Upcoming()), Button("Open calendar", () => Navigate(2))),
            ["Activity"] = Card("Activity", Live("Monitoring", 18, true), Button("View activity", () => Navigate(4)))
        };
        var order = vm.Get("layout", "Timer,Today,Week,Tasks,Calendar,Activity").Split(',').Where(cards.ContainsKey).ToList();
        var panel = new WrapPanel();
        var scroll = Scroll(panel);
        void Layout()
        {
            double available = Math.Max(320, scroll.Bounds.Width - 20);
            int cols = available >= 820 ? 3 : available >= 590 ? 2 : 1;
            foreach (var name in order)
            {
                var card = cards[name];
                card.Width = available * Math.Min(cols, vm.Num("width_" + name, name == "Timer" ? 2 : 1, 1, 3)) / cols - 12;
                card.Margin = new(0, 0, 12, 12);
                card.MinHeight = vm.Num("height_" + name, 180, 120, 500);
                card.IsVisible = !vm.Flag("hide_" + name);
            }
        }
        foreach (var name in order)
        {
            var card = cards[name];
            var controls = Wrap();
            foreach (var (label, step) in new[] { ("←", -1), ("→", 1) })
                controls.Children.Add(Async(label, async () =>
                {
                    int from = order.IndexOf(name), to = Math.Clamp(from + step, 0, order.Count - 1);
                    order.RemoveAt(from);
                    order.Insert(to, name);
                    await vm.Set("layout", string.Join(",", order));
                    Navigate(0);
                }));
            controls.Children.Add(Async("Width", async () =>
            {
                await vm.Set("width_" + name, (vm.Num("width_" + name, name == "Timer" ? 2 : 1, 1, 3) % 3 + 1).ToString());
                Layout();
            }));
            controls.Children.Add(Async("Height", async () =>
            {
                await vm.Set("height_" + name, (vm.Num("height_" + name, 180) >= 420 ? 180 : vm.Num("height_" + name, 180) + 60).ToString());
                Layout();
            }));
            controls.Children.Add(Async("Hide", async () => { await vm.Set("hide_" + name, "1"); Layout(); }));
            controls.IsVisible = vm.Flag("edit_layout");
            ((StackPanel)card.Child!).Children.Add(controls);
            panel.Children.Add(card);
        }
        scroll.SizeChanged += (_, _) => Layout();
        var edit = Async(vm.Flag("edit_layout") ? "Done" : "Edit layout", async () =>
        {
            await vm.Set("edit_layout", vm.Flag("edit_layout") ? "0" : "1");
            Navigate(0);
        });
        var restore = Async("Show all", async () =>
        {
            foreach (var name in order) await vm.Set("hide_" + name, "0");
            Layout();
        });
        restore.IsVisible = vm.Flag("edit_layout");
        var tools = Row(edit, restore);
        tools.Margin = new(0, 0, 0, 12);
        DockPanel.SetDock(tools, Dock.Top);
        return new DockPanel { Children = { tools, scroll } };
    }

    Control TimerPage()
    {
        var plan = vm.Plan;
        var target = Input("Minutes", (vm.Active ? (int)Math.Ceiling(vm.Timer.Target / 60000d) : plan.Target).ToString(), 110);
        var focus = Input("Minutes", plan.Focus.ToString(), 110);
        var shortBreak = Input("Minutes", plan.Short.ToString(), 110);
        var longBreak = Input("Minutes", plan.Long.ToString(), 110);
        var every = Input("Intervals", plan.Every.ToString(), 110);
        var mode = Choice(Enum.GetNames<Mode>(), plan.Mode.ToString(), 180);
        var task = new ComboBox { ItemsSource = vm.Items.Where(x => x.Status != "Done").Prepend(new Work { Title = "General focus" }).ToArray(), Width = 220 };
        task.SelectedIndex = Math.Max(0, Array.FindIndex((Work[])task.ItemsSource!, x => x.Id == vm.Selected?.Id));
        task.IsEnabled = !vm.Active;
        var reason = Choice(vm.Get("reasons", "Manual,Call,Visitor,Other").Split(','), vm.Reason);
        reason.SelectionChanged += (_, _) => vm.Reason = Value(reason);
        var inputs = Wrap(Field("Mode", mode), Field("Task or project", task), Field("Target (min)", target),
            Field("Focus", focus), Field("Short break", shortBreak), Field("Long break", longBreak), Field("Long every", every));
        var hint = Text("");
        int? historical = vm.Adaptation;
        int Parse(TextBox field) => int.TryParse(field.Text, out int minutes) ? minutes : throw new ArgumentException("Enter whole minutes in each field.");
        Plan Read() => new(Parse(target), Parse(focus), Parse(shortBreak), Parse(longBreak), Parse(every), Enum.Parse<Mode>(Value(mode)));
        void Preview()
        {
            try
            {
                var p = Read().Recommend(historical);
                var draft = vm.Active ? vm.Timer.Copy() : Pomodoro.Focus.Create(p);
                if (draft.Active && p.Target * 60000L <= draft.Studied) { hint.Text = "New target already reached. Apply to confirm finishing."; return; }
                if (draft.Active) draft.Replan(p);
                hint.Text = $"Focus {Pomodoro.Focus.Clock(draft.Target)} · {draft.Count} intervals · " +
                    $"{draft.Steps.Count(x => x.Kind == "Short break")} short / {draft.Steps.Count(x => x.Kind == "Long break")} long breaks\n" +
                    $"Break time {Pomodoro.Focus.Clock(draft.Steps.Where(x => x.Kind != "Focus").Sum(x => (long)x.Duration))} · Total {Pomodoro.Focus.Clock(draft.Steps.Sum(x => (long)x.Duration))} · Remaining focus {Pomodoro.Focus.Clock(draft.Target - draft.Studied)} · Ends {draft.Finish:t}\n" +
                    string.Join(" → ", draft.Steps.Select(x => $"{x.Kind} {Pomodoro.Focus.Clock(x.Duration)}"));
            }
            catch (Exception) { hint.Text = "Enter valid whole minutes within the supported ranges."; }
        }
        foreach (var field in new[] { target, focus, shortBreak, longBreak, every }) field.TextChanged += (_, _) => Preview();
        async Task LoadRecommendation()
        {
            try
            {
                if (Value(mode) == "Adaptive") historical = await Recommendation();
                Preview();
            }
            catch (Exception ex) { Error(ex); }
        }
        mode.SelectionChanged += async (_, _) => await LoadRecommendation();
        task.SelectionChanged += (_, _) => Preview();
        planRefresh = () =>
        {
            task.IsEnabled = !vm.Active;
            Preview();
        };
        if (Value(mode) == "Adaptive") _ = LoadRecommendation();
        var calculate = Async("Apply plan", async () =>
        {
            var p = Read();
            p.Recommend();
            bool finish = vm.Active && p.Target * 60000L <= vm.Timer.Studied;
            if (finish && !await Confirm("You have already completed your new study target. Would you like to finish this study plan?", "Finish plan", "Continue editing")) return;
            await vm.ApplyPlan(p, (task.SelectedItem as Work)?.Attribution(vm.Items), historical, finish);
            task.IsEnabled = !vm.Active;
            Preview();
        }, true);
        var fit = Async("Fit before appointment", async () =>
        {
            var p = Read();
            var minutes = await Available(p with { Mode = Mode.CalendarAware });
            if (minutes == 0) { hint.Text = "No focus time available now."; return; }
            target.Text = Math.Min(minutes, p.Target).ToString();
        });
        fit.IsVisible = Value(mode) == "CalendarAware";
        mode.SelectionChanged += (_, _) => fit.IsVisible = Value(mode) == "CalendarAware";
        Preview();
        return Scroll(Stack(Card("Current session", TimerDisplay(), Live("Metrics"), Live("Details"),
            Row(Text("Pause reason"), reason), Text("+5 min extends this interval and the study target.")),
            Card("Study plan", inputs, Row(calculate, fit), hint, Live("Schedule"))));
    }
}
