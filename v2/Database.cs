using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Pomodoro;

public sealed class Database
{
    public const string FileName = "study.sqlite3";
    public string Path { get; }
    public string Folder => System.IO.Path.GetDirectoryName(Path)!;
    readonly SemaphoreSlim gate = new(1);
    static Database() => SQLitePCL.Batteries_V2.Init();

    public Database(string folder, string? legacy = null)
    {
        Directory.CreateDirectory(folder);
        Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, FileName));
        if (!File.Exists(Path))
        {
            var temp = Path + "." + Guid.NewGuid();
            try
            {
                if (legacy != null)
                {
                    using var source = Open(legacy, true);
                    if (source.ExecuteScalar<int>("pragma user_version") > 1)
                        throw new InvalidDataException("Unsupported Rust database version.");
                    using var copy = Open(temp);
                    source.BackupDatabase(copy);
                    Verify(copy);
                    Compare(source, copy);
                    var backup = System.IO.Path.Combine(Folder, $"before-v2-{Guid.NewGuid()}.sqlite3");
                    using var saved = Open(backup);
                    copy.BackupDatabase(saved);
                    Verify(saved);
                    Compare(copy, saved);
                    ProtectLegacyToken(saved);
                }
                using (var db = Open(temp)) Migrate(db);
                File.Move(temp, Path);
            }
            finally { File.Delete(temp); }
        }
        using var current = Open(Path);
        if (current.ExecuteScalar<int>("pragma user_version") != 2)
            throw new InvalidDataException("Unsupported database version.");
        current.Execute("pragma journal_mode=wal");
    }

    static SqliteConnection Open(string path, bool readOnly = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 5,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate
        }.ToString());
        connection.Open();
        return connection;
    }

    static void Verify(SqliteConnection db)
    {
        if (db.ExecuteScalar<string>("pragma integrity_check") != "ok")
            throw new InvalidDataException("SQLite integrity check failed.");
    }

    static void Compare(SqliteConnection original, SqliteConnection copy)
    {
        foreach (var name in original.Query<string>("select name from sqlite_master where type='table'"))
        {
            var sql = "select * from \"" + name.Replace("\"", "\"\"") + "\" order by rowid";
            using var a = original.ExecuteReader(sql);
            using var b = copy.ExecuteReader(sql);
            while (a.Read())
            {
                if (!b.Read() || a.FieldCount != b.FieldCount) throw new InvalidDataException(name);
                for (int i = 0; i < a.FieldCount; i++)
                    if (!System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(a[i], b[i]))
                        throw new InvalidDataException(name);
            }
            if (b.Read()) throw new InvalidDataException(name);
        }
    }

    static void Migrate(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        using var schema = new StreamReader(typeof(Database).Assembly.GetManifestResourceStream("legacy.sql")!);
        db.Execute(schema.ReadToEnd());
        if (!db.Query<string>("select name from pragma_table_info('tasks')").Contains("priority"))
            db.Execute("alter table tasks add priority integer not null default 1");
        if (!db.Query<string>("select name from pragma_table_info('sessions')").Contains("task_name"))
            db.Execute("alter table sessions add task_name text default 'General Focus'");
        db.Execute("""
            create table preferences(key text primary key, value text not null);
            create table work(id integer primary key, title text not null, kind text, parent integer,
                subject text, project text, due text, priority integer, tags text, recurrence text,
                status text, estimate integer, credit integer);
            create table runs(id text primary key, started text, ended text, taskId integer,
                title text, subject text, project text, target integer, focus integer, breaks integer,
                paused integer, status text, intervals integer, interruptions text);
            create index run_dates on runs(ended);
            create index run_tasks on runs(taskId);
            create table activity(stamp text, session text, task text, project text, app text,
                category text, title text, seconds integer, idle integer);
            create index activity_dates on activity(stamp);
            create table accounts(id text primary key, provider text, client text, secret blob);
            create table calendars(account text, id text, title text, color text, visible integer,
                primary key(account,id));
            insert into calendars values('local','study','Study','#087E73',1);
            create table events(account text, calendar text, id text, title text, start text,
                finish text, version text, pending text, primary key(account,calendar,id));
            create index event_dates on events(start,finish);
            insert into work select id,title,'Task',0,'','','',coalesce(priority,1),'','None',
                case when is_done=1 then 'Done' else 'To do' end,
                coalesce(target_pomodoros,1)*25,coalesce(completed_pomodoros,0)*25 from tasks;
            insert into runs select 'rust-'||id,start_time,coalesce(end_time,start_time),0,
                coalesce(task_name,'General Focus'),'','',round(coalesce(duration_minutes,0)*60000),
                case when lower(session_type)='focus' then round(coalesce(duration_minutes,0)*60000) else 0 end,
                case when lower(session_type)='focus' then 0 else round(coalesce(duration_minutes,0)*60000) end,
                0,case when lower(session_type)!='focus' then 'Break' when interrupted=1 then 'Interrupted' else 'Completed' end,
                coalesce(cycles_completed,0),'[]' from sessions;
            insert into preferences select key,value from settings where key!='telegram_token';
            pragma user_version=2;
            """);
        if (db.ExecuteScalar<long>("select count(*) from tasks") != db.ExecuteScalar<long>("select count(*) from work") ||
            db.ExecuteScalar<long>("select count(*) from sessions") != db.ExecuteScalar<long>("select count(*) from runs") ||
            db.ExecuteScalar<long>("select count(*) from sessions s join runs r on r.id='rust-'||s.id where r.focus+r.breaks!=round(coalesce(s.duration_minutes,0)*60000)") != 0)
            throw new InvalidDataException("Migration verification failed.");
        var state = db.ExecuteScalar<string>("select snapshot from timer_state where id=1");
        if (state != null)
        {
            var data = JsonDocument.Parse(state).RootElement;
            if (data.GetProperty("status").GetString() != "Ready" && data.GetProperty("left_ms").GetInt64() > 0)
            {
                var stage = data.GetProperty("phase").GetString() switch { "Short" => "Short break", "Long" => "Long break", _ => "Focus" };
                int length = data.GetProperty("total_ms").GetInt32();
                var used = length - data.GetProperty("left_ms").GetInt64();
                var item = new Work { Title = "General focus" };
                if (data.GetProperty("task") is var task && task.ValueKind == JsonValueKind.Object)
                    item = new Work { Id = task.GetProperty("id").GetInt64(), Title = task.GetProperty("title").GetString()! };
                var timer = new Focus
                {
                    Steps = [new(stage, length)],
                    Item = item,
                    Used = used,
                    Studied = stage == "Focus" ? used : 0,
                    Rested = stage == "Focus" ? 0 : used,
                    Started = data.GetProperty("started_ms").ValueKind == JsonValueKind.Number && data.GetProperty("started_ms").TryGetInt64(out long stamp) ? DateTimeOffset.FromUnixTimeMilliseconds(stamp) : DateTimeOffset.Now,
                    Saved = DateTimeOffset.Now,
                    Status = "Running"
                };
                if (stage != "Focus") timer.Steps.Add(new("Focus", 1500000));
                timer.Toggle("Migration");
                Put(db, "checkpoint", JsonSerializer.Serialize(timer));
            }
        }
        ProtectLegacyToken(db);
        Verify(db);
        tx.Commit();
    }

    static void ProtectLegacyToken(SqliteConnection db)
    {
        if (db.ExecuteScalar<long>("select count(*) from sqlite_master where name='settings'") == 0) return;
        var token = db.ExecuteScalar<string>("select value from settings where key='telegram_token'");
        db.Execute("pragma secure_delete=on");
        if (!string.IsNullOrEmpty(token))
            db.Execute("update settings set value=@value where key='telegram_token'",
                new { value = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser)) });
    }

    public async Task<T> Read<T>(Func<SqliteConnection, T> query)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var db = Open(Path);
                return query(db);
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public Task Write(Action<SqliteConnection> action) => Read(db =>
    {
        using var tx = db.BeginTransaction();
        action(db);
        tx.Commit();
        return true;
    });

    public Task Save(string key, string value) => Write(db => Put(db, key, value));
    public static void Put(SqliteConnection db, string key, string value) =>
        db.Execute("insert or replace into preferences values(@key,@value)", new { key, value });
    public Task<Dictionary<string, string>> Settings() => Read(db =>
        db.Query<(string, string)>("select key,value from preferences").ToDictionary(x => x.Item1, x => x.Item2));

    public Task<string> Backup(string folder, int retention = 0) => Read(db =>
    {
        Directory.CreateDirectory(folder);
        var file = System.IO.Path.Combine(folder, $"study-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.pombackup");
        var temp = file + ".tmp";
        var snapshot = temp + ".sqlite3";
        try
        {
            using (var copy = Open(snapshot))
            {
                db.BackupDatabase(copy);
                Verify(copy);
            }
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                zip.CreateEntryFromFile(snapshot, FileName);
            Extract(temp, snapshot + ".verify");
            File.Move(temp, file);
            if (retention > 0)
                foreach (var old in Directory.EnumerateFiles(folder, "study-*.pombackup")
                    .OrderDescending().Skip(retention))
                    if (DateTime.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(old),
                        "'study-'yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out _)) File.Delete(old);
            return file;
        }
        finally
        {
            File.Delete(snapshot);
            File.Delete(snapshot + ".verify");
            File.Delete(temp);
        }
    });

    static void Extract(string archive, string destination)
    {
        using var zip = ZipFile.OpenRead(archive);
        zip.Entries.Single(e => e.FullName == FileName).ExtractToFile(destination);
        using var db = Open(destination);
        Verify(db);
        if (db.ExecuteScalar<int>("pragma user_version") != 2 ||
            db.ExecuteScalar<int>("select count(*) from sqlite_master where type='table' and name in ('runs','preferences','work','events','accounts','activity','calendars')") != 7)
            throw new InvalidDataException("Invalid Smart Pomodoro backup.");
    }

    public Task Restore(string archive) => Read(db =>
    {
        var temp = Path + "." + Guid.NewGuid();
        try
        {
            Extract(archive, temp);
            using var source = Open(temp);
            using (var undo = Open(Path + ".undo-" + Guid.NewGuid()))
            {
                db.BackupDatabase(undo);
                Verify(undo);
            }
            source.BackupDatabase(db);
            Verify(db);
            return true;
        }
        finally { File.Delete(temp); }
    });

    public Task Relocate(string folder) => Read(db =>
    {
        Directory.CreateDirectory(folder);
        var target = System.IO.Path.Combine(folder, FileName);
        using var stream = new FileStream(target, FileMode.CreateNew);
        stream.Close();
        using var copy = Open(target);
        db.BackupDatabase(copy);
        Verify(copy);
        Compare(db, copy);
        return true;
    });
}
