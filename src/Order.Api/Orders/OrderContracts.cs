namespace Order.Api.Orders;

public sealed record CreateOrderRequest(
    int TableNumber,
    Guid TableSessionId,
    string? CustomerCode,
    List<CreateOrderItemRequest?>? Items,
    string? Notes);

public sealed record CreateOrderItemRequest(int MenuItemId, int Quantity, string? Notes);

public sealed record OrderCreatedResponse(Guid Id, string Code, string Status, decimal Total, string LookupUrl,
    bool ProcessingQueued, string? Warning);

public sealed record OrderItemResponse(int MenuItemId, string Name, decimal UnitPrice, int Quantity, decimal Subtotal, string? Notes);

public sealed record OrderResponse(
    Guid Id, string Code, int TableNumber, Guid TableSessionId, string CustomerCode,
    DateTimeOffset CreatedAt, string Status, string? Notes, decimal Total, List<OrderItemResponse> Items);

public sealed record OrderFilters(int? TableNumber = null, Guid? TableSessionId = null,
    string? CustomerCode = null, string? Status = null, int Skip = 0, int Take = 50);
