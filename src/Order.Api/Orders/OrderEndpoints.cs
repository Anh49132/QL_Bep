using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Order.Api.Data;
using Order.Api.Models;
using RestaurantOrder = Order.Api.Models.Order;

namespace Order.Api.Orders;

public static class OrderEndpoints
{
    private const decimal MaxMoney = 9999999999999999.99m; // numeric(18,2)

    private static readonly Expression<Func<RestaurantOrder, OrderResponse>> Response = order => new(
        order.Id, order.Code, order.TableNumber, order.TableSessionId, order.CustomerCode,
        order.CreatedAt, order.Status.ToString(), order.Notes, order.Total,
        order.Items.OrderBy(item => item.Id).Select(item => new OrderItemResponse(
            item.MenuItemId, item.MenuItemName, item.UnitPrice, item.Quantity,
            item.UnitPrice * item.Quantity, item.Notes)).ToList());

    public static void MapOrderEndpoints(this WebApplication app)
    {
        app.MapPost("/orders", CreateOrder);
        app.MapGet("/orders/{id}", GetOrder);
        app.MapGet("/orders", ListOrders);
    }

    private static async Task<IResult> CreateOrder(CreateOrderRequest request, RestaurantDbContext db,
        OrderDispatch dispatch, ILogger<RestaurantDbContext> logger, CancellationToken cancellationToken)
    {
        var errors = Validate(request);
        if (errors.Count > 0) return Invalid(errors, logger, "CreateOrder");

        // Transaction bao gồm kiểm tra DB, tạo lượt (nếu chưa có), đơn và mọi chi tiết.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.RestaurantTables.AnyAsync(x => x.Number == request.TableNumber, cancellationToken))
            errors["tableNumber"] = ["Bàn không tồn tại."];

        var items = request.Items!.Select(x => x!).ToList();
        var menuIds = items.Select(x => x.MenuItemId).ToArray();
        var menu = await db.MenuItems.AsNoTracking().Where(x => menuIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!menu.TryGetValue(item.MenuItemId, out var dish))
                errors[$"items[{index}].menuItemId"] = ["Món không tồn tại."];
            else if (!dish.IsAvailable)
                errors[$"items[{index}].menuItemId"] = [$"Món {dish.Name} hiện ngừng bán."];
        }
        if (errors.Count > 0) return Invalid(errors, logger, "CreateOrder");

        var total = items.Sum(x => menu[x.MenuItemId].Price * x.Quantity);
        if (total > MaxMoney)
            return Invalid(new() { ["items"] = ["Tổng tiền vượt giới hạn lưu trữ."] }, logger, "CreateOrder");

        var customerCode = request.CustomerCode!.Trim();
        var now = DateTimeOffset.UtcNow;
        // ON CONFLICT giữ nguyên lượt cũ, đồng thời tránh hai request đầu tạo trùng UUID.
        // ExecuteSqlInterpolatedAsync tham số hóa giá trị, không ghép dữ liệu client vào SQL.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TableSessions" ("Id", "TableNumber", "CustomerCode", "StartedAt")
            VALUES ({request.TableSessionId}, {request.TableNumber}, {customerCode}, {now})
            ON CONFLICT ("Id") DO NOTHING
            """, cancellationToken);
        var session = await db.TableSessions.SingleAsync(x => x.Id == request.TableSessionId, cancellationToken);
        if (session.TableNumber != request.TableNumber || session.CustomerCode != customerCode || session.EndedAt is not null)
        {
            logger.LogWarning("CreateOrder rejected for table {TableNumber}: session mismatch or closed", request.TableNumber);
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Lượt dùng bàn không hợp lệ.", detail: "Lượt đã kết thúc hoặc không khớp số bàn/mã khách.");
        }

        var order = new RestaurantOrder
        {
            Code = Guid.NewGuid().ToString("N"),
            TableNumber = session.TableNumber,
            TableSessionId = session.Id,
            CustomerCode = session.CustomerCode,
            CreatedAt = now,
            Status = OrderStatus.Pending,
            Notes = request.Notes?.Trim(),
            Total = total,
            Items = items.Select(x => new OrderItem
            {
                MenuItemId = x.MenuItemId,
                MenuItemName = menu[x.MenuItemId].Name,
                UnitPrice = menu[x.MenuItemId].Price,
                Quantity = x.Quantity,
                Notes = x.Notes?.Trim()
            }).ToList()
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Order {OrderId} created: table {TableNumber}, status {Status}, total {Total}",
            order.Id, order.TableNumber, order.Status, order.Total);
        var lookupUrl = $"/orders/{order.Id}";
        // DB đã commit: không báo lỗi tạo đơn khi broker hỏng, tránh khách gửi lại thành đơn mới.
        // ponytail: crash giữa commit/publish cần phát lại Pending thủ công; tuần 8 bổ sung outbox.
        var queued = await dispatch.TryPublishAsync(order.Id, order.CreatedAt);
        return Results.Created(lookupUrl, new OrderCreatedResponse(order.Id, order.Code, order.Status.ToString(), order.Total, lookupUrl,
            queued, queued ? null : "Đơn đã lưu nhưng chưa xác nhận đưa vào queue. Hãy tra cứu đơn, không gửi lại; người vận hành cần phát lại đơn Pending."));
    }

    private static Dictionary<string, string[]> Validate(CreateOrderRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.TableNumber <= 0) errors["tableNumber"] = ["Số bàn phải dương."];
        if (request.TableSessionId == Guid.Empty) errors["tableSessionId"] = ["Mã lượt phải là UUID khác rỗng."];
        if (string.IsNullOrWhiteSpace(request.CustomerCode) || request.CustomerCode.Trim().Length > 80)
            errors["customerCode"] = ["Mã khách bắt buộc, tối đa 80 ký tự sau khi bỏ khoảng trắng đầu/cuối."];
        if (request.Notes?.Length > 1000) errors["notes"] = ["Ghi chú tối đa 1000 ký tự."];
        if (request.Items is null || request.Items.Count is < 1 or > 100)
        {
            errors["items"] = ["Giỏ phải có từ 1 đến 100 dòng món."];
            return errors;
        }
        var seen = new HashSet<int>();
        for (var index = 0; index < request.Items.Count; index++)
        {
            var item = request.Items[index];
            if (item is null) { errors[$"items[{index}]"] = ["Chi tiết món không được null."]; continue; }
            if (item.MenuItemId <= 0) errors[$"items[{index}].menuItemId"] = ["Mã món phải dương."];
            else if (!seen.Add(item.MenuItemId)) errors[$"items[{index}].menuItemId"] = ["Mỗi mã món chỉ xuất hiện một lần; hãy tăng số lượng."];
            if (item.Quantity is < 1 or > 1000) errors[$"items[{index}].quantity"] = ["Số lượng phải từ 1 đến 1000."];
            if (item.Notes?.Length > 1000) errors[$"items[{index}].notes"] = ["Ghi chú món tối đa 1000 ký tự."];
        }
        return errors;
    }

    private static async Task<IResult> GetOrder(string id, RestaurantDbContext db,
        ILogger<RestaurantDbContext> logger, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var orderId) || orderId == Guid.Empty)
            return Invalid(new() { ["id"] = ["Mã đơn phải là UUID khác rỗng."] }, logger, "GetOrder");
        var order = await db.Orders.AsNoTracking().Where(x => x.Id == orderId).Select(Response)
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null)
        {
            logger.LogWarning("Order {OrderId} lookup: not found", orderId);
            return Results.Problem(statusCode: StatusCodes.Status404NotFound,
                title: "Không tìm thấy đơn hàng.", detail: $"Không có đơn với mã {orderId}.");
        }
        return Results.Ok(order);
    }

    private static async Task<IResult> ListOrders([AsParameters] OrderFilters filters, RestaurantDbContext db,
        ILogger<RestaurantDbContext> logger, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (filters.TableNumber <= 0) errors["tableNumber"] = ["Số bàn phải dương."];
        if (filters.TableSessionId == Guid.Empty) errors["tableSessionId"] = ["Mã lượt không được là UUID rỗng."];
        if (filters.CustomerCode is not null && (string.IsNullOrWhiteSpace(filters.CustomerCode) || filters.CustomerCode.Trim().Length > 80))
            errors["customerCode"] = ["Mã khách phải có từ 1 đến 80 ký tự."];
        OrderStatus? status = null;
        if (filters.Status is not null)
        {
            // Chỉ nhận tên trạng thái, không nhận chuỗi số mà Enum.TryParse cũng cho phép.
            var name = Enum.GetNames<OrderStatus>().FirstOrDefault(x => x.Equals(filters.Status, StringComparison.OrdinalIgnoreCase));
            if (name is null) errors["status"] = ["Trạng thái phải là Pending, Preparing, Ready hoặc Cancelled."];
            else status = Enum.Parse<OrderStatus>(name);
        }
        if (filters.Skip < 0) errors["skip"] = ["skip phải không âm."];
        if (filters.Take is < 1 or > 100) errors["take"] = ["take phải từ 1 đến 100."];
        if (errors.Count > 0) return Invalid(errors, logger, "ListOrders");

        var query = db.Orders.AsNoTracking();
        if (filters.TableNumber.HasValue) query = query.Where(x => x.TableNumber == filters.TableNumber.Value);
        if (filters.TableSessionId.HasValue) query = query.Where(x => x.TableSessionId == filters.TableSessionId.Value);
        if (filters.CustomerCode is not null) query = query.Where(x => x.CustomerCode == filters.CustomerCode.Trim());
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        var orders = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip(filters.Skip).Take(filters.Take).Select(Response).ToListAsync(cancellationToken);
        return Results.Ok(orders);
    }

    private static IResult Invalid(Dictionary<string, string[]> errors, ILogger logger, string operation)
    {
        logger.LogWarning("{Operation} rejected: invalid fields {Fields}", operation, string.Join(", ", errors.Keys));
        return Results.ValidationProblem(errors, title: "Dữ liệu không hợp lệ.");
    }
}
