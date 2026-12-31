use super::{desktop::Instance, engine::Engine, model::*, store::*};
use anyhow::Result;
use chrono::{Days, Local, TimeZone};
use rusqlite::Connection;
use std::time::{Duration, Instant};
use tempfile::{TempDir, tempdir};

fn profile() -> Result<(TempDir, Engine)> {
    let dir = tempdir()?;
    let e = Engine::open(Store::open(dir.path(), None)?)?;
    Ok((dir, e))
}

#[test]
fn legacy_upgrade_backup_and_repeat_open() -> Result<()> {
    let old = tempdir()?;
    let path = old.path().join(DATABASE);
    let conn = Connection::open(&path)?;
    conn.execute_batch("CREATE TABLE sessions (id INTEGER PRIMARY KEY,session_type TEXT NOT NULL,start_time TEXT NOT NULL,end_time TEXT,duration_minutes REAL,cycles_completed INTEGER,breaks_taken INTEGER,interrupted INTEGER);
        INSERT INTO sessions VALUES(5,'Focus','2020-05-10T09:00:00','2020-05-10T09:25:00',25,1,0,0);
        CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
        INSERT INTO settings VALUES('theme','dark'),('focus_minutes','45'),('short_break_minutes','invalid');
        CREATE TABLE tasks(id INTEGER PRIMARY KEY,title TEXT,target_pomodoros INTEGER,completed_pomodoros INTEGER,is_done INTEGER,created_at TEXT);
        INSERT INTO tasks VALUES(9,'Revision',3,2,0,'2020-01-01');")?;
    std::fs::create_dir(old.path().join("uploads"))?;
    let image = old.path().join("uploads").join("current_schedule.png");
    std::fs::write(&image, b"old schedule data")?;
    conn.execute(
        "INSERT INTO settings VALUES('schedule_image_path',?)",
        [image.to_string_lossy()],
    )?;
    drop(conn);
    let new = tempdir()?;
    let db = Store::open(new.path(), Some(&path))?;
    assert_eq!(db.prefs()?.focus, 45);
    assert_eq!(db.prefs()?.short, 5);
    assert!(db.prefs()?.dark);
    let imported = schedule_file(new.path(), &db.prefs()?.schedule);
    assert!(imported.starts_with(new.path()));
    assert_eq!(std::fs::read(imported)?, b"old schedule data");
    let task = &db.tasks()?[0];
    assert_eq!((task.key.id, task.completed, task.priority), (9, 2, 1));
    let (_, rows) = db.history(&Filter::default(), Local::now().date_naive())?;
    assert_eq!(rows[0].task, "General Focus");
    drop(db);
    drop(Store::open(new.path(), Some(&path))?);
    let backups: Vec<_> = new
        .path()
        .read_dir()?
        .flatten()
        .filter(|e| e.path().extension().is_some_and(|s| s == "sqlite3"))
        .collect();
    assert_eq!(backups.len(), 1);
    let original = Connection::open(backups[0].path())?;
    assert_eq!(
        original.query_row("PRAGMA user_version", [], |r| r.get::<_, u32>(0))?,
        0
    );
    assert_eq!(
        original.query_row("SELECT id FROM sessions", [], |r| r.get::<_, u32>(0))?,
        5
    );
    Ok(())
}

#[test]
fn finish_credits_one_task_counts_extension_and_breaks() -> Result<()> {
    let (_dir, mut e) = profile()?;
    for _ in 0..2 {
        e.store.edit_task(None, "Same name", 2, 1)?;
    }
    e.select_task(Some(e.store.tasks()?[1].key.clone()))?;
    let mut prefs = e.prefs.clone();
    prefs.focus = 1;
    prefs.short = 1;
    prefs.every = 2;
    prefs.auto_break = true;
    prefs.idle = 0;
    e.configure(prefs)?;
    e.toggle()?;
    e.extend()?;
    let end = Local::now() + chrono::Duration::minutes(6);
    let later = Instant::now() + Duration::from_secs(360);
    assert!(e.tick(later, end, None)?.is_some());
    assert_eq!(e.timer.phase, Phase::Short);
    assert_eq!(e.timer.status, Status::Running);
    assert!(e.tick(later, end, None)?.is_none());
    let tasks = e.store.tasks()?;
    assert_eq!((tasks[0].completed, tasks[1].completed), (0, 1));
    assert!(
        e.tick(
            later + Duration::from_secs(60),
            end + chrono::Duration::minutes(1),
            None
        )?
        .is_some()
    );
    assert_eq!(
        (e.timer.phase, e.timer.status),
        (Phase::Focus, Status::Ready)
    );
    let (n, rows) = e.store.history(&Filter::default(), e.day)?;
    assert_eq!(n, 2);
    assert_eq!((rows[1].minutes, rows[0].minutes), (6.0, 1.0));
    let s = e.store.summary(end.date_naive())?;
    assert_eq!((s.cycles, s.minutes), (1, 6.0));
    let mut t = e.timer.clone();
    t.toggle(end.timestamp_millis());
    assert_eq!(t.next(&e.prefs, end.timestamp_millis()).phase, Phase::Long);
    Ok(())
}

#[test]
fn interruption_recovery_and_settings_preserve_remaining_time() -> Result<()> {
    let (dir, mut e) = profile()?;
    e.toggle()?;
    let now = Instant::now() + Duration::from_secs(12);
    e.tick(now, Local::now(), Some(0))?;
    let saved = e.timer.left_ms;
    assert!((1_487_000..=1_489_000).contains(&saved));
    drop(e);
    let mut recovered = Engine::open(Store::open(dir.path(), None)?)?;
    assert_eq!(recovered.timer.status, Status::Paused);
    assert_eq!(recovered.timer.left_ms, saved);
    let mut prefs = recovered.prefs.clone();
    prefs.focus = 35;
    recovered.configure(prefs)?;
    assert_eq!(recovered.timer.left_ms, saved);
    recovered.toggle()?;
    recovered.close()?;
    assert_eq!(recovered.store.timer()?.unwrap().status, Status::Paused);
    recovered.reset(Phase::Focus)?;
    assert_eq!(recovered.timer.total_ms, 35 * 60_000);
    Ok(())
}

#[test]
fn sleep_and_idle_do_not_award_unattended_focus() -> Result<()> {
    let (_dir, mut e) = profile()?;
    let mut prefs = e.prefs.clone();
    prefs.idle = 1;
    e.configure(prefs)?;
    e.toggle()?;
    let notice = e.tick(
        Instant::now() + Duration::from_secs(1800),
        Local::now(),
        Some(1_800_000),
    )?;
    assert_eq!(notice.unwrap().title, "Focus paused");
    assert_eq!(e.timer.status, Status::Paused);
    assert!((1_439_000..=1_440_000).contains(&e.timer.left_ms));
    assert!(e.timer.interrupted);
    assert_eq!(e.store.history(&Filter::default(), e.day)?.0, 0);
    Ok(())
}

#[test]
fn completion_rolls_back_with_timer_when_storage_fails() -> Result<()> {
    let (_dir, mut e) = profile()?;
    e.toggle()?;
    e.store.conn.execute_batch("CREATE TRIGGER fail_write BEFORE UPDATE ON timer_state BEGIN SELECT RAISE(ABORT,'disk error'); END;")?;
    let later = Instant::now() + Duration::from_secs(1501);
    assert!(e.tick(later, Local::now(), None).is_err());
    assert_eq!(e.timer.status, Status::Running);
    assert_eq!(e.store.summary(e.day)?.cycles, 0);
    assert_eq!(e.store.history(&Filter::default(), e.day)?.0, 0);
    e.store.conn.execute_batch("DROP TRIGGER fail_write")?;
    e.tick(later, Local::now(), None)?;
    assert_eq!(e.store.history(&Filter::default(), e.day)?.0, 1);
    Ok(())
}

#[test]
fn streaks_history_filters_csv_and_backup_round_trip() -> Result<()> {
    let (_dir, mut e) = profile()?;
    let last = Local::now().date_naive();
    let mut t = e.timer.clone();
    t.task = Some(TaskRef {
        id: 123,
        title: "Plan, \"α\"".into(),
    });
    let mut prefs = e.prefs.clone();
    prefs.goal = 1;
    e.configure(prefs)?;
    for days in (0..7).rev() {
        let day = last - Days::new(days);
        let end = Local
            .from_local_datetime(&day.and_hms_opt(13, 0, 0).unwrap())
            .single()
            .unwrap()
            .timestamp_millis();
        t.started_ms = Some(end - 1_500_000);
        e.store.finish(&t, &t.next(&e.prefs, end), end, 1)?;
    }
    let s = e.store.summary(last)?;
    assert_eq!(s.streak, 7);
    assert_eq!(s.lifetime, 7);
    assert!(
        s.badges
            .iter()
            .any(|(n, _, b)| n == "Consistency Champion" && *b)
    );
    let filter = Filter {
        search: "plan".into(),
        days: Some(1),
        phase: Some(Phase::Focus),
        page: 0,
    };
    assert_eq!(e.store.history(&filter, last)?.0, 1);
    let tmp = tempdir()?;
    let csv = tmp.path().join("export.csv");
    e.store.export(&csv, &filter, last)?;
    let records = csv::Reader::from_path(csv)?
        .records()
        .collect::<csv::Result<Vec<_>>>()?;
    assert_eq!(records.len(), 1);
    assert_eq!(&records[0][2], "Plan, \"α\"");
    let backup = tmp.path().join("backup.sqlite3");
    e.store.backup(&backup)?;
    let b = Connection::open(backup)?;
    assert_eq!(
        b.query_row("SELECT count(*) FROM sessions", [], |r| r.get::<_, i64>(0))?,
        7
    );
    assert!(
        e.store
            .export(&e.store.directory.join(DATABASE), &Filter::default(), last)
            .is_err()
    );
    let tomorrow = last.succ_opt().unwrap();
    let wall = Local
        .from_local_datetime(&tomorrow.and_hms_opt(1, 0, 0).unwrap())
        .single()
        .unwrap();
    e.tick(Instant::now(), wall, None)?;
    let next = e.store.summary(tomorrow)?;
    assert_eq!((next.goal, next.cycles, next.streak), (1, 0, 7));
    Ok(())
}

#[test]
fn second_instance_cannot_change_same_profile() -> Result<()> {
    let dir = tempdir()?;
    let guard = Instance::acquire(dir.path(), false)?.unwrap();
    assert!(Instance::acquire(dir.path(), false).is_err());
    drop(guard);
    assert!(Instance::acquire(dir.path(), false)?.is_some());
    Ok(())
}

#[test]
fn installer_creates_shortcut_and_reuses_profile_on_update() -> Result<()> {
    let workspace = tempdir()?;
    let app = workspace.path().join("Local AppData").join("SmartPomodoro");
    let desktop = workspace.path().join("Redirected Desktop");
    let source = std::env::current_exe()?;
    let target = crate::setup::install_in(&source, &app, &desktop, None)?;
    assert_eq!(
        std::fs::metadata(target)?.len(),
        std::fs::metadata(&source)?.len()
    );
    let shortcut = desktop.join("Smart Pomodoro Tracker.lnk");
    assert!(std::fs::metadata(&shortcut)?.len() > 0);
    {
        let store = Store::open(&app, None)?;
        store.edit_task(None, "Keep on update", 3, 1)?;
    }
    crate::setup::install_in(&source, &app, &desktop, None)?;
    assert_eq!(
        Store::open(&app, None)?.tasks()?[0].key.title,
        "Keep on update"
    );
    assert_eq!(desktop.read_dir()?.count(), 1);
    Ok(())
}
