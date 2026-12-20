using Microsoft.Data.Sqlite;
using System.Text.Json;

public class OrdersDatabase
{
    private readonly string _connectionString;

    public OrdersDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = $"Data Source={path};Default Timeout=10";
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = tx;
        return command;
    }

    public void Initialize()
    {
        using var connection = Open();
        using var command = Command(connection, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS orders (
                id TEXT PRIMARY KEY,
                user_id TEXT NOT NULL,
                amount INTEGER NOT NULL,
                description TEXT NOT NULL,
                status TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS outbox (
                id TEXT PRIMARY KEY,
                queue TEXT NOT NULL,
                payload TEXT NOT NULL,
                sent INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS inbox (
                message_id TEXT PRIMARY KEY
            );
            """);
        command.ExecuteNonQuery();
    }

    public OrderInfo CreateOrder(string userId, long amount, string description)
    {
        var order = new OrderInfo(Guid.NewGuid().ToString("N"), userId, amount, description, "PENDING");
        var message = new PaymentRequest(Guid.NewGuid().ToString("N"), order.id, userId, amount);

        using var connection = Open();
        using var tx = connection.BeginTransaction();
        using (var command = Command(connection,
            "INSERT INTO orders (id, user_id, amount, description, status) VALUES ($id, $user, $amount, $description, $status)", tx))
        {
            command.Parameters.AddWithValue("$id", order.id);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$amount", amount);
            command.Parameters.AddWithValue("$description", description);
            command.Parameters.AddWithValue("$status", order.status);
            command.ExecuteNonQuery();
        }
        using (var command = Command(connection,
            "INSERT INTO outbox (id, queue, payload) VALUES ($id, $queue, $payload)", tx))
        {
            command.Parameters.AddWithValue("$id", message.message_id);
            command.Parameters.AddWithValue("$queue", "payment.requests");
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(message));
            command.ExecuteNonQuery();
        }
        tx.Commit();
        return order;
    }

    public List<OrderInfo> GetOrders(string userId)
    {
        var orders = new List<OrderInfo>();
        using var connection = Open();
        using var command = Command(connection,
            "SELECT id, user_id, amount, description, status FROM orders WHERE user_id = $user ORDER BY rowid DESC");
        command.Parameters.AddWithValue("$user", userId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            orders.Add(new OrderInfo(reader.GetString(0), reader.GetString(1),
                reader.GetInt64(2), reader.GetString(3), reader.GetString(4)));
        return orders;
    }

    public OrderInfo? GetOrder(string id, string userId)
    {
        using var connection = Open();
        using var command = Command(connection,
            "SELECT id, user_id, amount, description, status FROM orders WHERE id = $id AND user_id = $user");
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$user", userId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return new OrderInfo(reader.GetString(0), reader.GetString(1),
            reader.GetInt64(2), reader.GetString(3), reader.GetString(4));
    }

    public void SavePaymentResult(PaymentResult result)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        using (var inbox = Command(connection,
            "INSERT OR IGNORE INTO inbox (message_id) VALUES ($id)", tx))
        {
            inbox.Parameters.AddWithValue("$id", result.message_id);
            if (inbox.ExecuteNonQuery() == 0)
            {
                tx.Commit();
                return;
            }
        }

        using (var command = Command(connection,
            "UPDATE orders SET status = $status WHERE id = $id AND user_id = $user AND status = 'PENDING'", tx))
        {
            command.Parameters.AddWithValue("$status", result.success ? "PAID" : "FAILED");
            command.Parameters.AddWithValue("$id", result.order_id);
            command.Parameters.AddWithValue("$user", result.user_id);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public List<OutboxItem> GetUnsent()
    {
        var items = new List<OutboxItem>();
        using var connection = Open();
        using var command = Command(connection,
            "SELECT id, queue, payload FROM outbox WHERE sent = 0 ORDER BY rowid LIMIT 20");
        using var reader = command.ExecuteReader();
        while (reader.Read())
            items.Add(new OutboxItem(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return items;
    }

    public void MarkSent(string id)
    {
        using var connection = Open();
        using var command = Command(connection, "UPDATE outbox SET sent = 1 WHERE id = $id");
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }
}
