using Microsoft.Data.Sqlite;

namespace Jarvis.Core.Store;

/// <summary>One SQLite file, one writer lock. WAL keeps reads cheap and survives a crash or power cut.</summary>
public sealed class Db : IDisposable
{
    readonly SqliteConnection _c;
    readonly Lock _gate = new();
    int _depth;

    public Db(string path)
    {
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _c.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=4000; PRAGMA cache_size=-4000;");
        Migrate();
    }

    void Migrate()
    {
        var v = Convert.ToInt32(Scalar("PRAGMA user_version"));
        for (; v < Schema.Steps.Length; v++) { var step = v; Tx(() => { Exec(Schema.Steps[step]); Exec($"PRAGMA user_version={step + 1}"); }); }
    }

    SqliteCommand Cmd(string sql, object? args)
    {
        var c = _c.CreateCommand();
        c.CommandText = sql;
        if (args != null)
            foreach (var p in args.GetType().GetProperties())
                c.Parameters.AddWithValue("$" + p.Name, Bind(p.GetValue(args)));
        return c;
    }

    static object Bind(object? v) => v switch
    {
        null => DBNull.Value,
        DateTimeOffset d => d.ToUnixTimeMilliseconds(),
        bool b => b ? 1 : 0,
        Enum e => e.ToString().ToLowerInvariant(),
        TimeSpan t => (long)t.TotalMinutes,
        _ => v,
    };

    public int Exec(string sql, object? args = null) { lock (_gate) { using var c = Cmd(sql, args); return c.ExecuteNonQuery(); } }
    public object? Scalar(string sql, object? args = null) { lock (_gate) { using var c = Cmd(sql, args); var r = c.ExecuteScalar(); return r is DBNull ? null : r; } }

    public List<T> Query<T>(string sql, object? args, Func<Row, T> map)
    {
        lock (_gate)
        {
            using var c = Cmd(sql, args);
            using var r = c.ExecuteReader();
            var row = new Row(r);
            var list = new List<T>();
            while (r.Read()) list.Add(map(row));
            return list;
        }
    }

    public void Tx(Action work)
    {
        lock (_gate)
        {
            if (_depth++ == 0) Exec("BEGIN IMMEDIATE");
            var ok = false;
            try { work(); ok = true; }
            finally { if (--_depth == 0) Exec(ok ? "COMMIT" : "ROLLBACK"); }
        }
    }

    public void BackupTo(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        lock (_gate) { using var d = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()); d.Open(); _c.BackupDatabase(d); }
    }

    public void Dispose() { lock (_gate) _c.Dispose(); }
}

public sealed class Row(SqliteDataReader r)
{
    public string Str(string n) => r.GetString(r.GetOrdinal(n));
    public string? StrN(string n) { var i = r.GetOrdinal(n); return r.IsDBNull(i) ? null : r.GetString(i); }
    public long Int(string n) => r.GetInt64(r.GetOrdinal(n));
    public int? IntN(string n) { var i = r.GetOrdinal(n); return r.IsDBNull(i) ? null : r.GetInt32(i); }
    public double Num(string n) => r.GetDouble(r.GetOrdinal(n));
    public double? NumN(string n) { var i = r.GetOrdinal(n); return r.IsDBNull(i) ? null : r.GetDouble(i); }
    public bool Bool(string n) => Int(n) != 0;
    public DateTimeOffset Time(string n) => DateTimeOffset.FromUnixTimeMilliseconds(Int(n)).ToLocalTime();
    public DateTimeOffset? TimeN(string n) { var i = r.GetOrdinal(n); return r.IsDBNull(i) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(i)).ToLocalTime(); }
    public T Enum<T>(string n) where T : struct, Enum => System.Enum.Parse<T>(Str(n), true);
}

static class Schema
{
    public static readonly string[] Steps =
    [
        """
        CREATE TABLE events(id INTEGER PRIMARY KEY, at INTEGER NOT NULL, type TEXT NOT NULL, origin TEXT NOT NULL, source TEXT NOT NULL, payload TEXT NOT NULL, dedupe TEXT UNIQUE);
        CREATE INDEX ix_events_type ON events(type, at);

        CREATE TABLE entities(id TEXT PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL, norm TEXT NOT NULL, created INTEGER NOT NULL, UNIQUE(kind, norm));
        CREATE TABLE links(src TEXT NOT NULL REFERENCES entities(id) ON DELETE CASCADE, rel TEXT NOT NULL, dst TEXT NOT NULL REFERENCES entities(id) ON DELETE CASCADE, at INTEGER NOT NULL, PRIMARY KEY(src, rel, dst));
        CREATE INDEX ix_links_dst ON links(dst, rel);

        CREATE TABLE facts(id TEXT PRIMARY KEY, entity TEXT NOT NULL REFERENCES entities(id) ON DELETE CASCADE, key TEXT NOT NULL, value TEXT NOT NULL,
          certainty TEXT NOT NULL, confidence REAL NOT NULL, origin TEXT NOT NULL, source TEXT NOT NULL, created INTEGER NOT NULL, updated INTEGER NOT NULL,
          expires INTEGER, replaced_by TEXT, replaced_why TEXT);
        CREATE INDEX ix_facts_entity ON facts(entity, key, replaced_by);
        CREATE VIRTUAL TABLE facts_fts USING fts5(id UNINDEXED, text, tokenize='unicode61 remove_diacritics 0');

        CREATE TABLE tasks(id TEXT PRIMARY KEY, title TEXT NOT NULL, project TEXT REFERENCES entities(id) ON DELETE SET NULL, stage TEXT NOT NULL, status TEXT NOT NULL,
          estimate INTEGER NOT NULL, actual INTEGER, due INTEGER, hard INTEGER NOT NULL, weight INTEGER NOT NULL, actor TEXT NOT NULL, certainty TEXT NOT NULL,
          source TEXT NOT NULL, created INTEGER NOT NULL, updated INTEGER NOT NULL, started INTEGER, done INTEGER, waiting_on TEXT);
        CREATE INDEX ix_tasks_status ON tasks(status, due);
        CREATE TABLE deps(task TEXT NOT NULL REFERENCES tasks(id) ON DELETE CASCADE, needs TEXT NOT NULL REFERENCES tasks(id) ON DELETE CASCADE, PRIMARY KEY(task, needs));

        CREATE TABLE deals(id TEXT PRIMARY KEY, brand TEXT NOT NULL REFERENCES entities(id), project TEXT REFERENCES entities(id), status TEXT NOT NULL, deliverables TEXT NOT NULL,
          deadline INTEGER, amount REAL, currency TEXT, certainty TEXT NOT NULL, source TEXT NOT NULL, created INTEGER NOT NULL, updated INTEGER NOT NULL, last_inbound INTEGER, last_outbound INTEGER);
        CREATE TABLE payments(id TEXT PRIMARY KEY, deal TEXT NOT NULL REFERENCES deals(id) ON DELETE CASCADE, status TEXT NOT NULL, amount REAL NOT NULL, currency TEXT NOT NULL, due INTEGER,
          evidence TEXT, created INTEGER NOT NULL, updated INTEGER NOT NULL, CHECK(status<>'received' OR evidence IS NOT NULL));

        CREATE TABLE ledger(seq INTEGER PRIMARY KEY AUTOINCREMENT, action TEXT NOT NULL, at INTEGER NOT NULL, phase TEXT NOT NULL, capability TEXT NOT NULL, origin TEXT NOT NULL,
          trigger TEXT NOT NULL, objective TEXT NOT NULL, detail TEXT NOT NULL, prev TEXT NOT NULL, hash TEXT NOT NULL);
        CREATE INDEX ix_ledger_action ON ledger(action);
        CREATE TRIGGER ledger_no_update BEFORE UPDATE ON ledger BEGIN SELECT RAISE(ABORT, 'the action ledger is append-only'); END;
        CREATE TRIGGER ledger_no_delete BEFORE DELETE ON ledger BEGIN SELECT RAISE(ABORT, 'the action ledger is append-only'); END;

        CREATE TABLE approvals(id TEXT PRIMARY KEY, capability TEXT NOT NULL, args TEXT NOT NULL, bound TEXT NOT NULL, summary TEXT NOT NULL, reason TEXT NOT NULL, origin TEXT NOT NULL,
          status TEXT NOT NULL, created INTEGER NOT NULL, expires INTEGER NOT NULL, decided INTEGER);
        CREATE TABLE grants(capability TEXT NOT NULL, scope TEXT NOT NULL, mode TEXT NOT NULL, created INTEGER NOT NULL, expires INTEGER, PRIMARY KEY(capability, scope));
        CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL, updated INTEGER NOT NULL);
        CREATE TABLE spoken(key TEXT PRIMARY KEY, at INTEGER NOT NULL, count INTEGER NOT NULL, helpful INTEGER NOT NULL DEFAULT 0, dismissed INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE workflows(id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE, body TEXT NOT NULL, trusted INTEGER NOT NULL DEFAULT 0, runs INTEGER NOT NULL DEFAULT 0, failures INTEGER NOT NULL DEFAULT 0, updated INTEGER NOT NULL);
        CREATE TABLE usage(day TEXT NOT NULL, provider TEXT NOT NULL, requests INTEGER NOT NULL DEFAULT 0, units_in INTEGER NOT NULL DEFAULT 0, units_out INTEGER NOT NULL DEFAULT 0, cost REAL NOT NULL DEFAULT 0, PRIMARY KEY(day, provider));
        CREATE TABLE connectors(id TEXT PRIMARY KEY, state TEXT NOT NULL, detail TEXT NOT NULL, synced INTEGER, updated INTEGER NOT NULL);
        CREATE TABLE ideas(id TEXT PRIMARY KEY, title TEXT NOT NULL, body TEXT NOT NULL, score REAL NOT NULL, status TEXT NOT NULL, created INTEGER NOT NULL);
        CREATE TABLE turns(id INTEGER PRIMARY KEY, at INTEGER NOT NULL, who TEXT NOT NULL, text TEXT NOT NULL, lang TEXT, session TEXT);
        CREATE TABLE outbox(id TEXT PRIMARY KEY, kind TEXT NOT NULL, body TEXT NOT NULL, created INTEGER NOT NULL, sent INTEGER, tries INTEGER NOT NULL DEFAULT 0, error TEXT);
        CREATE TABLE inbox(id TEXT PRIMARY KEY, kind TEXT NOT NULL, at INTEGER NOT NULL, result TEXT);
        """,
        """
        CREATE TABLE chats(id TEXT PRIMARY KEY, source TEXT NOT NULL, title TEXT NOT NULL, at INTEGER NOT NULL, text TEXT NOT NULL, imported INTEGER NOT NULL);
        CREATE VIRTUAL TABLE chats_fts USING fts5(id UNINDEXED, title, text, tokenize='unicode61 remove_diacritics 2');
        """,
        """
        CREATE TABLE reminders(id TEXT PRIMARY KEY, at INTEGER NOT NULL, text TEXT NOT NULL, kind TEXT NOT NULL, lang TEXT NOT NULL, state TEXT NOT NULL, created INTEGER NOT NULL);
        CREATE INDEX ix_reminders_state ON reminders(state, at);
        """,
    ];
}
