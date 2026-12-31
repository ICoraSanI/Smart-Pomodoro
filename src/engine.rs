use crate::{
    desktop,
    model::*,
    store::{Store, ensure_day, write_timer},
};
use anyhow::{Result, ensure};
use chrono::{DateTime, Local, NaiveDate};
use std::time::{Duration, Instant};

pub struct Notice {
    pub title: &'static str,
    pub text: String,
}
pub struct Engine {
    pub store: Store,
    pub prefs: Prefs,
    pub timer: Timer,
    pub day: NaiveDate,
    pub revision: u64,
    pub message: Option<(String, bool, Instant)>,
    anchor: Instant,
    activity_at: Instant,
}

impl Engine {
    pub fn open(store: Store) -> Result<Self> {
        let prefs = store.prefs()?;
        let day = Local::now().date_naive();
        ensure_day(&store.conn, day, prefs.goal)?;
        let mut timer = store
            .timer()?
            .unwrap_or_else(|| Timer::new(Phase::Focus, &prefs, 0, None));
        let recovered = timer.status == Status::Running;
        if recovered {
            timer.status = Status::Paused;
            write_timer(&store.conn, &timer)?;
        }
        let now = Instant::now();
        let mut engine = Self {
            store,
            prefs,
            timer,
            day,
            revision: 0,
            message: None,
            anchor: now,
            activity_at: now,
        };
        engine.reconcile_task()?;
        if recovered {
            engine.note("Session recovered at the last checkpoint. Press Resume when ready.");
        }
        Ok(engine)
    }

    pub fn note(&mut self, text: impl Into<String>) {
        self.message = Some((text.into(), false, Instant::now()));
    }
    pub fn error(&mut self, e: anyhow::Error) {
        self.message = Some((format!("{e:#}"), true, Instant::now()));
    }

    pub fn live(&self, now: Instant) -> Timer {
        let mut timer = self.timer.clone();
        timer.elapse(now.saturating_duration_since(self.anchor).as_millis() as u64);
        timer
    }

    fn set(&mut self, timer: Timer, now: Instant) -> Result<()> {
        write_timer(&self.store.conn, &timer)?;
        self.timer = timer;
        self.anchor = now;
        Ok(())
    }

    pub fn toggle(&mut self) -> Result<()> {
        let now = Instant::now();
        let mut t = self.live(now);
        if t.left_ms == 0 {
            return Ok(());
        }
        t.toggle(Local::now().timestamp_millis());
        self.set(t, now)?;
        self.activity_at = now;
        Ok(())
    }

    pub fn reset(&mut self, phase: Phase) -> Result<()> {
        let mut t = Timer::new(
            phase,
            &self.prefs,
            self.timer.cycles,
            self.timer.task.clone(),
        );
        self.refresh_task_ref(&mut t)?;
        self.set(t, Instant::now())?;
        self.activity_at = Instant::now();
        Ok(())
    }

    pub fn extend(&mut self) -> Result<()> {
        let now = Instant::now();
        let mut t = self.live(now);
        ensure!(
            t.left_ms > 0 && t.total_ms < 24 * 3600 * 1000,
            "The session cannot be extended further."
        );
        t.left_ms += 300_000;
        t.total_ms += 300_000;
        self.set(t, now)
    }

    pub fn select_task(&mut self, task: Option<TaskRef>) -> Result<()> {
        ensure!(
            self.timer.phase != Phase::Focus || self.timer.status == Status::Ready,
            "Finish or reset this focus session to change tasks."
        );
        let now = Instant::now();
        let mut t = self.live(now);
        t.task = task;
        self.set(t, now)
    }

    fn refresh_task_ref(&self, t: &mut Timer) -> Result<()> {
        if let Some(selected) = &t.task {
            t.task = self
                .store
                .tasks()?
                .into_iter()
                .find(|task| !task.done && task.key.id == selected.id)
                .map(|t| t.key);
        }
        Ok(())
    }

    pub fn reconcile_task(&mut self) -> Result<()> {
        if self.timer.phase == Phase::Focus && self.timer.status != Status::Ready {
            return Ok(());
        }
        let now = Instant::now();
        let mut t = self.live(now);
        self.refresh_task_ref(&mut t)?;
        if t.task != self.timer.task {
            self.set(t, now)?;
        }
        Ok(())
    }

    pub fn configure(&mut self, prefs: Prefs) -> Result<()> {
        let now = Instant::now();
        let mut t = self.live(now);
        if t.status == Status::Ready {
            let old = Timer::new(t.phase, &self.prefs, t.cycles, None);
            let fresh = Timer::new(t.phase, &prefs, t.cycles, t.task.clone());
            if old.total_ms != fresh.total_ms {
                t = fresh;
            }
        }
        self.store.save_prefs(&prefs, self.day, &t)?;
        self.prefs = prefs;
        self.timer = t;
        self.anchor = now;
        self.revision += 1;
        Ok(())
    }

    pub fn tick(
        &mut self,
        now: Instant,
        wall: DateTime<Local>,
        idle_ms: Option<u64>,
    ) -> Result<Option<Notice>> {
        let day = wall.date_naive();
        if self.day != day {
            ensure_day(&self.store.conn, day, self.prefs.goal)?;
            self.day = day;
            self.revision += 1;
        }
        if self.timer.status != Status::Running {
            return Ok(None);
        }
        let elapsed = now.saturating_duration_since(self.anchor);
        let t = self.live(now);
        if self.timer.phase == Phase::Focus
            && self.prefs.idle > 0
            && let Some(over) =
                idle_ms.and_then(|ms| ms.checked_sub(u64::from(self.prefs.idle) * 60_000))
        {
            let mut active = self.timer.clone();
            active.elapse((elapsed.as_millis() as u64).saturating_sub(over));
            if active.left_ms > 0 {
                active.status = Status::Paused;
                active.interrupted = true;
                self.set(active, now)?;
                return Ok(Some(Notice {
                    title: "Focus paused",
                    text: "Your idle limit was reached. Resume when you return.".into(),
                }));
            }
        }
        if t.left_ms == 0 {
            let now_ms = wall.timestamp_millis();
            let overshoot = (elapsed.as_millis() as u64).saturating_sub(self.timer.left_ms) as i64;
            let mut next = t.next(&self.prefs, now_ms);
            self.refresh_task_ref(&mut next)?;
            let badges = self
                .store
                .finish(&t, &next, now_ms - overshoot, self.prefs.goal)?;
            let title = if t.phase == Phase::Focus {
                "Focus complete"
            } else {
                "Break complete"
            };
            let mut text = if t.phase == Phase::Focus {
                format!(
                    "{} minutes on {}. {} is next.",
                    t.total_ms / 60_000,
                    t.task.as_ref().map_or("General Focus", |r| &r.title),
                    next.phase.label()
                )
            } else {
                "Time for your next focus session.".into()
            };
            if !badges.is_empty() {
                text.push_str(&format!(" Earned {}.", badges.join(", ")));
            }
            self.timer = next;
            self.anchor = now;
            self.activity_at = now;
            self.revision += 1;
            return Ok(Some(Notice { title, text }));
        }
        let activity_time = now.saturating_duration_since(self.activity_at);
        if activity_time >= Duration::from_secs(5) {
            if self.prefs.activity
                && let Some(label) = desktop::active_app()
            {
                self.store
                    .log_activity(day, t.phase, &label, activity_time.as_secs().min(5))?;
                self.revision += 1;
            }
            self.activity_at = now;
        }
        let warning =
            t.phase != Phase::Focus && self.timer.left_ms > 300_000 && t.left_ms <= 300_000;
        if warning || elapsed >= Duration::from_secs(5) {
            self.set(t, now)?;
        }
        Ok(warning.then(|| Notice {
            title: "Break ending soon",
            text: "Five minutes left on your break.".into(),
        }))
    }

    pub fn close(&mut self) -> Result<()> {
        let now = Instant::now();
        self.tick(now, Local::now(), desktop::idle_ms())?;
        if self.timer.status == Status::Running {
            let mut t = self.live(now);
            t.status = Status::Paused;
            self.set(t, now)?;
        }
        Ok(())
    }
}
