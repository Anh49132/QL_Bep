using System.Text.Json;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Restaurant.Messaging;

namespace Kitchen.Worker;

public sealed class Worker(RabbitMqSettings settings, NpgsqlDataSource database, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ConsumeAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Kitchen connection failed; reconnecting in 3 seconds");
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        await using var connection = await settings.CreateFactory().CreateConnectionAsync(connectTimeout.Token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: connectTimeout.Token);
        await settings.DeclareQueueAsync(channel, connectTimeout.Token);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: connectTimeout.Token);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            NewOrderRequested? message;
            try
            {
                // Đọc body trong callback, không giữ bộ nhớ client sau khi callback kết thúc.
                message = JsonSerializer.Deserialize<NewOrderRequested>(delivery.Body.Span);
                if (message is null || message.MessageId == Guid.Empty || message.OrderId == Guid.Empty || message.OccurredAt == default)
                    throw new JsonException("Invalid message identifiers or time.");
            }
            catch (JsonException exception)
            {
                // ponytail: chưa có DLQ tuần 4; tuần 8 bổ sung lưu thông điệp lỗi để điều tra/phát lại.
                logger.LogError(exception, "Reject invalid message {MessageId}; no requeue", delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                return;
            }

            logger.LogInformation("Received message {MessageId}, order {OrderId}, redelivered {Redelivered}",
                message.MessageId, message.OrderId, delivery.Redelivered);
            try
            {
                // UPDATE có điều kiện đọc trạng thái mới nhất; autocommit trước khi ack.
                await using var update = database.CreateCommand("""
                    UPDATE "Orders" SET "Status" = 'Preparing'
                    WHERE "Id" = $1 AND "Status" = 'Pending'
                    """);
                update.Parameters.AddWithValue(message.OrderId);
                var changed = await update.ExecuteNonQueryAsync(stoppingToken);
                if (changed == 1)
                    logger.LogInformation("Order {OrderId}, message {MessageId}: Pending -> Preparing", message.OrderId, message.MessageId);
                else
                {
                    await using var read = database.CreateCommand("SELECT \"Status\" FROM \"Orders\" WHERE \"Id\" = $1");
                    read.Parameters.AddWithValue(message.OrderId);
                    var status = await read.ExecuteScalarAsync(stoppingToken);
                    logger.LogInformation("Order {OrderId}, message {MessageId}: skipped, current status {Status}",
                        message.OrderId, message.MessageId, status ?? "NotFound");
                }
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { /* đóng channel sẽ giao lại */ }
            catch (Exception exception)
            {
                logger.LogError(exception, "Order {OrderId}, message {MessageId}: processing/ack failed; retry", message.OrderId, message.MessageId);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                if (channel.IsOpen)
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
            }
        };
        await channel.BasicConsumeAsync(settings.Queue, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
        logger.LogInformation("Kitchen consuming queue {Queue}: prefetch 1, manual ack, single active consumer", settings.Queue);
        while (connection.IsOpen && channel.IsOpen)
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
    }
}
