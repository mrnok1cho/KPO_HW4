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

public class PaymentsPublisher : BackgroundService
{
    private readonly PaymentsDatabase _db;
    private readonly ILogger<PaymentsPublisher> _logger;

    public PaymentsPublisher(PaymentsDatabase db, ILogger<PaymentsPublisher> logger)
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

public class PaymentsConsumer : BackgroundService
{
    private readonly PaymentsDatabase _db;
    private readonly ILogger<PaymentsConsumer> _logger;

    public PaymentsConsumer(PaymentsDatabase db, ILogger<PaymentsConsumer> logger)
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

                while (!token.IsCancellationRequested)
                {
                    var message = channel.BasicGet("payment.requests", false);
                    if (message == null)
                    {
                        await Task.Delay(300, token);
                        continue;
                    }

                    try
                    {
                        var request = JsonSerializer.Deserialize<PaymentRequest>(message.Body.ToArray());
                        if (request == null || string.IsNullOrWhiteSpace(request.message_id) ||
                            string.IsNullOrWhiteSpace(request.order_id) || string.IsNullOrWhiteSpace(request.user_id) ||
                            request.amount <= 0)
                            throw new JsonException("Неверное событие");
                        _db.ProcessPayment(request);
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
