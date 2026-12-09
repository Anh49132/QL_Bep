using System.Text.Json;
using RabbitMQ.Client;

namespace Restaurant.Messaging;

public sealed class RabbitMqPublisher(RabbitMqSettings settings) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IConnection? connection;
    private IChannel? channel;

    public async Task PublishAsync(NewOrderRequested message, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        await gate.WaitAsync(timeout.Token);
        try
        {
            if (channel is null || !channel.IsOpen || connection is null || !connection.IsOpen)
            {
                await ResetAsync();
                connection = await settings.CreateFactory().CreateConnectionAsync(timeout.Token);
                channel = await connection.CreateChannelAsync(new CreateChannelOptions(
                    publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), timeout.Token);
                await settings.DeclareQueueAsync(channel, timeout.Token);
            }
            var properties = new BasicProperties
            {
                Persistent = true, ContentType = "application/json",
                Type = nameof(NewOrderRequested), MessageId = message.MessageId.ToString(),
                Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds())
            };
            // Await publisher confirm; mandatory phát hiện thông điệp không route được.
            await channel.BasicPublishAsync(exchange: "", routingKey: settings.Queue, mandatory: true,
                basicProperties: properties, body: JsonSerializer.SerializeToUtf8Bytes(message), cancellationToken: timeout.Token);
        }
        catch { await ResetAsync(); throw; }
        finally { gate.Release(); }
    }

    private async ValueTask ResetAsync()
    {
        if (channel is not null) { await channel.DisposeAsync(); channel = null; }
        if (connection is not null) { await connection.DisposeAsync(); connection = null; }
    }

    public async ValueTask DisposeAsync() { await ResetAsync(); gate.Dispose(); }
}
