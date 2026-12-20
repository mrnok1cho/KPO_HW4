var builder = WebApplication.CreateBuilder(args);
var database = new OrdersDatabase(Environment.GetEnvironmentVariable("DB_PATH") ?? "data/orders.db");
database.Initialize();

builder.Services.AddSingleton(database);
builder.Services.AddHostedService<OrdersPublisher>();
builder.Services.AddHostedService<OrdersConsumer>();
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/orders", (NewOrder request, OrdersDatabase db) =>
{
    if (string.IsNullOrWhiteSpace(request.user_id) || request.amount <= 0 || request.amount > 1_000_000_000)
        return (IResult)Results.BadRequest(new { error = "Нужны user_id и amount от 1 до 1000000000" });

    var order = db.CreateOrder(request.user_id.Trim(), request.amount, request.description ?? "");
    return Results.Accepted($"/orders/{order.id}?user_id={Uri.EscapeDataString(order.user_id)}", order);
});

app.MapGet("/orders", (string? user_id, OrdersDatabase db) =>
{
    if (string.IsNullOrWhiteSpace(user_id))
        return (IResult)Results.BadRequest(new { error = "Не указан user_id" });

    return Results.Ok(db.GetOrders(user_id));
});

app.MapGet("/orders/{id}", (string id, string? user_id, OrdersDatabase db) =>
{
    if (string.IsNullOrWhiteSpace(user_id))
        return (IResult)Results.BadRequest(new { error = "Не указан user_id" });

    var order = db.GetOrder(id, user_id);
    return order == null ? Results.NotFound(new { error = "Заказ не найден" }) : Results.Ok(order);
});

app.Run();

public record NewOrder(string user_id, long amount, string? description);
public record OrderInfo(string id, string user_id, long amount, string description, string status);
public record PaymentRequest(string message_id, string order_id, string user_id, long amount);
public record PaymentResult(string message_id, string order_id, string user_id, bool success, string reason);
public record OutboxItem(string id, string queue, string payload);
