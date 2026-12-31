use crate::model::*;
use anyhow::{Context, Result, bail, ensure};
use chrono::{Days, Local, NaiveDate, TimeZone};
use rusqlite::{Connection, DatabaseName, OpenFlags, OptionalExtension, Row, params};
use std::{
    collections::HashMap,
    fs,
    path::{Path, PathBuf},
    time::Duration,
};

pub const DATABASE: &str = "pomodoro_tracker.db";
const FILTER_SQL: &str = " FROM sessions WHERE instr(lower(coalesce(task_name,'General Focus')),lower(?1)) > 0
    AND (?2 IS NULL OR lower(session_type)=lower(?2)) AND (?3 IS NULL OR coalesce(end_time,start_time)>=?3)";

pub struct Store {
    pub conn: Connection,
    pub directory: PathBuf,
}

impl Store {
    pub fn open(directory: &Path, legacy: Option<&Path>) -> Result<Self> {
        fs::create_dir_all(directory).context("Create the data folder")?;
        let path = directory.join(DATABASE);
        if !path.exists()
            && let Some(source) = legacy.filter(|p| p.is_file())
        {
            let from = Connection::open_with_flags(source, OpenFlags::SQLITE_OPEN_READ_ONLY)?;
            let temp = tempfile::NamedTempFile::new_in(directory)?;
            from.backup(DatabaseName::Main, temp.path(), None)?;
            copy_legacy_schedule(&from, source, directory)?;
            temp.persist_noclobber(&path)?;
        }
        let mut conn =
            Connection::open(&path).with_context(|| format!("Open {}", path.display()))?;
        conn.busy_timeout(Duration::from_secs(3))?;
        let version: u32 = conn.query_row("PRAGMA user_version", [], |r| r.get(0))?;
        ensure!(
            version <= 1,
            "This database was created by a newer version of Smart Pomodoro."
        );
        if version == 0 {
            let legacy_tables: bool = conn.query_row(
                "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='sessions')",
                [],
                |r| r.get(0),
            )?;
            if legacy_tables {
                let name = Local::now()
                    .format("pomodoro-before-rust-%Y%m%d-%H%M%S-%f.sqlite3")
                    .to_string();
                let backup = tempfile::NamedTempFile::new_in(directory)?;
                conn.backup(DatabaseName::Main, backup.path(), None)
                    .context("Back up the original database")?;
                backup.persist_noclobber(directory.join(name))?;
            }
            let tx = conn.transaction()?;
            tx.execute_batch(include_str!("schema.sql"))?;
            for (table, column, alter) in [
                (
                    "sessions",
                    "task_name",
                    "ALTER TABLE sessions ADD COLUMN task_name TEXT DEFAULT 'General Focus'",
                ),
                (
                    "tasks",
                    "priority",
                    "ALTER TABLE tasks ADD COLUMN priority INTEGER NOT NULL DEFAULT 1",
                ),
            ] {
                let exists: bool = tx.query_row(
                    "SELECT EXISTS(SELECT 1 FROM pragma_table_info(?1) WHERE name=?2)",
                    [table, column],
                    |r| r.get(0),
                )?;
                if !exists {
                    tx.execute_batch(alter)?;
                }
            }
            update_badges(&tx, &Local::now().format("%Y-%m-%dT%H:%M:%S").to_string())?;
            tx.pragma_update(None, "user_version", 1)?;
            tx.commit()?;
        }
        Ok(Self {
            conn,
            directory: directory.to_owned(),
        })
    }

    pub fn prefs(&self) -> Result<Prefs> {
        let map = self
            .conn
            .prepare("SELECT key,value FROM settings")?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
            .collect::<rusqlite::Result<HashMap<_, _>>>()?;
        let previous = self
            .conn
            .query_row(
                "SELECT target_cycles FROM goals ORDER BY goal_date DESC LIMIT 1",
                [],
                |r| r.get(0),
            )
            .optional()?
            .unwrap_or(8);
        Ok(Prefs::load(&map, previous))
    }

    pub fn timer(&self) -> Result<Option<Timer>> {
        let raw: Option<String> = self
            .conn
            .query_row("SELECT snapshot FROM timer_state WHERE id=1", [], |r| {
                r.get(0)
            })
            .optional()?;
        raw.map(|s| serde_json::from_str(&s).context("Read the saved timer"))
            .transpose()
    }

    pub fn save_prefs(&mut self, prefs: &Prefs, day: NaiveDate, timer: &Timer) -> Result<()> {
        let tx = self.conn.transaction()?;
        for (key, value) in prefs.values() {
            tx.execute("INSERT INTO settings(key,value) VALUES (?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value",params![key,value])?;
        }
        ensure_day(&tx, day, prefs.goal)?;
        tx.execute(
            "UPDATE goals SET target_cycles=?1, achieved=completed_cycles>=?1 WHERE goal_date=?2",
            params![prefs.goal, day.to_string()],
        )?;
        scores(&tx, day)?;
        update_badges(&tx, &timestamp(Local::now().timestamp_millis())?)?;
        write_timer(&tx, timer)?;
        tx.commit()?;
        Ok(())
    }

    pub fn finish(
        &mut self,
        timer: &Timer,
        next: &Timer,
        end_ms: i64,
        goal: u32,
    ) -> Result<Vec<String>> {
        let end = timestamp(end_ms)?;
        let start = timestamp(timer.started_ms.context("The session has no start time")?)?;
        let day = NaiveDate::parse_from_str(&end[..10], "%Y-%m-%d")?;
        let focus = timer.phase == Phase::Focus;
        let minutes = timer.total_ms as f64 / 60_000.0;
        let name = if focus {
            timer.task.as_ref().map_or("General Focus", |t| &t.title)
        } else {
            ""
        };
        let tx = self.conn.transaction()?;
        ensure_day(&tx, day, goal)?;
        tx.execute("INSERT INTO sessions(session_type,task_name,start_time,end_time,duration_minutes,cycles_completed,breaks_taken,interrupted) VALUES (?,?,?,?,?,?,?,?)",
            params![timer.phase.label(),name,start,end,minutes,focus,!focus,timer.interrupted])?;
        let mut unlocked = Vec::new();
        if focus {
            if let Some(task) = &timer.task {
                tx.execute(
                    "UPDATE tasks SET completed_pomodoros=completed_pomodoros+1 WHERE id=?",
                    [task.id],
                )?;
            }
            tx.execute("UPDATE statistics SET completed_cycles=completed_cycles+1, total_focus_minutes=total_focus_minutes+?1,
                interrupted_sessions=interrupted_sessions+?2 WHERE stat_date=?3", params![minutes,timer.interrupted,day.to_string()])?;
            tx.execute("UPDATE goals SET completed_cycles=completed_cycles+1, achieved=(completed_cycles+1)>=target_cycles WHERE goal_date=?", [day.to_string()])?;
            scores(&tx, day)?;
            unlocked = update_badges(&tx, &end)?;
        }
        write_timer(&tx, next)?;
        tx.commit()?;
        Ok(unlocked)
    }

    pub fn tasks(&self) -> Result<Vec<Task>> {
        Ok(self.conn.prepare("SELECT id,title,target_pomodoros,completed_pomodoros,priority,is_done FROM tasks ORDER BY is_done,priority DESC,id")?
            .query_map([], |r| Ok(Task { key: TaskRef { id:r.get(0)?,title:r.get(1)? },target:r.get(2)?,completed:r.get(3)?, priority:r.get(4)?,done:r.get(5)? }))?
            .collect::<rusqlite::Result<_>>()?)
    }

    pub fn edit_task(
        &self,
        id: Option<i64>,
        title: &str,
        target: u32,
        priority: i32,
    ) -> Result<()> {
        let title = title.trim();
        ensure!(
            !title.is_empty() && title.chars().count() <= 160,
            "Use a task name between 1 and 160 characters."
        );
        ensure!(
            (1..=99).contains(&target) && (0..=2).contains(&priority),
            "Invalid task estimate or priority."
        );
        if let Some(id) = id {
            self.conn.execute(
                "UPDATE tasks SET title=?,target_pomodoros=?,priority=? WHERE id=?",
                params![title, target, priority, id],
            )?;
        } else {
            self.conn.execute(
                "INSERT INTO tasks(title,target_pomodoros,priority,created_at) VALUES (?,?,?,?)",
                params![
                    title,
                    target,
                    priority,
                    timestamp(Local::now().timestamp_millis())?
                ],
            )?;
        }
        Ok(())
    }

    pub fn summary(&self, day: NaiveDate) -> Result<Summary> {
        let date = day.to_string();
        let mut s = self.conn.query_row(
            "SELECT s.completed_cycles,s.total_focus_minutes,g.target_cycles,s.focus_score
            FROM statistics s JOIN goals g ON g.goal_date=s.stat_date WHERE s.stat_date=?",
            [&date],
            |r| {
                Ok(Summary {
                    cycles: r.get(0)?,
                    minutes: r.get(1)?,
                    goal: r.get(2)?,
                    focus_score: r.get(3)?,
                    ..Summary::default()
                })
            },
        )?;
        s.lifetime = self.conn.query_row(
            "SELECT coalesce(sum(completed_cycles),0) FROM statistics",
            [],
            |r| r.get(0),
        )?;
        let mut expected = day;
        let mut active = self.conn.prepare("SELECT stat_date FROM statistics WHERE completed_cycles>0 AND stat_date<=? ORDER BY stat_date DESC")?;
        for row in active.query_map([&date], |r| r.get::<_, String>(0))? {
            let d = NaiveDate::parse_from_str(&row?, "%Y-%m-%d")?;
            if s.streak == 0 && d == day.pred_opt().unwrap_or(day) {
                expected = d;
            }
            if d != expected {
                break;
            }
            s.streak += 1;
            expected = expected.pred_opt().unwrap_or(expected);
        }
        let mut mins = self
            .conn
            .prepare("SELECT total_focus_minutes FROM statistics WHERE stat_date=?")?;
        for days in (0..7).rev() {
            let d = day - Days::new(days);
            let value = mins
                .query_row([d.to_string()], |r| r.get(0))
                .optional()?
                .unwrap_or(0.0);
            s.week.push((d, value));
        }
        s.badges = self
            .conn
            .prepare("SELECT name,requirement,unlocked FROM achievements ORDER BY rowid")?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)))?
            .collect::<rusqlite::Result<_>>()?;
        s.activity = self.conn.prepare("SELECT mode,window_title,seconds_spent FROM (
            SELECT *,row_number() OVER (PARTITION BY mode ORDER BY seconds_spent DESC,window_title) AS rank
            FROM mode_window_logs WHERE log_date=?) WHERE rank<=5 ORDER BY mode,rank")?
            .query_map([&date], |r| Ok((r.get(0)?,r.get(1)?,r.get(2)?)))?.collect::<rusqlite::Result<_>>()?;
        Ok(s)
    }

    pub fn history(&self, f: &Filter, day: NaiveDate) -> Result<(usize, Vec<Session>)> {
        let p = f.phase.map(Phase::label);
        let date = filter_date(f, day);
        let count = self.conn.query_row(
            &format!("SELECT count(*){FILTER_SQL}"),
            params![f.search, p, date],
            |r| r.get(0),
        )?;
        let sql = format!(
            "SELECT coalesce(end_time,start_time),session_type,coalesce(task_name,'General Focus'),duration_minutes,interrupted{FILTER_SQL} ORDER BY id DESC LIMIT ?4 OFFSET ?5"
        );
        let rows = self
            .conn
            .prepare(&sql)?
            .query_map(
                params![f.search, p, date, PAGE_SIZE, f.page * PAGE_SIZE],
                |r| {
                    Ok(Session {
                        end: r.get(0)?,
                        phase: r.get(1)?,
                        task: r.get(2)?,
                        minutes: r.get(3)?,
                        interrupted: r.get(4)?,
                    })
                },
            )?
            .collect::<rusqlite::Result<_>>()?;
        Ok((count, rows))
    }

    pub fn export(&self, path: &Path, f: &Filter, day: NaiveDate) -> Result<()> {
        self.check_output(path)?;
        let mut temp = tempfile::NamedTempFile::new_in(path.parent().context("Select a folder")?)?;
        {
            let mut writer = csv::Writer::from_writer(temp.as_file_mut());
            writer.write_record([
                "ID",
                "Type",
                "Task",
                "Start Time",
                "End Time",
                "Minutes",
                "Interrupted",
            ])?;
            let sql = format!(
                "SELECT id,session_type,coalesce(task_name,''),start_time,coalesce(end_time,''),duration_minutes,interrupted{FILTER_SQL} ORDER BY id DESC"
            );
            let mut stmt = self.conn.prepare(&sql)?;
            let mut rows = stmt.query(params![
                f.search,
                f.phase.map(Phase::label),
                filter_date(f, day)
            ])?;
            while let Some(r) = rows.next()? {
                let task: String = r.get(2)?;
                let safe = if task.trim_start().starts_with(['=', '+', '-', '@'])
                    || task.starts_with(['\t', '\r', '\n'])
                {
                    format!("'{task}")
                } else {
                    task
                };
                writer.serialize((
                    r.get::<_, i64>(0)?,
                    r.get::<_, String>(1)?,
                    safe,
                    r.get::<_, String>(3)?,
                    r.get::<_, String>(4)?,
                    r.get::<_, f64>(5)?,
                    r.get::<_, i64>(6)?,
                ))?;
            }
            writer.flush()?;
        }
        temp.persist(path)?;
        Ok(())
    }

    fn check_output(&self, path: &Path) -> Result<()> {
        if path.exists() && path.canonicalize()? == self.directory.join(DATABASE).canonicalize()? {
            bail!("Choose a different file from the active database.");
        }
        Ok(())
    }

    pub fn backup(&self, path: &Path) -> Result<()> {
        self.check_output(path)?;
        let temp = tempfile::NamedTempFile::new_in(path.parent().context("Select a folder")?)?;
        self.conn.backup(DatabaseName::Main, temp.path(), None)?;
        temp.persist(path)?;
        Ok(())
    }

    pub fn log_activity(
        &self,
        day: NaiveDate,
        phase: Phase,
        label: &str,
        seconds: u64,
    ) -> Result<()> {
        self.conn.execute("INSERT INTO mode_window_logs(log_date,mode,window_title,seconds_spent) VALUES (?,?,?,?)
            ON CONFLICT(log_date,mode,window_title) DO UPDATE SET seconds_spent=seconds_spent+excluded.seconds_spent",
            params![day.to_string(),if phase==Phase::Focus {"Focus"} else {"Break"},label,seconds])?;
        Ok(())
    }
}

pub fn schedule_file(directory: &Path, setting: &str) -> PathBuf {
    let path = Path::new(setting);
    if path
        .parent()
        .and_then(Path::file_name)
        .is_some_and(|p| p.eq_ignore_ascii_case("uploads"))
        && let Some(name) = path.file_name()
    {
        let local = directory.join("uploads").join(name);
        if local.is_file() {
            return local;
        }
    }
    directory.join(path)
}

fn copy_legacy_schedule(from: &Connection, source: &Path, directory: &Path) -> Result<()> {
    let settings: bool = from.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE name='settings' AND type='table')",
        [],
        |r| r.get(0),
    )?;
    if !settings {
        return Ok(());
    }
    let value: Option<String> = from
        .query_row(
            "SELECT value FROM settings WHERE key='schedule_image_path'",
            [],
            |r| r.get(0),
        )
        .optional()?;
    let Some(value) = value.filter(|v| !v.is_empty()) else {
        return Ok(());
    };
    let image = schedule_file(
        source.parent().context("Locate the legacy data folder")?,
        &value,
    );
    if !image.is_file()
        || !image
            .parent()
            .and_then(Path::file_name)
            .is_some_and(|p| p.eq_ignore_ascii_case("uploads"))
    {
        return Ok(());
    }
    let folder = directory.join("uploads");
    let destination = folder.join(image.file_name().context("Locate the schedule image")?);
    if !destination.exists() {
        fs::create_dir_all(&folder)?;
        let mut temp = tempfile::NamedTempFile::new_in(&folder)?;
        std::io::copy(&mut fs::File::open(image)?, temp.as_file_mut())?;
        temp.persist_noclobber(destination)?;
    }
    Ok(())
}

fn filter_date(f: &Filter, day: NaiveDate) -> Option<String> {
    f.days
        .map(|n| (day - Days::new(u64::from(n.saturating_sub(1)))).to_string())
}

pub fn timestamp(ms: i64) -> Result<String> {
    Ok(Local
        .timestamp_millis_opt(ms)
        .single()
        .context("Invalid session timestamp")?
        .format("%Y-%m-%dT%H:%M:%S")
        .to_string())
}

pub fn write_timer(conn: &Connection, timer: &Timer) -> Result<()> {
    conn.execute("INSERT INTO timer_state(id,snapshot) VALUES(1,?) ON CONFLICT(id) DO UPDATE SET snapshot=excluded.snapshot", [serde_json::to_string(timer)?])?;
    Ok(())
}

pub fn ensure_day(conn: &Connection, day: NaiveDate, goal: u32) -> Result<()> {
    let date = day.to_string();
    conn.execute(
        "INSERT OR IGNORE INTO goals(goal_date,target_cycles) VALUES(?,?)",
        params![date, goal],
    )?;
    conn.execute(
        "INSERT OR IGNORE INTO statistics(stat_date) VALUES(?)",
        [date],
    )?;
    Ok(())
}

fn scores(conn: &Connection, day: NaiveDate) -> Result<()> {
    conn.execute("UPDATE statistics SET
        focus_score=round(100.0*completed_cycles/max(1,completed_cycles+interrupted_sessions),1),
        productivity_score=min(100,round(100.0*completed_cycles/max(1,(SELECT target_cycles FROM goals WHERE goal_date=?1)),1)),
        consistency_score=round(100.0*(SELECT count(*) FROM statistics WHERE stat_date BETWEEN date(?1,'-6 days') AND ?1 AND completed_cycles>0)/7,1)
        WHERE stat_date=?1",[day.to_string()])?;
    Ok(())
}

fn update_badges(conn: &Connection, stamp: &str) -> Result<Vec<String>> {
    let (total,best):(u32,u32) = conn.query_row("SELECT coalesce(sum(completed_cycles),0),coalesce(max(completed_cycles),0) FROM statistics",[], |r:&Row| Ok((r.get(0)?,r.get(1)?)))?;
    let streak: bool = conn.query_row("SELECT EXISTS(SELECT 1 FROM (SELECT julianday(goal_date)-row_number() OVER (ORDER BY goal_date) AS grp FROM goals WHERE completed_cycles>=target_cycles AND target_cycles>0) GROUP BY grp HAVING count(*)>=7)",[], |r| r.get(0))?;
    let mut newly = Vec::new();
    for (name, met) in [
        ("First Pomodoro", total >= 1),
        ("Focused Day", best >= 8),
        ("Deep Worker", best >= 20),
        ("Consistency Champion", streak),
        ("Productivity Master", total >= 100),
        ("Focus Titan", total >= 1000),
    ] {
        if met
            && conn.execute(
                "UPDATE achievements SET unlocked=1,unlocked_at=? WHERE name=? AND unlocked=0",
                [stamp, name],
            )? != 0
        {
            newly.push(name.into());
        }
    }
    Ok(newly)
}
