mod focus;
mod pages;
mod settings;
mod style;

use crate::{
    audio,
    desktop::{self, Tray, TrayAction},
    engine::Engine,
    model::*,
};
use anyhow::Result;
use chrono::Local;
use eframe::egui::*;
use std::{
    path::PathBuf,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
        mpsc::{self, Receiver, Sender},
    },
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
use style::*;

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
enum Page {
    Focus,
    Tasks,
    Insights,
    History,
    Settings,
}
impl Page {
    const ALL: [Page; 5] = [
        Self::Focus,
        Self::Tasks,
        Self::Insights,
        Self::History,
        Self::Settings,
    ];
    fn label(self) -> &'static str {
        match self {
            Self::Focus => "Focus",
            Self::Tasks => "Tasks",
            Self::Insights => "Insights",
            Self::History => "History",
            Self::Settings => "Settings",
        }
    }
}

#[derive(Clone)]
enum Pick {
    Schedule,
    Audio,
    Export(Filter),
    Backup,
}
enum Event {
    File(Pick, Option<PathBuf>),
    Message(String, bool),
    Show,
}
#[derive(Clone)]
enum Confirm {
    Reset(Phase, Option<i64>),
    Delete(TaskRef),
}
struct Editor {
    id: Option<i64>,
    name: String,
    target: u32,
    priority: i32,
}
impl Default for Editor {
    fn default() -> Self {
        Self {
            id: None,
            name: String::new(),
            target: 1,
            priority: 1,
        }
    }
}

pub struct App {
    _instance: desktop::Instance,
    core: Arc<Mutex<Engine>>,
    _tray: Tray,
    worker: Option<JoinHandle<()>>,
    stop: Arc<AtomicBool>,
    events: Receiver<Event>,
    send: Sender<Event>,
    page: Page,
    summary: Summary,
    tasks: Vec<Task>,
    seen: u64,
    draft: Prefs,
    styled: (bool, String),
    topmost: bool,
    brand: TextureHandle,
    filter: Filter,
    history_key: Option<(u64, Filter)>,
    history: Vec<Session>,
    history_count: usize,
    editor: Editor,
    show_done: bool,
    task_search: String,
    confirm: Option<Confirm>,
    edit_goal: Option<u32>,
    schedule: Option<TextureHandle>,
    schedule_path: String,
    large_schedule: bool,
    picking: bool,
    activity_mode: String,
}

fn handle(c: &mut Engine, result: Result<()>) {
    if let Err(e) = result {
        c.error(e);
    }
}
fn action(c: &mut Engine, f: impl FnOnce(&mut Engine) -> Result<()>) {
    let result = f(c);
    handle(c, result);
}

impl App {
    pub fn new(
        ctx: &Context,
        core: Engine,
        instance: desktop::Instance,
        icon: &IconData,
    ) -> Result<Self> {
        fonts(ctx);
        theme(ctx, &core.prefs);
        let brand = ctx.load_texture(
            "Smart Pomodoro icon",
            ColorImage::from_rgba_unmultiplied(
                [icon.width as usize, icon.height as usize],
                &icon.rgba,
            ),
            TextureOptions::LINEAR,
        );
        let summary = core.store.summary(core.day)?;
        let tasks = core.store.tasks()?;
        let draft = core.prefs.clone();
        let topmost = draft.on_top;
        let styled = (draft.dark, draft.accent.clone());
        let (tray_tx, tray_rx) = mpsc::channel();
        let tray = Tray::new(ctx, tray_tx, &instance.title)?;
        let icon = tray.icon();
        let (send, events) = mpsc::channel();
        let core = Arc::new(Mutex::new(core));
        let stop = Arc::new(AtomicBool::new(false));
        let worker = worker(
            ctx.clone(),
            core.clone(),
            stop.clone(),
            icon,
            tray_rx,
            send.clone(),
        );
        Ok(Self {
            _instance: instance,
            core,
            _tray: tray,
            worker: Some(worker),
            stop,
            events,
            send,
            page: Page::Focus,
            summary,
            tasks,
            seen: 0,
            draft,
            styled,
            topmost,
            brand,
            filter: Filter::default(),
            history_key: None,
            history: vec![],
            history_count: 0,
            editor: Editor::default(),
            show_done: false,
            task_search: String::new(),
            confirm: None,
            edit_goal: None,
            schedule: None,
            schedule_path: String::new(),
            large_schedule: false,
            picking: false,
            activity_mode: "Focus".into(),
        })
    }

    fn refresh(&mut self, c: &Engine) -> Result<()> {
        if self.seen != c.revision {
            self.summary = c.store.summary(c.day)?;
            self.tasks = c.store.tasks()?;
            self.seen = c.revision;
        }
        Ok(())
    }

    fn request_reset(&mut self, c: &mut Engine, phase: Phase) {
        if c.timer.status == Status::Ready {
            action(c, |c| c.reset(phase));
        } else {
            self.confirm = Some(Confirm::Reset(phase, c.timer.started_ms));
        }
    }

    fn dialogs(&mut self, ctx: &Context, c: &mut Engine, p: Palette) {
        if let Some(confirm) = self.confirm.clone() {
            let result = Modal::new(Id::new("confirm action")).show(ctx, |ui| {
                ui.set_width(330.0);
                let (title, details, button) = match &confirm {
                    Confirm::Reset(phase, _) => (
                        "Discard this session?",
                        format!(
                            "The current timer will reset to a fresh {} session.",
                            phase.label().to_lowercase()
                        ),
                        "Discard session",
                    ),
                    Confirm::Delete(task) => (
                        "Delete task?",
                        format!(
                            "Remove “{}” from the planner? Its session history stays available.",
                            task.title
                        ),
                        "Delete task",
                    ),
                };
                ui.label(heading(title, 21.0, p.text));
                ui.label(details);
                ui.horizontal(|ui| {
                    if ui.button("Cancel").clicked() {
                        self.confirm = None;
                    }
                    if primary(ui, button, p).clicked() {
                        action(c, |c| match &confirm {
                            Confirm::Reset(phase, started) if c.timer.started_ms == *started => {
                                c.reset(*phase)
                            }
                            Confirm::Reset(_, _) => Ok(()),
                            Confirm::Delete(task) => {
                                c.store
                                    .conn
                                    .execute("DELETE FROM tasks WHERE id=?", [task.id])?;
                                c.revision += 1;
                                c.reconcile_task()
                            }
                        });
                        self.confirm = None;
                    }
                });
            });
            if result.should_close() {
                self.confirm = None;
            }
        }
        if let Some(mut target) = self.edit_goal {
            let result = Modal::new(Id::new("edit goal")).show(ctx, |ui| {
                ui.set_width(292.0);
                ui.label(heading("Daily focus goal", 21.0, p.text));
                ui.horizontal(|ui| {
                    ui.add(DragValue::new(&mut target).range(1..=50));
                    ui.label("sessions per day");
                });
                self.edit_goal = Some(target);
                ui.horizontal(|ui| {
                    if ui.button("Cancel").clicked() {
                        self.edit_goal = None;
                    }
                    if primary(ui, "Set goal", p).clicked() {
                        let mut prefs = c.prefs.clone();
                        prefs.goal = target;
                        action(c, |c| c.configure(prefs));
                        self.draft.goal = c.prefs.goal;
                        self.edit_goal = None;
                    }
                });
            });
            if result.should_close() {
                self.edit_goal = None;
            }
        }
        if self.large_schedule
            && let Some(tex) = &self.schedule
        {
            let result = Modal::new(Id::new("schedule preview")).show(ctx, |ui| {
                let scale = (ctx.screen_rect().width() * 0.8 / tex.size_vec2().x)
                    .min(ctx.screen_rect().height() * 0.74 / tex.size_vec2().y)
                    .min(1.0);
                ui.image((tex.id(), tex.size_vec2() * scale));
                if ui.button("Close preview").clicked() {
                    self.large_schedule = false;
                }
            });
            if result.should_close() {
                self.large_schedule = false;
            }
        }
    }

    fn pick(&mut self, ctx: &Context, kind: Pick) {
        if self.picking {
            return;
        }
        self.picking = true;
        let sender = self.send.clone();
        let ctx = ctx.clone();
        thread::spawn(move || {
            let dialog = rfd::FileDialog::new();
            let path = match &kind {
                Pick::Schedule => dialog
                    .add_filter("Schedule images", &["png", "jpg", "jpeg", "webp", "bmp"])
                    .pick_file(),
                Pick::Audio => dialog
                    .add_filter("Alarm audio", &["mp3", "wav"])
                    .pick_file(),
                Pick::Export(_) => dialog
                    .add_filter("CSV", &["csv"])
                    .set_file_name("pomodoro-sessions.csv")
                    .save_file(),
                Pick::Backup => dialog
                    .add_filter("SQLite database", &["sqlite3"])
                    .set_file_name(format!(
                        "pomodoro-backup-{}.sqlite3",
                        Local::now().format("%Y-%m-%d")
                    ))
                    .save_file(),
            };
            let _ = sender.send(Event::File(kind, path));
            ctx.request_repaint();
        });
    }

    fn process_events(&mut self, ctx: &Context, c: &mut Engine) -> Result<()> {
        while let Ok(event) = self.events.try_recv() {
            match event {
                Event::Show => self.page = Page::Focus,
                Event::Message(text, error) => c.message = Some((text, error, Instant::now())),
                Event::File(kind, path) => {
                    self.picking = false;
                    let Some(path) = path else {
                        continue;
                    };
                    match kind {
                        Pick::Audio => {
                            self.draft.audio_file = path.to_string_lossy().into();
                            self.draft.tone = "Custom Audio".into();
                        }
                        Pick::Export(f) => {
                            c.store.export(&path, &f, c.day)?;
                            c.note(format!("Exported sessions to {}", path.display()));
                        }
                        Pick::Backup => {
                            c.store.backup(&path)?;
                            c.note(format!("Backup saved to {}", path.display()));
                        }
                        Pick::Schedule => {
                            let image = desktop::load_schedule(&path)?;
                            let folder = c.store.directory.join("uploads");
                            std::fs::create_dir_all(&folder)?;
                            let ext = path.extension().and_then(|s| s.to_str()).unwrap_or("png");
                            let mut temp = tempfile::Builder::new()
                                .prefix("schedule-")
                                .suffix(&format!(".{ext}"))
                                .tempfile_in(&folder)?;
                            std::io::copy(&mut std::fs::File::open(&path)?, temp.as_file_mut())?;
                            let (_, saved) = temp.keep()?;
                            let mut prefs = c.prefs.clone();
                            prefs.schedule = std::path::Path::new("uploads")
                                .join(saved.file_name().expect("named schedule file"))
                                .to_string_lossy()
                                .into();
                            c.configure(prefs)?;
                            self.draft.schedule = c.prefs.schedule.clone();
                            self.schedule_path = c.prefs.schedule.clone();
                            self.schedule = Some(ctx.load_texture(
                                "Schedule image",
                                image,
                                TextureOptions::LINEAR,
                            ));
                            c.note("Schedule image saved.");
                        }
                    }
                }
            }
        }
        Ok(())
    }
}

fn send_telegram(ctx: Context, events: Sender<Event>, prefs: &Prefs, message: String, test: bool) {
    let (token, chat) = (prefs.telegram_token.clone(), prefs.telegram_chat.clone());
    thread::spawn(move || {
        let reply = match desktop::telegram(&token, &chat, &message) {
            Ok(()) if test => Some(("Test alert delivered.".into(), false)),
            Ok(()) => None,
            Err(e) => Some((format!("{e:#}"), true)),
        };
        if let Some((text, error)) = reply {
            let _ = events.send(Event::Message(text, error));
            ctx.request_repaint();
        }
    });
}

fn worker(
    ctx: Context,
    core: Arc<Mutex<Engine>>,
    stop: Arc<AtomicBool>,
    icon: desktop::TrayIcon,
    tray_rx: Receiver<TrayAction>,
    events: Sender<Event>,
) -> JoinHandle<()> {
    thread::spawn(move || {
        let mut last_tip = String::new();
        let mut raining = false;
        let mut quiet_until = Instant::now();
        while !stop.load(Ordering::Acquire) {
            let mut repaint = false;
            {
                let mut c = core.lock().unwrap_or_else(|e| e.into_inner());
                for event in tray_rx.try_iter() {
                    match event {
                        TrayAction::Toggle => action(&mut c, Engine::toggle),
                        TrayAction::Show => {
                            let _ = events.send(Event::Show);
                        }
                    }
                    repaint = true;
                }
                let now = Instant::now();
                let revision = c.revision;
                let tick = c.tick(now, Local::now(), desktop::idle_ms());
                let rain = c.prefs.rain
                    && c.timer.phase == Phase::Focus
                    && c.timer.status == Status::Running;
                if raining && !rain {
                    audio::rain(false);
                    raining = false;
                }
                match tick {
                    Ok(Some(notice)) => {
                        c.note(format!("{} · {}", notice.title, notice.text));
                        icon.notify(notice.title, &notice.text);
                        if c.prefs.sound {
                            if let Err(e) = audio::alarm(&c.prefs) {
                                c.error(e);
                            }
                            quiet_until = now + Duration::from_secs(2);
                            raining = false;
                        }
                        if !c.prefs.telegram_token.is_empty() && !c.prefs.telegram_chat.is_empty() {
                            send_telegram(
                                ctx.clone(),
                                events.clone(),
                                &c.prefs,
                                format!("{}\n{}", notice.title, notice.text),
                                false,
                            );
                        }
                        repaint = true;
                    }
                    Ok(None) => {}
                    Err(e) => {
                        c.error(e);
                        repaint = true;
                    }
                }
                if rain && !raining && now >= quiet_until {
                    audio::rain(true);
                    raining = true;
                }
                let timer = c.live(now);
                let tip = format!(
                    "Smart Pomodoro · {} · {} · {:?}",
                    timer.phase.label(),
                    timer.display(),
                    timer.status
                );
                if tip != last_tip {
                    icon.tooltip(&tip);
                    last_tip = tip;
                    repaint = true;
                }
                repaint |= c.revision != revision;
            }
            if repaint {
                ctx.request_repaint();
            }
            thread::park_timeout(Duration::from_millis(250));
        }
        if raining {
            audio::rain(false);
        }
    })
}

impl eframe::App for App {
    fn update(&mut self, ctx: &Context, _: &mut eframe::Frame) {
        let shared = self.core.clone();
        let mut c = shared.lock().unwrap_or_else(|e| e.into_inner());
        let result = self.process_events(ctx, &mut c);
        handle(&mut c, result);
        let result = self.refresh(&c);
        handle(&mut c, result);
        if self.styled != (c.prefs.dark, c.prefs.accent.clone()) {
            theme(ctx, &c.prefs);
            self.styled = (c.prefs.dark, c.prefs.accent.clone());
        }
        if self.topmost != c.prefs.on_top {
            self.topmost = c.prefs.on_top;
            ctx.send_viewport_cmd(ViewportCommand::WindowLevel(if self.topmost {
                WindowLevel::AlwaysOnTop
            } else {
                WindowLevel::Normal
            }));
        }
        let p = Palette::from(&c.prefs);
        if self.confirm.is_none()
            && self.edit_goal.is_none()
            && !self.large_schedule
            && !self.picking
        {
            if ctx.input_mut(|i| i.consume_key(Modifiers::CTRL, Key::Space)) {
                action(&mut c, Engine::toggle);
            }
            if ctx.input_mut(|i| i.consume_key(Modifiers::CTRL, Key::R)) {
                let phase = c.timer.phase;
                self.request_reset(&mut c, phase);
            }
        }
        if ctx.screen_rect().width() >= 860.0 {
            SidePanel::left("navigation")
                .exact_width(169.0)
                .resizable(false)
                .show_separator_line(false)
                .frame(
                    Frame::new()
                        .fill(Color32::from_rgb(25, 48, 41))
                        .inner_margin(Margin::symmetric(13, 20)),
                )
                .show(ctx, |ui| {
                    ui.horizontal(|ui| {
                        ui.image((self.brand.id(), vec2(34.0, 34.0)));
                        ui.vertical(|ui| {
                            ui.spacing_mut().item_spacing.y = -1.0;
                            ui.label(heading("Smart", 14.0, Color32::from_gray(207)));
                            ui.label(heading("Pomodoro", 20.0, Color32::WHITE));
                        });
                    });
                    ui.add_space(33.0);
                    for page in [Page::Focus, Page::Tasks, Page::Insights, Page::History] {
                        if nav(ui, page, self.page == page).clicked() {
                            self.page = page;
                        }
                    }
                    ui.with_layout(Layout::bottom_up(Align::Min), |ui| {
                        if nav(ui, Page::Settings, self.page == Page::Settings).clicked() {
                            self.page = Page::Settings;
                        }
                    });
                });
        } else {
            TopBottomPanel::top("compact navigation")
                .frame(Frame::new().fill(p.panel).inner_margin(8))
                .show(ctx, |ui| {
                    ui.horizontal_wrapped(|ui| {
                        for page in Page::ALL {
                            if pill(ui, page.label(), page == self.page, p).clicked() {
                                self.page = page;
                            }
                        }
                    });
                });
        }
        if let Some((text, error, time)) = &c.message
            && (*error || time.elapsed() < Duration::from_secs(7))
        {
            let mut dismiss = false;
            TopBottomPanel::bottom("status")
                .frame(Frame::new().fill(p.tint).inner_margin(8))
                .show(ctx, |ui| {
                    ui.horizontal_wrapped(|ui| {
                        if ui.small_button("Dismiss").clicked() {
                            dismiss = true;
                        }
                        ui.label(RichText::new(text).color(if *error && !c.prefs.dark {
                            Color32::DARK_RED
                        } else {
                            p.text
                        }));
                    });
                });
            if dismiss {
                c.message = None;
            } else {
                ctx.request_repaint_after(Duration::from_secs(7));
            }
        }
        CentralPanel::default()
            .frame(
                Frame::new()
                    .fill(p.bg)
                    .inner_margin(Margin::symmetric(22, 17)),
            )
            .show(ctx, |ui| {
                ui.horizontal_wrapped(|ui| {
                    ui.label(heading(
                        if self.page == Page::Focus {
                            "Focus desk"
                        } else {
                            self.page.label()
                        },
                        30.0,
                        p.text,
                    ));
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        ui.label(small(c.day.format("%A, %B %-d").to_string(), p.muted));
                    });
                });
                ui.add_space(7.0);
                ScrollArea::vertical()
                    .id_salt(self.page)
                    .auto_shrink([false, false])
                    .show(ui, |ui| {
                        ui.set_width(ui.available_width());
                        match self.page {
                            Page::Focus => self.focus(ui, &mut c, p),
                            Page::Tasks => self.tasks_page(ui, &mut c, p),
                            Page::History => self.history_page(ui, &mut c, p),
                            Page::Insights => self.insights(ui, &mut c, p),
                            Page::Settings => self.settings(ui, &mut c, p),
                        }
                        ui.add_space(10.0);
                    });
            });
        self.dialogs(ctx, &mut c, p);
    }

    fn on_exit(&mut self, _: Option<&eframe::glow::Context>) {
        self.stop.store(true, Ordering::Release);
        if let Some(worker) = self.worker.take() {
            worker.thread().unpark();
            let _ = worker.join();
        }
        let mut c = self.core.lock().unwrap_or_else(|e| e.into_inner());
        if let Err(e) = c.close() {
            rfd::MessageDialog::new()
                .set_title("Saving Smart Pomodoro")
                .set_description(format!("{e:#}"))
                .show();
        }
    }
}
