using Restaurant.Messaging;

namespace Order.Api.Orders;

public sealed class OrderDispatch(RabbitMqPublisher publisher, ILogger<OrderDispatch> logger)
{
    public async Task<bool> TryPublishAsync(Guid orderId, DateTimeOffset createdAt)
    {
        // Một yêu cầu xử lý cho mỗi đơn: MessageId ổn định khi phát lại thủ công.
        var message = new NewOrderRequested(orderId, orderId, createdAt);
        try
        {
            await publisher.PublishAsync(message);
            logger.LogInformation("Order {OrderId}, message {MessageId}: broker confirmed", orderId, message.MessageId);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Order {OrderId}, message {MessageId}: saved but publish not confirmed; replay Pending orders", orderId, message.MessageId);
            return false;
        }
    }
}
