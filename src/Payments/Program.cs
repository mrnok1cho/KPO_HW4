var builder = WebApplication.CreateBuilder(args);
var database = new PaymentsDatabase(Environment.GetEnvironmentVariable("DB_PATH") ?? "data/payments.db");
database.Initialize();

builder.Services.AddSingleton(database);
builder.Services.AddHostedService<PaymentsPublisher>();
builder.Services.AddHostedService<PaymentsConsumer>();
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/accounts", (AccountRequest request, PaymentsDatabase db) =>
{
    if (string.IsNullOrWhiteSpace(request.user_id))
        return (IResult)Results.BadRequest(new { error = "Не указан user_id" });

    bool created = db.CreateAccount(request.user_id.Trim());
    return created
        ? Results.Created($"/accounts/{Uri.EscapeDataString(request.user_id.Trim())}", new { user_id = request.user_id.Trim(), balance = 0 })
        : Results.Conflict(new { error = "Счет уже существует" });
});

app.MapPost("/accounts/topup", (TopUpRequest request, PaymentsDatabase db) =>
{
    if (string.IsNullOrWhiteSpace(request.user_id) || request.amount <= 0 || request.amount > 1_000_000_000)
        return (IResult)Results.BadRequest(new { error = "Нужны user_id и amount от 1 до 1000000000" });

    var balance = db.TopUp(request.user_id.Trim(), request.amount);
    return balance == null
        ? Results.NotFound(new { error = "Счет не найден или превышен лимит баланса" })
        : Results.Ok(new { user_id = request.user_id.Trim(), balance });
});

app.MapGet("/accounts/{userId}", (string userId, PaymentsDatabase db) =>
{
    long? balance = db.GetBalance(userId);
    return balance == null
        ? (IResult)Results.NotFound(new { error = "Счет не найден" })
        : Results.Ok(new { user_id = userId, balance });
});

app.Run();

public record AccountRequest(string user_id);
public record TopUpRequest(string user_id, long amount);
public record PaymentRequest(string message_id, string order_id, string user_id, long amount);
public record PaymentResult(string message_id, string order_id, string user_id, bool success, string reason);
public record OutboxItem(string id, string queue, string payload);
