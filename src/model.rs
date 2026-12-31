use serde::{Deserialize, Serialize};
use std::collections::HashMap;

#[derive(Clone, Copy, PartialEq, Eq, Debug, Serialize, Deserialize)]
pub enum Phase {
    Focus,
    Short,
    Long,
}

impl Phase {
    pub const ALL: [Self; 3] = [Self::Focus, Self::Short, Self::Long];
    pub fn label(self) -> &'static str {
        match self {
            Self::Focus => "Focus",
            Self::Short => "Short break",
            Self::Long => "Long break",
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug, Serialize, Deserialize)]
pub enum Status {
    Ready,
    Running,
    Paused,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskRef {
    pub id: i64,
    pub title: String,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Timer {
    pub phase: Phase,
    pub status: Status,
    pub total_ms: u64,
    pub left_ms: u64,
    pub started_ms: Option<i64>,
    pub interrupted: bool,
    pub cycles: u64,
    pub task: Option<TaskRef>,
}

impl Timer {
    pub fn new(phase: Phase, prefs: &Prefs, cycles: u64, task: Option<TaskRef>) -> Self {
        let minutes = match phase {
            Phase::Focus => prefs.focus,
            Phase::Short => prefs.short,
            Phase::Long => prefs.long,
        };
        let total_ms = u64::from(minutes) * 60_000;
        Self {
            phase,
            status: Status::Ready,
            total_ms,
            left_ms: total_ms,
            started_ms: None,
            interrupted: false,
            cycles,
            task,
        }
    }

    pub fn elapse(&mut self, ms: u64) {
        if self.status == Status::Running {
            self.left_ms = self.left_ms.saturating_sub(ms);
        }
    }

    pub fn toggle(&mut self, wall_ms: i64) {
        match self.status {
            Status::Running => {
                self.status = Status::Paused;
                self.interrupted = true;
            }
            Status::Ready | Status::Paused => {
                self.started_ms.get_or_insert(wall_ms);
                self.status = Status::Running;
            }
        }
    }

    pub fn next(&self, prefs: &Prefs, wall_ms: i64) -> Self {
        let cycles = self.cycles + u64::from(self.phase == Phase::Focus);
        let phase = if self.phase != Phase::Focus {
            Phase::Focus
        } else if cycles.is_multiple_of(u64::from(prefs.every)) {
            Phase::Long
        } else {
            Phase::Short
        };
        let mut next = Self::new(phase, prefs, cycles, self.task.clone());
        if (phase == Phase::Focus && prefs.auto_focus)
            || (phase != Phase::Focus && prefs.auto_break)
        {
            next.toggle(wall_ms);
        }
        next
    }

    pub fn display(&self) -> String {
        let sec = self.left_ms.div_ceil(1000);
        format!("{:02}:{:02}", sec / 60, sec % 60)
    }
}

#[derive(Clone, PartialEq)]
pub struct Prefs {
    pub focus: u32,
    pub short: u32,
    pub long: u32,
    pub every: u32,
    pub goal: u32,
    pub idle: u32,
    pub auto_break: bool,
    pub auto_focus: bool,
    pub on_top: bool,
    pub activity: bool,
    pub sound: bool,
    pub rain: bool,
    pub dark: bool,
    pub accent: String,
    pub tone: String,
    pub audio_file: String,
    pub telegram_token: String,
    pub telegram_chat: String,
    pub schedule: String,
    pub show_kpis: bool,
    pub show_goal: bool,
    pub show_streak: bool,
    pub show_tasks: bool,
    pub show_activity: bool,
    pub show_schedule: bool,
}

impl Prefs {
    pub fn load(map: &HashMap<String, String>, previous_goal: u32) -> Self {
        let number = |key: &str, default: u32, min, max| {
            map.get(key)
                .and_then(|v| v.parse::<u32>().ok())
                .unwrap_or(default)
                .clamp(min, max)
        };
        let flag = |key: &str, default| map.get(key).map(|v| v == "1").unwrap_or(default);
        let string =
            |key: &str, default: &str| map.get(key).cloned().unwrap_or_else(|| default.to_owned());
        Self {
            focus: number("focus_minutes", 25, 1, 180),
            short: number("short_break_minutes", 5, 1, 60),
            long: number("long_break_minutes", 15, 1, 90),
            every: number("long_break_interval", 4, 1, 12),
            goal: number("daily_goal", previous_goal, 1, 50),
            idle: number("idle_limit_minutes", 5, 0, 60),
            auto_break: flag("auto_start_breaks", false),
            auto_focus: flag("auto_start_focus", false),
            on_top: flag("always_on_top", false),
            activity: flag("activity_enabled", false),
            sound: flag("sound_enabled", true),
            rain: flag("ambient_rain", false),
            dark: string("theme", "light") == "dark",
            accent: string("accent_color", "Emerald"),
            tone: string("alarm_sound_mode", "Classic Chime"),
            audio_file: string("custom_sound_path", ""),
            telegram_token: string("telegram_token", ""),
            telegram_chat: string("telegram_chat_id", ""),
            schedule: string("schedule_image_path", ""),
            show_kpis: flag("dash_show_kpis", true),
            show_goal: flag("dash_show_goal", true),
            show_streak: flag("dash_show_streak", true),
            show_tasks: flag("dash_show_todo", true),
            show_activity: flag("dash_show_windows", true),
            show_schedule: flag("dash_show_schedule", true),
        }
    }

    pub fn values(&self) -> Vec<(&'static str, String)> {
        let flag = |v| if v { "1".into() } else { "0".into() };
        vec![
            ("focus_minutes", self.focus.to_string()),
            ("short_break_minutes", self.short.to_string()),
            ("long_break_minutes", self.long.to_string()),
            ("long_break_interval", self.every.to_string()),
            ("daily_goal", self.goal.to_string()),
            ("idle_limit_minutes", self.idle.to_string()),
            ("auto_start_breaks", flag(self.auto_break)),
            ("auto_start_focus", flag(self.auto_focus)),
            ("always_on_top", flag(self.on_top)),
            ("activity_enabled", flag(self.activity)),
            ("sound_enabled", flag(self.sound)),
            ("ambient_rain", flag(self.rain)),
            ("theme", if self.dark { "dark" } else { "light" }.into()),
            ("accent_color", self.accent.clone()),
            ("alarm_sound_mode", self.tone.clone()),
            ("custom_sound_path", self.audio_file.clone()),
            ("telegram_token", self.telegram_token.trim().into()),
            ("telegram_chat_id", self.telegram_chat.trim().into()),
            ("schedule_image_path", self.schedule.clone()),
            ("dash_show_kpis", flag(self.show_kpis)),
            ("dash_show_goal", flag(self.show_goal)),
            ("dash_show_streak", flag(self.show_streak)),
            ("dash_show_todo", flag(self.show_tasks)),
            ("dash_show_windows", flag(self.show_activity)),
            ("dash_show_schedule", flag(self.show_schedule)),
            (
                "cycle_preset",
                match (self.focus, self.short, self.long) {
                    (25, 5, 15) => "25/5",
                    (35, 10, 20) => "35/10",
                    (45, 15, 30) => "45/15",
                    _ => "Custom",
                }
                .into(),
            ),
        ]
    }
}

#[derive(Clone)]
pub struct Task {
    pub key: TaskRef,
    pub target: u32,
    pub completed: u32,
    pub priority: i32,
    pub done: bool,
}

#[derive(Default)]
pub struct Summary {
    pub cycles: u32,
    pub minutes: f64,
    pub goal: u32,
    pub streak: u32,
    pub lifetime: u32,
    pub focus_score: f64,
    pub week: Vec<(chrono::NaiveDate, f64)>,
    pub badges: Vec<(String, String, bool)>,
    pub activity: Vec<(String, String, u32)>,
}

#[derive(Clone, Default, PartialEq)]
pub struct Filter {
    pub search: String,
    pub phase: Option<Phase>,
    pub days: Option<u32>,
    pub page: usize,
}
pub const PAGE_SIZE: usize = 20;
pub struct Session {
    pub end: String,
    pub phase: String,
    pub task: String,
    pub minutes: f64,
    pub interrupted: bool,
}
