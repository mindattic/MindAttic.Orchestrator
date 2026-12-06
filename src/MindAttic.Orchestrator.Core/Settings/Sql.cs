using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace MindAttic.Orchestrator.Settings;

/// <summary>
/// The SQL both of the orchestrator's stores take (M.ORCH-T658): SQLite (<c>data/orchestrator.db</c>) and SQL Server
/// (<see cref="OrchestratorServer"/>). Parameters are named <c>@name</c>, which both accept; <c>"percent"</c> and <c>"plan"</c>,
/// reserved words in T-SQL, are quoted where they're named. What only one dialect has (SQLite's <c>INSERT OR IGNORE</c> and
/// <c>INSERT OR REPLACE</c>) is written here once for each, and a column is read by converting its value, since SQL Server
/// hands back a <c>bigint</c> where SQLite hands back whatever the reader asks for.
/// </summary>
public static class Sql
{
    /// <summary>Whether <paramref name="connection"/> is SQL Server rather than SQLite.</summary>
    public static bool IsServer(DbConnection connection) => connection is SqlConnection;

    /// <summary>A command running <paramref name="sql"/> on <paramref name="connection"/> in <paramref name="tx"/>, each parameter added by name, a null sent as <c>DBNull</c>.</summary>
    public static DbCommand Command(DbConnection connection, DbTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var p = command.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            command.Parameters.Add(p);
        }
        return command;
    }

    /// <summary>Runs <paramref name="sql"/> and returns the number of rows it affected.</summary>
    public static int Run(DbConnection connection, DbTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, tx, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>Runs <paramref name="sql"/> and returns its first row's first column; null when there's no row or it's NULL.</summary>
    public static object? Scalar(DbConnection connection, DbTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, tx, sql, parameters);
        return command.ExecuteScalar() is { } v and not DBNull ? v : null;
    }

    /// <summary>Runs <paramref name="sql"/> and returns every row it reads, in order, each made by <paramref name="row"/>.</summary>
    public static List<T> Read<T>(DbConnection connection, DbTransaction? tx, string sql, Func<DbDataReader, T> row, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, tx, sql, parameters);
        using var r = command.ExecuteReader();
        var rows = new List<T>();
        while (r.Read()) rows.Add(row(r));
        return rows;
    }

    /// <summary>Adds the row unless one with the same <paramref name="keys"/> is there (a NULL key matching NULL or '', as the
    /// SQLite tables' unique indexes on <c>IFNULL(column, '')</c> match them).</summary>
    public static void InsertIfMissing(DbConnection connection, DbTransaction tx, string table, string[] keys, params (string Column, object? Value)[] columns)
    {
        var insert = Insert(table, columns);
        var sql = IsServer(connection)
            ? $"IF NOT EXISTS (SELECT 1 FROM {table} WHERE {Match(keys)}) {insert}"
            : insert.Replace("INSERT INTO", "INSERT OR IGNORE INTO", StringComparison.Ordinal);
        Run(connection, tx, sql, Parameters(columns));
    }

    /// <summary>Replaces the row with the same <paramref name="keys"/>, or adds it.</summary>
    public static void Upsert(DbConnection connection, DbTransaction tx, string table, string[] keys, params (string Column, object? Value)[] columns)
    {
        var insert = Insert(table, columns);
        var sql = IsServer(connection)
            ? $"UPDATE {table} SET {string.Join(", ", columns.Where(c => !keys.Contains(c.Column)).Select(c => $"{Quote(c.Column)} = {Name(c.Column)}"))} " +
              $"WHERE {Match(keys)}; IF @@ROWCOUNT = 0 {insert}"
            : insert.Replace("INSERT INTO", "INSERT OR REPLACE INTO", StringComparison.Ordinal);
        Run(connection, tx, sql, Parameters(columns));
    }

    // ---- many rows at once (M.ORCH-T3304) ----

    /// <summary>How many parameters one batched statement sends: SQL Server takes at most 2,100.</summary>
    internal const int MaxBatchParameters = 2000;

    /// <summary><see cref="InsertIfMissing"/> for each of <paramref name="rows"/> in order (every row naming the same columns in the
    /// same order), the same rows kept: on SQL Server a few set-based statements rather than a round trip per row, the keys already
    /// stored read once and left out first. SQLite keeps its row-by-row path, which costs no round trip.</summary>
    public static void InsertIfMissingMany(DbConnection connection, DbTransaction tx, string table, string[] keys, IReadOnlyList<(string Column, object? Value)[]> rows)
    {
        if (!IsServer(connection))
        {
            foreach (var row in rows) InsertIfMissing(connection, tx, table, keys, row);
            return;
        }
        var stored = StoredKeys(connection, tx, table, keys, rows);
        IReadOnlyList<(string Column, object? Value)[]> missing = stored is null ? rows : [.. rows.Where(row => !stored.Contains(KeyOf(row, keys)))];
        if (missing.Count == 0) return;
        var columns = missing[0].Select(c => c.Column).ToArray();
        var insert = $"INSERT INTO {table} ({string.Join(", ", columns.Select(Quote))}) SELECT {string.Join(", ", columns.Select(c => "s." + Quote(c)))} FROM {Staged} AS s " +
            $"WHERE s.batch_rank = 1 AND NOT EXISTS (SELECT 1 FROM {table} AS cur WHERE {MatchStaged(keys)});";
        foreach (var chunk in Chunks(missing, columns.Length))
            Run(connection, tx, Stage(keys, columns, chunk, last: false) + insert + $" DROP TABLE {Staged};", BatchParameters(chunk));
    }

    /// <summary><see cref="Upsert"/> for each of <paramref name="rows"/> in order (every row naming the same columns in the same order,
    /// the last of two under one key standing), the same rows kept: on SQL Server a few set-based statements rather than a round
    /// trip per row. SQLite keeps its row-by-row path.</summary>
    public static void UpsertMany(DbConnection connection, DbTransaction tx, string table, string[] keys, IReadOnlyList<(string Column, object? Value)[]> rows)
    {
        if (!IsServer(connection))
        {
            foreach (var row in rows) Upsert(connection, tx, table, keys, row);
            return;
        }
        if (rows.Count == 0) return;
        var columns = rows[0].Select(c => c.Column).ToArray();
        var update = $"UPDATE cur SET {string.Join(", ", columns.Where(c => !keys.Contains(c)).Select(c => $"{Quote(c)} = s.{Quote(c)}"))} " +
            $"FROM {table} AS cur JOIN {Staged} AS s ON s.batch_rank = 1 AND {MatchStaged(keys)}; ";
        var insert = $"INSERT INTO {table} ({string.Join(", ", columns.Select(Quote))}) SELECT {string.Join(", ", columns.Select(c => "s." + Quote(c)))} FROM {Staged} AS s " +
            $"WHERE s.batch_rank = 1 AND NOT EXISTS (SELECT 1 FROM {table} AS cur WHERE {MatchStaged(keys)});";
        foreach (var chunk in Chunks(rows, columns.Length))
            Run(connection, tx, Stage(keys, columns, chunk, last: true) + update + insert + $" DROP TABLE {Staged};", BatchParameters(chunk));
    }

    /// <summary>Deletes the rows whose <paramref name="column"/> is one of <paramref name="values"/>: on SQL Server a statement per
    /// <see cref="MaxBatchParameters"/> values, on SQLite one per value.</summary>
    public static void DeleteMany(DbConnection connection, DbTransaction tx, string table, string column, IReadOnlyList<object> values)
    {
        if (!IsServer(connection))
        {
            foreach (var value in values) Run(connection, tx, $"DELETE FROM {table} WHERE {Quote(column)} = @value;", ("@value", value));
            return;
        }
        for (var at = 0; at < values.Count; at += MaxBatchParameters)
        {
            var chunk = values.Skip(at).Take(MaxBatchParameters).ToList();
            Run(connection, tx, $"DELETE FROM {table} WHERE {Quote(column)} IN ({string.Join(", ", chunk.Select((_, i) => "@d" + i))});",
                [.. chunk.Select((v, i) => ("@d" + i, (object?)v))]);
        }
    }

    private const string Staged = "#batch";

    /// <summary>The statement putting <paramref name="chunk"/> into <see cref="Staged"/>, each row ranked within its key (NULL
    /// matching '', as <see cref="Match"/> does): rank 1 is the first of a key's rows, or with <paramref name="last"/> its last.</summary>
    private static string Stage(string[] keys, string[] columns, IReadOnlyList<(string Column, object? Value)[]> chunk, bool last) =>
        $"SELECT v.*, ROW_NUMBER() OVER (PARTITION BY {string.Join(", ", keys.Select(k => $"ISNULL(v.{Quote(k)}, N'')"))} ORDER BY v.batch_order {(last ? "DESC" : "ASC")}) AS batch_rank " +
        $"INTO {Staged} FROM (VALUES {string.Join(", ", chunk.Select((row, r) => $"({string.Join(", ", row.Select((_, c) => BatchName(r, c)))}, {r})"))}) " +
        $"AS v ({string.Join(", ", columns.Select(Quote))}, batch_order); ";

    private static string MatchStaged(string[] keys) => string.Join(" AND ", keys.Select(k => $"ISNULL(cur.{Quote(k)}, N'') = ISNULL(s.{Quote(k)}, N'')"));

    private static string BatchName(int row, int column) => $"@b{row}_{column}";

    private static (string Name, object? Value)[] BatchParameters(IReadOnlyList<(string Column, object? Value)[]> chunk) =>
        [.. chunk.SelectMany((row, r) => row.Select((c, i) => (BatchName(r, i), c.Value)))];

    private static IEnumerable<List<(string Column, object? Value)[]>> Chunks(IReadOnlyList<(string Column, object? Value)[]> rows, int width)
    {
        var size = Math.Max(1, MaxBatchParameters / Math.Max(1, width));
        for (var at = 0; at < rows.Count; at += size) yield return rows.Skip(at).Take(size).ToList();
    }

    /// <summary>The keys <paramref name="table"/> holds, NULL read as '', when every key of <paramref name="rows"/> is text (or
    /// none): a key found here is stored, as ordinal equality implies the binary collation's. Null (nothing left out) otherwise.</summary>
    private static HashSet<string>? StoredKeys(DbConnection connection, DbTransaction tx, string table, string[] keys, IReadOnlyList<(string Column, object? Value)[]> rows)
    {
        if (rows.Count == 0 || !rows.All(row => row.Where(c => keys.Contains(c.Column)).All(c => c.Value is null or string))) return null;
        var stored = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in Read(connection, tx, $"SELECT {string.Join(", ", keys.Select(Quote))} FROM {table};",
                r => keys.Select((_, i) => r.IsDBNull(i) ? "" : r.GetValue(i) as string).ToArray()))
            if (key.All(k => k is not null)) stored.Add(string.Join('\0', key));
        return stored;
    }

    private static string KeyOf((string Column, object? Value)[] row, string[] keys) =>
        string.Join('\0', keys.Select(k => row.First(c => c.Column == k).Value as string ?? ""));

    private static string Insert(string table, (string Column, object? Value)[] columns) =>
        $"INSERT INTO {table} ({string.Join(", ", columns.Select(c => Quote(c.Column)))}) VALUES ({string.Join(", ", columns.Select(c => Name(c.Column)))});";

    private static string Match(string[] keys) => string.Join(" AND ", keys.Select(k => $"ISNULL({Quote(k)}, N'') = ISNULL({Name(k)}, N'')"));

    private static (string Name, object? Value)[] Parameters((string Column, object? Value)[] columns) =>
        [.. columns.Select(c => (Name(c.Column), c.Value))];

    private static string Name(string column) => "@" + column;

    /// <summary>A column as both dialects take it: the T-SQL reserved words quoted.</summary>
    public static string Quote(string column) => column is "percent" or "plan" ? $"\"{column}\"" : column;

    // ---- reading a column, whichever store it came from ----

    /// <summary>Column <paramref name="i"/> as a long, whichever numeric type the store handed back.</summary>
    public static long Long(DbDataReader r, int i) => Convert.ToInt64(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Column <paramref name="i"/> as an int, whichever numeric type the store handed back.</summary>
    public static int Int(DbDataReader r, int i) => Convert.ToInt32(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Column <paramref name="i"/> as a double, whichever numeric type the store handed back.</summary>
    public static double Real(DbDataReader r, int i) => Convert.ToDouble(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Column <paramref name="i"/> as a double; null when it is NULL.</summary>
    public static double? OptionalReal(DbDataReader r, int i) => r.IsDBNull(i) ? null : Real(r, i);
    /// <summary>Column <paramref name="i"/> as a string; null when it is NULL.</summary>
    public static string? OptionalText(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
