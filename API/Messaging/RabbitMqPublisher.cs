using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using SadcOms.API.Data;
using SadcOms.API.Models.Entities;

namespace SadcOms.API.Messaging;

public interface IEventPublisher
{
    /// <summary>Writes event to the outbox table (same DB transaction as the command).</summary>
    Task EnqueueAsync<T>(T @event, string eventType, CancellationToken ct = default);

    /// <summary>Directly publishes to RabbitMQ (used by outbox relay worker).</summary>
    Task PublishAsync(string eventType, string payload, CancellationToken ct = default);
}

public sealed class RabbitMqPublisher : IEventPublisher, IDisposable
{
    private readonly IConnection _connection;
    private readonly RabbitMQ.Client.IModel _channel;
    private readonly AppDbContext _db;
    private readonly ILogger<RabbitMqPublisher> _logger;
    private const string ExchangeName = "sadc.oms";

    public RabbitMqPublisher(
        IConnectionFactory factory,
        AppDbContext db,
        ILogger<RabbitMqPublisher> logger)
    {
        _db = db;
        _logger = logger;

        // synchronously wait for the async factory if using async factory API
        _connection = factory.CreateConnection();

        // use IModel (classic RabbitMQ.Client channel)
        _channel = _connection.CreateModel();

        // Declare a topic exchange — allows routing by event type pattern
        _channel.ExchangeDeclare(ExchangeName, ExchangeType.Topic, durable: true);

        // Declare queues bound to the exchange
        _channel.QueueDeclare("order.created", durable: true, exclusive: false, autoDelete: false);
        _channel.QueueBind("order.created", ExchangeName, "OrderCreated");
        _channel.QueueDeclare("order.status.changed", durable: true, exclusive: false, autoDelete: false);
        _channel.QueueBind("order.status.changed", ExchangeName, "OrderStatusChanged");
    }

    /// <summary>
    /// Outbox pattern: persists the event to the OutboxMessages table within the
    /// same unit-of-work as the originating command. A relay worker picks it up.
    /// </summary>
    public async Task EnqueueAsync<T>(T @event, string eventType, CancellationToken ct = default)
    {
        var outbox = new OutboxMessage
        {
            EventType = eventType,
            Payload = JsonSerializer.Serialize(@event),
            CreatedAt = DateTime.UtcNow
        };
        _db.OutboxMessages.Add(outbox);
        // Caller is responsible for SaveChangesAsync within the same transaction.
        await Task.CompletedTask;
    }

    /// <summary>
    /// Directly publishes to RabbitMQ. Used by the OutboxRelayService after
    /// it reads unprocessed rows from the outbox table.
    /// </summary>
    public Task PublishAsync(string eventType, string payload, CancellationToken ct = default)
    {
        var body = Encoding.UTF8.GetBytes(payload);

        // Use IBasicProperties from classic client
        var props = _channel.CreateBasicProperties();
        props.Persistent = true;
        props.ContentType = "application/json";
        props.Type = eventType;
        props.Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        // Classic BasicPublish
        _channel.BasicPublish(exchange: ExchangeName, routingKey: eventType, basicProperties: props, body: body);
        _logger.LogDebug("Published {EventType} to exchange {Exchange}", eventType, ExchangeName);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        try { _channel?.Close(); } catch { }
        try { _connection?.Close(); } catch { }
    }
}

/// <summary>
/// Background hosted service that polls the outbox table and relays
/// unprocessed messages to RabbitMQ. Implements at-least-once delivery.
/// </summary>
public sealed class OutboxRelayService(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxRelayService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Outbox relay started");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox relay error");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IEventPublisher>();

        var pending = db.OutboxMessages
            .Where(m => m.ProcessedAt == null && m.RetryCount < 5)
            .OrderBy(m => m.CreatedAt)
            .Take(20)
            .ToList();

        foreach (var msg in pending)
        {
            try
            {
                await publisher.PublishAsync(msg.EventType, msg.Payload, ct);
                msg.ProcessedAt = DateTime.UtcNow;
                logger.LogInformation("Outbox relayed {EventType} {Id}", msg.EventType, msg.Id);
            }
            catch (Exception ex)
            {
                msg.RetryCount++;
                msg.Error = ex.Message;
                logger.LogWarning(ex, "Outbox relay failed for {Id} (attempt {Retry})", msg.Id, msg.RetryCount);
            }
        }

        if (pending.Count > 0)
            await db.SaveChangesAsync(ct);
    }
}
