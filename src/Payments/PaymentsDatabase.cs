using Microsoft.Data.Sqlite;
using System.Text.Json;

public class PaymentsDatabase
{
    private readonly string _connectionString;

    public PaymentsDatabase(string path)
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
            CREATE TABLE IF NOT EXISTS accounts (
                user_id TEXT PRIMARY KEY,
                balance INTEGER NOT NULL DEFAULT 0 CHECK(balance >= 0)
            );
            CREATE TABLE IF NOT EXISTS payments (
                order_id TEXT PRIMARY KEY,
                user_id TEXT NOT NULL,
                amount INTEGER NOT NULL,
                success INTEGER NOT NULL,
                reason TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS inbox (
                message_id TEXT PRIMARY KEY
            );
            CREATE TABLE IF NOT EXISTS outbox (
                id TEXT PRIMARY KEY,
                queue TEXT NOT NULL,
                payload TEXT NOT NULL,
                sent INTEGER NOT NULL DEFAULT 0
            );
            """);
        command.ExecuteNonQuery();
    }

    public bool CreateAccount(string userId)
    {
        using var connection = Open();
        using var command = Command(connection,
            "INSERT OR IGNORE INTO accounts (user_id, balance) VALUES ($user, 0)");
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteNonQuery() == 1;
    }

    public long? GetBalance(string userId)
    {
        using var connection = Open();
        using var command = Command(connection,
            "SELECT balance FROM accounts WHERE user_id = $user");
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteScalar() is long balance ? balance : null;
    }

    public long? TopUp(string userId, long amount)
    {
        if (amount <= 0 || amount > 1_000_000_000)
            return null;

        using var connection = Open();
        using var command = Command(connection, """
            UPDATE accounts SET balance = balance + $amount
            WHERE user_id = $user AND balance <= 9000000000000 - $amount
            """);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$amount", amount);
        if (command.ExecuteNonQuery() == 0)
            return null;
        return GetBalance(userId);
    }

    public void ProcessPayment(PaymentRequest request)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();

        using (var inbox = Command(connection,
            "INSERT OR IGNORE INTO inbox (message_id) VALUES ($id)", tx))
        {
            inbox.Parameters.AddWithValue("$id", request.message_id);
            if (inbox.ExecuteNonQuery() == 0)
            {
                tx.Commit();
                return;
            }
        }

        using (var previous = Command(connection,
            "SELECT order_id FROM payments WHERE order_id = $order", tx))
        {
            previous.Parameters.AddWithValue("$order", request.order_id);
            if (previous.ExecuteScalar() != null)
            {
                tx.Commit();
                return;
            }
        }

        bool success;
        string reason;

        using (var debit = Command(connection, """
            UPDATE accounts SET balance = balance - $amount
            WHERE user_id = $user AND balance >= $amount
            """, tx))
        {
            debit.Parameters.AddWithValue("$user", request.user_id);
            debit.Parameters.AddWithValue("$amount", request.amount);
            success = request.amount > 0 && debit.ExecuteNonQuery() == 1;
        }

        if (success)
        {
            reason = "Оплата прошла";
        }
        else
        {
            using var check = Command(connection,
                "SELECT 1 FROM accounts WHERE user_id = $user", tx);
            check.Parameters.AddWithValue("$user", request.user_id);
            reason = check.ExecuteScalar() == null ? "Счет не найден" : "Недостаточно денег";
        }

        using (var payment = Command(connection, """
            INSERT INTO payments (order_id, user_id, amount, success, reason)
            VALUES ($order, $user, $amount, $success, $reason)
            """, tx))
        {
            payment.Parameters.AddWithValue("$order", request.order_id);
            payment.Parameters.AddWithValue("$user", request.user_id);
            payment.Parameters.AddWithValue("$amount", request.amount);
            payment.Parameters.AddWithValue("$success", success ? 1 : 0);
            payment.Parameters.AddWithValue("$reason", reason);
            payment.ExecuteNonQuery();
        }

        var result = new PaymentResult(Guid.NewGuid().ToString("N"),
            request.order_id, request.user_id, success, reason);
        using (var outbox = Command(connection,
            "INSERT INTO outbox (id, queue, payload) VALUES ($id, $queue, $payload)", tx))
        {
            outbox.Parameters.AddWithValue("$id", result.message_id);
            outbox.Parameters.AddWithValue("$queue", "payment.results");
            outbox.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(result));
            outbox.ExecuteNonQuery();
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
