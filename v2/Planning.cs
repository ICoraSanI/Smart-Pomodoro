using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Dapper;

namespace Pomodoro;

public sealed partial class Shell
{
    static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
    CalendarSync calendar = null!;
    DateTime date = DateTime.Today;
    string calendarView = "Agenda";
    async Task<string> Upcoming()
    {
        var items = (await calendar.Events()).Where(x => x.Until > DateTimeOffset.Now).Take(3).ToArray();
        return items.Length == 0 ? "No upcoming appointments" : string.Join("\n", items.Select(x => x.ToString()));
    }

    async Task<string> Conflict(long duration)
    {
        var now = DateTimeOffset.Now;
        var conflict = (await calendar.Events()).FirstOrDefault(e => e.Until > now && e.From < now.AddMilliseconds(duration));
        return conflict == null ? "No conflicts in the cached calendar" : $"Overlaps {conflict.Title} at {conflict.From:t}";
    }

    async Task<int> Available(Plan plan)
    {
        var now = DateTimeOffset.Now;
        var next = (await calendar.Events()).FirstOrDefault(x => x.Until > now);
        int minutes = next == null ? 1440 : Math.Clamp((int)(next.From - now).TotalMinutes, 0, 1440);
        int result = 0;
        foreach (var step in (plan with { Target = 1440 }).Recommend().Build())
        {
            var used = Math.Min(minutes, step.Duration / 60000);
            if (step.Kind == "Focus") result += used;
            minutes -= used;
            if (minutes == 0) break;
        }
        return result;
    }

    (Work Task, string Kind, Appointment? Existing)? linkedDraft;
    async Task LinkTask(Work item, string kind)
    {
        if (kind == "Deadline" && !DateTime.TryParse(item.Due, out _))
            throw new InvalidOperationException("Set a deadline on the task first.");
        var link = await calendar.Link(item.Id, kind);
        var existing = link == null ? null : await calendar.Find(link);
        if (link != null && existing == null) throw new InvalidOperationException("Linked event unavailable. Sync or remove the link first.");
        linkedDraft = (item, kind, existing);
        Navigate(2);
    }

    async Task RefreshAccountInfo()
    {
        vm.ConnectedAccounts = await calendar.Accounts();
        var preferences = await vm.Store.Settings();
        foreach (var (key, value) in preferences.Where(x => x.Key.StartsWith("account_", StringComparison.Ordinal)))
            vm.Settings[key] = value;
    }

    async Task<Control> CalendarPage()
    {
        var calendars = await calendar.Calendars();
        var events = await calendar.Events();
        await RefreshAccountInfo();
        var pending = await calendar.Pending();
        var defaultCalendar = calendars.FirstOrDefault(c => vm.Get("calendar_destination") == c.Account + "/" + c.Id) ?? calendars.First(c => c.Account == "local");
        var queue = Stack();
        foreach (var change in pending)
            queue.Children.Add(Wrap(Text(change.ToString()), Async("Use remote version", async () =>
            {
                if (!await Confirm("Discard this pending change and refresh from the provider?", "Use remote version")) return;
                await calendar.DiscardPending(change);
                await calendar.Sync();
                Navigate(2);
            }), Async("Compare versions", async () =>
            {
                var remote = await calendar.RemoteVersion(change);
                if (remote == null) throw new InvalidOperationException("Remote event unavailable. Refresh or discard the pending change.");
                if (!await Confirm($"Remote version\n{remote}\n\nLocal version\n{change}\n\nApply the local change to this remote version?", "Use local version")) return;
                await calendar.Save(change with { Version = remote.Version }, change.Pending);
                Navigate(2);
            })));
        var view = Choice(["Day", "Week", "Month", "Agenda"], calendarView);
        var selected = new CalendarDatePicker { SelectedDate = date };
        var editor = new ContentControl();
        var list = new StackPanel { Spacing = 6 };
        var filter = Wrap();
        foreach (var c in calendars)
        {
            var check = new CheckBox { Content = c.ToString(), IsChecked = c.Visible };
            check.Click += async (_, _) =>
            {
                try
                {
                    await vm.Store.Write(db => db.Execute("update calendars set visible=@visible where account=@Account and id=@Id",
                        new { visible = check.IsChecked == true, c.Account, c.Id }));
                    Navigate(2);
                }
                catch (Exception ex) { Error(ex); }
            };
            filter.Children.Add(check);
        }
        void Edit(Appointment? item, bool study = false, Work? task = null, string kind = "")
        {
            var start = kind == "Deadline" ? DateTime.Parse(task!.Due).AddHours(9) :
                item?.From.LocalDateTime ?? (study ? DateTime.Now : date.AddHours(9));
            var end = task != null ? start.AddMinutes(kind == "Deadline" ? 15 : task.Estimate) :
                item?.Until.LocalDateTime ?? start.AddMinutes(study ? vm.Timer.Remaining / 60000d : 60);
            var title = Input("Event title", task != null ? kind + " · " + task.Title :
                item?.Title ?? (study ? "Study · " + vm.Timer.Item.Title : ""), 270);
            var from = Input("YYYY-MM-DD HH:mm", start.ToString("yyyy-MM-dd HH:mm"));
            var until = Input("YYYY-MM-DD HH:mm", end.ToString("yyyy-MM-dd HH:mm"));
            var picker = new ComboBox
            {
                ItemsSource = calendars,
                SelectedIndex = item == null ? Array.IndexOf(calendars, defaultCalendar) :
                Array.FindIndex(calendars, c => c.Account == item.Account && c.Id == item.Calendar),
                IsEnabled = item == null
            };
            var actions = Row(Async("Save", async () =>
            {
                var c = (Calendar)picker.SelectedItem!;
                DateTimeOffset Parse(TextBox field)
                {
                    var value = DateTime.ParseExact(field.Text!, "yyyy-MM-dd HH:mm", null);
                    if (TimeZoneInfo.Local.IsInvalidTime(value) || TimeZoneInfo.Local.IsAmbiguousTime(value))
                        throw new InvalidDataException("Choose an unambiguous local time.");
                    return value;
                }
                var e = new Appointment(c.Account, c.Id, item?.Id ?? Guid.NewGuid().ToString("N"), title.Text!,
                    Appointment.Stamp(Parse(from)), Appointment.Stamp(Parse(until)), item?.Version ?? "", "");
                if (events.Any(other => other != item && other.Until > e.From && other.From < e.Until))
                    vm.Message("This event overlaps another appointment.");
                try
                {
                    await calendar.Save(e, c.Account == "local" ? "" : item == null || item.Pending == "Create" ? "Create" : "Edit",
                        task?.Id ?? 0, kind);
                }
                finally { Navigate(2); }
            }, true), Button("Cancel", () => editor.Content = null));
            if (item != null) actions.Children.Add(Async("Delete event", async () =>
            {
                if (!await Confirm("Delete this calendar event?", "Delete event")) return;
                try { await calendar.Save(item, "Delete"); }
                finally { Navigate(2); }
            }));
            editor.Content = Card(item == null ? "New event" : "Edit event", Wrap(title, picker),
                Wrap(Field("Starts", from), Field("Ends", until)), actions);
        }
        void Render()
        {
            list.Children.Clear();
            date = selected.SelectedDate ?? DateTime.Today;
            calendarView = Value(view);
            var first = calendarView switch
            {
                "Month" => new DateTime(date.Year, date.Month, 1),
                "Week" => date.AddDays(-((int)date.DayOfWeek + 6) % 7),
                _ => date
            };
            var end = calendarView switch
            {
                "Month" => first.AddMonths(1),
                "Week" => first.AddDays(7),
                "Day" => first.AddDays(1),
                _ => DateTime.MaxValue
            };
            var visible = events.Where(e => e.Until.LocalDateTime > first && e.From.LocalDateTime < end);
            if (calendarView == "Month")
            {
                var month = new UniformGrid { Columns = 7 };
                foreach (var name in "Mon Tue Wed Thu Fri Sat Sun".Split(' ')) month.Children.Add(Text(name));
                for (int i = 0; i < ((int)first.DayOfWeek + 6) % 7; i++) month.Children.Add(new Border());
                for (var day = first; day < end; day = day.AddDays(1))
                {
                    var d = day;
                    var count = visible.Count(e => e.From.LocalDateTime < d.AddDays(1) && e.Until.LocalDateTime > d);
                    month.Children.Add(Button($"{d.Day}  {(count == 0 ? "" : $"({count})")}", () => { selected.SelectedDate = d; view.SelectedItem = "Day"; }));
                }
                list.Children.Add(month);
            }
            foreach (var e in visible)
            {
                var row = Button(e.ToString(), () => { if (e.AllDay) vm.Message("All-day events are read-only."); else Edit(e); });
                var color = calendars.First(c => c.Account == e.Account && c.Id == e.Calendar).Color;
                if (Color.TryParse(color, out var parsed)) row.BorderBrush = new SolidColorBrush(parsed);
                row.BorderThickness = new(5, 0, 0, 0);
                list.Children.Add(row);
            }
            if (!visible.Any()) list.Children.Add(Text("No events in this period"));
        }
        selected.SelectedDateChanged += (_, _) => Render();
        view.SelectionChanged += (_, _) => Render();
        Render();
        if (linkedDraft is { } draft)
        {
            linkedDraft = null;
            Edit(draft.Existing, draft.Kind == "Study", draft.Task, draft.Kind);
        }
        var destination = new ComboBox { ItemsSource = calendars, SelectedItem = defaultCalendar };
        return Scroll(Stack(Wrap(view, selected, Button("New event", () => Edit(null), true),
            Button("Plan study", () => Edit(null, true)), Async("Sync", async () => { await SyncCalendars(); Navigate(2); })),
            Wrap(Field("Default destination", destination), Async("Save destination", async () =>
            {
                var selectedCalendar = (Calendar)destination.SelectedItem!;
                await vm.Set("calendar_destination", selectedCalendar.Account + "/" + selectedCalendar.Id);
                Navigate(2);
            })), filter, editor, queue, Card("Appointments", list), Card("Calendar accounts", AccountControls(vm.ConnectedAccounts))));
    }

    Control AccountControls(Account[] accounts)
    {
        async Task SignIn(string provider, string? reconnect = null)
        {
            var config = CalendarSync.Configuration(provider);
            using var cancel = new CancellationTokenSource();
            var dialog = new Window { Title = "Calendar sign-in", Width = 400, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var waiting = Stack(Text("Complete sign-in in your browser."), Button("Cancel", dialog.Close));
            waiting.Margin = new(20);
            dialog.Content = waiting;
            dialog.Closed += (_, _) => cancel.Cancel();
            _ = dialog.ShowDialog(this);
            try { await calendar.Connect(provider, config.Client, config.CompatibilityValue, reconnect, cancel.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            finally { dialog.Close(); }
            await RefreshAccountInfo();
            Navigate(page);
        }
        var accountPanel = Stack(Wrap(Async("Sign in with Google", () => SignIn("Google")),
            Async("Sign in with Microsoft", () => SignIn("Microsoft"))));
        foreach (var account in accounts)
            accountPanel.Children.Add(Wrap(Text(account.Provider + "  " + vm.Get("account_name:" + account.Id, account.Id[..Math.Min(6, account.Id.Length)]) +
                "\n" + vm.Get("account_status:" + account.Id, "Ready to sync") + " · " + vm.Get("account_sync:" + account.Id, "No successful sync yet")),
                Async("Reconnect", () => SignIn(account.Provider, account.Id)),
                Async("Disconnect", async () =>
                {
                    if (!await Confirm("Disconnect this account? Online events will not be deleted.", "Disconnect")) return;
                    await calendar.Disconnect(account);
                    vm.ConnectedAccounts = await calendar.Accounts();
                    Navigate(page);
                })));
        accountPanel.Children.Add(Async("Sync calendars", async () => { await SyncCalendars(); Navigate(page); }));
        return accountPanel;
    }

    string taskView = "List";
    Control TasksPage()
    {
        var search = Input("Search titles, subjects or tags");
        var view = Choice(["List", "Kanban", "Calendar"], taskView);
        var sort = Choice(["Priority", "Deadline", "Title"], "Priority");
        var filter = Choice(["All", "To do", "In progress", "Done"], "All");
        var editor = new ContentControl();
        var list = new ContentControl();
        var statuses = new[] { "To do", "In progress", "Done" };
        async Task Save(Work item)
        {
            bool completed = item.Status == "Done" && !vm.Items.Any(x => x.Id == item.Id && x.Status == "Done");
            await item.Save(vm.Store);
            if (completed) PlayAlert("task_sound");
            await vm.Reload();
            editor.Content = null;
            Render();
        }
        void Edit(Work item)
        {
            var title = Input("Title", item.Title, 260);
            var kind = Choice(["Task", "Assignment", "Exam", "Project", "Subject", "Course", "Subtask"], item.Kind);
            var parent = new ComboBox { ItemsSource = vm.Items.Where(x => x.Id != item.Id).Prepend(new Work { Title = "None" }).ToArray(), Width = 180 };
            parent.SelectedIndex = Math.Max(0, Array.FindIndex((Work[])parent.ItemsSource!, x => x.Id == item.Parent));
            var subject = Input("Subject or course", item.Subject);
            var project = Input("Project", item.Project);
            var tags = Input("Tags", item.Tags);
            var due = new CalendarDatePicker { SelectedDate = DateTime.TryParse(item.Due, out var deadline) ? deadline : null };
            var priority = Choice(["Low", "Normal", "High"], new[] { "Low", "Normal", "High" }[Math.Clamp(item.Priority, 0, 2)]);
            var repeat = Choice(["None", "Daily", "Weekly", "Monthly"], item.Recurrence);
            var state = Choice(statuses, item.Status);
            var estimate = Number(item.Estimate, 1, 100000);
            editor.Content = Card(item.Id == 0 ? "New item" : "Edit item", Wrap(title, kind, Field("Parent", parent)),
                Wrap(subject, project, tags), Wrap(Field("Deadline", due), Field("Priority", priority),
                Field("Repeat", repeat), Field("Status", state), Field("Minutes", estimate)),
                Row(Async("Save", () => Save(item with
                {
                    Title = title.Text?.Trim() ?? "",
                    Kind = Value(kind),
                    Parent = ((Work)parent.SelectedItem!).Id,
                    Subject = subject.Text ?? "",
                    Project = project.Text ?? "",
                    Tags = tags.Text ?? "",
                    Due = due.SelectedDate?.ToString("yyyy-MM-dd") ?? "",
                    Priority = priority.SelectedIndex,
                    Recurrence = Value(repeat),
                    Status = Value(state),
                    Estimate = Value(estimate)
                }), true),
                    Button("Cancel", () => editor.Content = null)));
        }
        void Render()
        {
            taskView = Value(view);
            var items = vm.Items.Where(t => (Value(filter) == "All" || t.Status == Value(filter)) &&
                (t.Title + " " + t.Project + " " + t.Subject + " " + t.Tags).Contains(search.Text ?? "", StringComparison.CurrentCultureIgnoreCase));
            if (Value(sort) == "Title") items = items.OrderBy(t => t.Title);
            if (Value(sort) == "Deadline" || taskView == "Calendar") items = items.OrderBy(t => t.Due);
            Control Tile(Work item)
            {
                var actual = vm.Items.Where(t => t.Parent == item.Id).Sum(t => t.Actual) + item.Actual;
                var buttons = Wrap(Button("Edit", () => Edit(item)), Async(item.Status == "Done" ? "Reopen" : "Move to " + statuses[Array.IndexOf(statuses, item.Status) + 1],
                    () => Save(item with { Status = statuses[(Array.IndexOf(statuses, item.Status) + 1) % 3] })));
                buttons.Children.Add(Async("Add task to calendar", () => LinkTask(item, "Task")));
                if (item.Due != "") buttons.Children.Add(Async("Add deadline to calendar", () => LinkTask(item, "Deadline")));
                buttons.Children.Add(Async("Schedule study session", () => LinkTask(item, "Study")));
                buttons.Children.Add(Async("Manage calendar links", async () =>
                {
                    var links = Stack();
                    foreach (var kind in new[] { "Task", "Deadline", "Study" })
                    {
                        if (await calendar.Link(item.Id, kind) == null) continue;
                        links.Children.Add(Wrap(Text(kind), Async("Update linked calendar event", () => LinkTask(item, kind)),
                            Async("Remove calendar link", async () =>
                            {
                                await calendar.Unlink(item.Id, kind);
                                editor.Content = null;
                                vm.Message("Link removed. The event remains on the calendar.");
                            })));
                    }
                    if (links.Children.Count == 0) links.Children.Add(Text("No linked events"));
                    editor.Content = Card(item.Title, links, Button("Close", () => editor.Content = null));
                }));
                var context = string.Join("  ·  ", new[] { item.Kind, item.Subject, item.Project, item.Tags, item.Due }.Where(x => x != ""));
                return Card(item.Title, Text(context), Text($"{item.Status}   ·   {actual:0.#} / {item.Estimate} min"),
                    new ProgressBar { Value = Math.Min(100, actual * 100 / Math.Max(1, item.Estimate)), Foreground = accent }, buttons);
            }
            if (taskView == "Kanban")
            {
                var board = new UniformGrid { Columns = Bounds.Width < 940 ? 1 : 3 };
                foreach (var state in statuses)
                {
                    var column = Stack(Text(state, 17, true));
                    column.Margin = new(0, 0, 12, 0);
                    foreach (var item in items.Where(i => i.Status == state)) column.Children.Add(Tile(item));
                    board.Children.Add(column);
                }
                list.Content = board;
            }
            else if (taskView == "Calendar") list.Content = Stack(items.GroupBy(i => i.Due).Select(group =>
                Stack(Text(group.Key == "" ? "No deadline" : group.Key, 18, true), Stack(group.Select(Tile).ToArray()))).ToArray());
            else list.Content = Stack(items.Select(Tile).ToArray());
        }
        search.TextChanged += (_, _) => Render();
        foreach (var box in new[] { view, sort, filter }) box.SelectionChanged += (_, _) => Render();
        Render();
        return Scroll(Stack(Wrap(search, view, sort, filter, Button("New item", () => Edit(new Work()), true)), editor, list));
    }
}
