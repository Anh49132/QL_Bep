namespace Restaurant.Messaging;

public sealed record NewOrderRequested(Guid MessageId, Guid OrderId, DateTimeOffset OccurredAt);
