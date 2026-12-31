CREATE TABLE IF NOT EXISTS sessions (
    id INTEGER PRIMARY KEY AUTOINCREMENT, session_type TEXT NOT NULL,
    task_name TEXT DEFAULT 'General Focus', start_time TEXT NOT NULL, end_time TEXT,
    duration_minutes REAL DEFAULT 0, cycles_completed INTEGER DEFAULT 0,
    breaks_taken INTEGER DEFAULT 0, interrupted INTEGER DEFAULT 0
);
CREATE TABLE IF NOT EXISTS statistics (
    stat_date TEXT PRIMARY KEY, completed_cycles INTEGER DEFAULT 0, total_focus_minutes REAL DEFAULT 0,
    interrupted_sessions INTEGER DEFAULT 0, productivity_score REAL DEFAULT 0,
    focus_score REAL DEFAULT 0, consistency_score REAL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS tasks (
    id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, target_pomodoros INTEGER DEFAULT 1,
    completed_pomodoros INTEGER DEFAULT 0, is_done INTEGER DEFAULT 0, created_at TEXT NOT NULL,
    priority INTEGER NOT NULL DEFAULT 1
);
CREATE TABLE IF NOT EXISTS mode_window_logs (
    id INTEGER PRIMARY KEY AUTOINCREMENT, log_date TEXT NOT NULL, mode TEXT NOT NULL,
    window_title TEXT NOT NULL, seconds_spent INTEGER DEFAULT 0, UNIQUE(log_date, mode, window_title)
);
CREATE TABLE IF NOT EXISTS achievements (
    name TEXT PRIMARY KEY, requirement TEXT NOT NULL, target_value INTEGER NOT NULL,
    unlocked INTEGER DEFAULT 0, unlocked_at TEXT
);
CREATE TABLE IF NOT EXISTS goals (
    goal_date TEXT PRIMARY KEY, target_cycles INTEGER DEFAULT 8,
    completed_cycles INTEGER DEFAULT 0, achieved INTEGER DEFAULT 0
);
CREATE TABLE IF NOT EXISTS timer_state (
    id INTEGER PRIMARY KEY CHECK(id=1), snapshot TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS session_end ON sessions(end_time);
INSERT OR IGNORE INTO achievements(name, requirement, target_value) VALUES
    ('First Pomodoro', 'Complete 1 cycle', 1),
    ('Focused Day', 'Complete 8 cycles in one day', 8),
    ('Deep Worker', 'Complete 20 cycles in one day', 20),
    ('Consistency Champion', 'Meet goal for 7 days in a row', 7),
    ('Productivity Master', 'Complete 100 cycles', 100),
    ('Focus Titan', 'Complete 1000 cycles', 1000);

