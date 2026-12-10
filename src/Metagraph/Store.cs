using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Metagraph;

public class Store
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string connectionString;
    public Store(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 10 }.ToString();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS records (
              bucket TEXT NOT NULL, id TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(bucket,id)
            );
            """;
        cmd.ExecuteNonQuery();
    }
    private SqliteConnection Open() { var c = new SqliteConnection(connectionString); c.Open(); return c; }
    public T Transaction<T>(Func<Rows, T> action)
    {
        using var c = Open();
        using var tx = c.BeginTransaction(deferred: false);
        var result = action(new Rows(c, tx));
        tx.Commit();
        return result;
    }
    public T? Find<T>(string bucket, string id) { using var c = Open(); return new Rows(c, null).Find<T>(bucket, id); }
    public List<T> All<T>(string bucket) { using var c = Open(); return new Rows(c, null).All<T>(bucket); }
    public void Save<T>(string b, string id, T v) => Transaction(r => r.Save(b, id, v));
}
public class Rows(SqliteConnection c, SqliteTransaction? tx)
{
    private SqliteCommand Command(string sql, string bucket, string id = "")
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$bucket", bucket);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd;
    }
    public T? Find<T>(string b, string id)
    {
        using var cmd = Command("SELECT data FROM records WHERE bucket=$bucket AND id=$id", b, id);
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json, Store.Json) : default;
    }
    public List<T> All<T>(string b)
    {
        using var cmd = Command("SELECT data FROM records WHERE bucket=$bucket ORDER BY rowid", b);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) list.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), Store.Json)!);
        return list;
    }
    public T Save<T>(string b, string id, T value)
    {
        using var cmd = Command("INSERT INTO records VALUES($bucket,$id,$data) ON CONFLICT(bucket,id) DO UPDATE SET data=excluded.data", b, id);
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(value, Store.Json));
        cmd.ExecuteNonQuery();
        return value;
    }
    public bool Delete(string b, string id)
    {
        using var cmd = Command("DELETE FROM records WHERE bucket=$bucket AND id=$id", b, id);
        return cmd.ExecuteNonQuery() == 1;
    }
}
