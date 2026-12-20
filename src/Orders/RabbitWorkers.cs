using RabbitMQ.Client;
using System.Text;
using System.Text.Json;

public static class RabbitConnection
{
    public static ConnectionFactory CreateFactory() => new()
    {
        HostName = Environment.GetEnvironmentVariable("RABBIT_HOST") ?? "rabbitmq",
        UserName = Environment.GetEnvironmentVariable("RABBIT_USER") ?? "guest",
        Password = Environment.GetEnvironmentVariable("RABBIT_PASSWORD") ?? "guest",
        RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
    };
}

public class OrdersPublisher : BackgroundService
{
    private readonly OrdersDatabase _db;
    private readonly ILogger<OrdersPublisher> _logger;

    public OrdersPublisher(OrdersDatabase db, ILogger<OrdersPublisher> logger)
    {
        _db = db;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var connection = RabbitConnection.CreateFactory().CreateConnection();
                using var channel = connection.CreateModel();
                channel.QueueDeclare("payment.requests", true, false, false, null);
                channel.ConfirmSelect();

                while (!token.IsCancellationRequested)
                {
                    foreach (var item in _db.GetUnsent())
                    {
                        var properties = channel.CreateBasicProperties();
                        properties.Persistent = true;
                        channel.BasicPublish("", item.queue, false, properties,
                            Encoding.UTF8.GetBytes(item.payload));
                        if (!channel.WaitForConfirms(TimeSpan.FromSeconds(5)))
                            throw new Exception("RabbitMQ не подтвердил сообщение");
                        _db.MarkSent(item.id);
                    }
                    await Task.Delay(300, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Очередь недоступна: {Message}", ex.Message);
                await Task.Delay(1000, token);
            }
        }
    }
}

public class OrdersConsumer : BackgroundService
{
    private readonly OrdersDatabase _db;
    private readonly ILogger<OrdersConsumer> _logger;

    public OrdersConsumer(OrdersDatabase db, ILogger<OrdersConsumer> logger)
    {
        _db = db;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var connection = RabbitConnection.CreateFactory().CreateConnection();
                using var channel = connection.CreateModel();
                channel.QueueDeclare("payment.results", true, false, false, null);

                while (!token.IsCancellationRequested)
                {
                    var message = channel.BasicGet("payment.results", false);
                    if (message == null)
                    {
                        await Task.Delay(300, token);
                        continue;
                    }

                    try
                    {
                        var result = JsonSerializer.Deserialize<PaymentResult>(message.Body.ToArray());
                        if (result == null || string.IsNullOrWhiteSpace(result.message_id) ||
                            string.IsNullOrWhiteSpace(result.order_id) || string.IsNullOrWhiteSpace(result.user_id))
                            throw new JsonException("Неверное событие");
                        _db.SavePaymentResult(result);
                        channel.BasicAck(message.DeliveryTag, false);
                    }
                    catch (JsonException ex)
                    {
                        _logger.LogWarning("Неверное сообщение: {Message}", ex.Message);
                        channel.BasicReject(message.DeliveryTag, false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning("Ошибка обработки: {Message}", ex.Message);
                        channel.BasicNack(message.DeliveryTag, false, true);
                        await Task.Delay(1000, token);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Очередь недоступна: {Message}", ex.Message);
                await Task.Delay(1000, token);
            }
        }
    }
}
