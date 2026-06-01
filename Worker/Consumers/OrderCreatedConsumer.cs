using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace SadcOms.Worker.Consumers;

/// <summary>
/// Consumes OrderCreated events from RabbitMQ.
/// Simulates fulfillment allocation with artificial latency.
/// Implements manual acknowledgement and exponential back-off retry.
/// Messages that fail after max retries are dead-lettered (nacked without requeue).
/// </summary>
public class OrderCreatedConsumer(
    IConnectionFactory factory,
    ILogger<OrderCreatedConsumer> logger) : BackgroundService
{
    private const string QueueName = "order.created";
    private const int MaxRetries = 3;
    private IConnection? _connection;
    private IModel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ConnectWithRetryAsync(stoppingToken);

        var consumer = new EventingBasicConsumer(_channel!);
        consumer.Received += async (_, ea) =>
        {
            var retryCount = GetRetryCount(ea.BasicProperties);
            try
            {
                await ProcessMessageAsync(ea.Body.ToArray(), stoppingToken);
                _channel!.BasicAck(ea.DeliveryTag, false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to process OrderCreated (retry {Retry}/{Max})", retryCount, MaxRetries);

                if (retryCount >= MaxRetries)
                {
                    logger.LogWarning("Message exceeded max retries — discarding (dead-letter in prod)");
                    _channel!.BasicNack(ea.DeliveryTag, false, requeue: false);
                }
                else
                {
                    // Requeue with delay for simple retry; production would use a DLX + TTL queue
                    var delay = TimeSpan.FromSeconds(Math.Pow(2, retryCount));
                    logger.LogInformation("Requeueing after {Delay}s", delay.TotalSeconds);
                    await Task.Delay(delay, stoppingToken);
                    var props = _channel!.CreateBasicProperties();

                    props.Persistent = true;
                    props.Headers = ea.BasicProperties.Headers ?? new Dictionary<string, object>();

                    props.Headers["x-retry-count"] = retryCount + 1;

                    _channel.BasicPublish(
                        exchange: "",
                        routingKey: QueueName,
                        basicProperties: props,
                        body: ea.Body);

                    _channel.BasicAck(ea.DeliveryTag, false);
                }
            }
        };

        _channel!.BasicConsume(QueueName, autoAck: false, consumer);

        // Keep alive until cancellation
        while (!stoppingToken.IsCancellationRequested)
            await Task.Delay(1000, stoppingToken);
    }

    private async Task ProcessMessageAsync(byte[] body, CancellationToken ct)
    {
        var json = Encoding.UTF8.GetString(body);
        var evt = JsonSerializer.Deserialize<OrderCreatedEvent>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        if (evt is null)
            throw new InvalidOperationException("Null payload");

        logger.LogInformation(
            "Processing OrderCreated: {OrderId} | {Currency} {Total} | {LineItemCount} items",
            evt.OrderId, evt.CurrencyCode, evt.TotalAmount, evt.LineItemCount);

        // Simulate downstream fulfillment processing
        // In a real system this would:
        //   1. Reserve inventory in a warehouse system
        //   2. Create a pick-list
        //   3. Notify the customer via email
        //   4. Update the order status to Paid/Fulfilled via API

        await SimulateFulfillmentAllocationAsync(evt, ct);

        logger.LogInformation("Fulfillment allocated for order {OrderId}", evt.OrderId);
    }

    private async Task SimulateFulfillmentAllocationAsync(OrderCreatedEvent evt, CancellationToken ct)
    {
        // Simulate varying processing times (50–300ms)
        var processingMs = Random.Shared.Next(50, 300);
        logger.LogDebug("Simulating {Ms}ms fulfillment allocation for {OrderId}", processingMs, evt.OrderId);
        await Task.Delay(processingMs, ct);

        // Simulate occasional transient failure (10% chance) to test retry
        if (Random.Shared.NextDouble() < 0.10)
            throw new InvalidOperationException($"Transient fulfillment failure for order {evt.OrderId}");
    }

    private static int GetRetryCount(IBasicProperties props)
    {
        if (props.Headers != null &&
            props.Headers.TryGetValue("x-retry-count", out var val) &&
            val is int count)
            return count;
        return 0;
    }

    private async Task ConnectWithRetryAsync(CancellationToken ct)
    {
        var attempts = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _connection = factory.CreateConnection();
                _channel = _connection.CreateModel();
                _channel.BasicQos(0, prefetchCount: 10, global: false);
                logger.LogInformation("Connected to RabbitMQ");
                return;
            }
            catch (BrokerUnreachableException ex)
            {
                attempts++;
                var delay = TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempts)));
                logger.LogWarning(ex, "RabbitMQ unavailable, retrying in {Delay}s (attempt {Attempt})",
                    delay.TotalSeconds, attempts);
                await Task.Delay(delay, ct);
            }
        }
    }

    public override void Dispose()
    {
        _channel?.Close();
        _connection?.Close();
        base.Dispose();
    }
}

public record OrderCreatedEvent(
    Guid OrderId,
    Guid CustomerId,
    string CurrencyCode,
    decimal TotalAmount,
    int LineItemCount,
    DateTime CreatedAt
);
