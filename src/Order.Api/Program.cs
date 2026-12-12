using Microsoft.EntityFrameworkCore;
using Order.Api.Data;
using Order.Api.Orders;
using Restaurant.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<RestaurantDbContext>(options => options
    .UseNpgsql(builder.Configuration.GetConnectionString("RestaurantDb"))
    .UseSeeding(SampleData.Seed)
    .UseAsyncSeeding(SampleData.SeedAsync));
builder.Services.AddProblemDetails();
builder.Services.AddCors(options => options.AddPolicy("RestaurantWeb", policy => policy
    .WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
    .WithMethods("GET", "POST").AllowAnyHeader()));
builder.Services.AddSingleton(builder.Configuration.GetSection("RabbitMq").Get<RabbitMqSettings>() ?? new());
builder.Services.AddSingleton<RabbitMqPublisher>();
builder.Services.AddSingleton<OrderDispatch>();
var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors("RestaurantWeb");
app.UseStaticFiles();

if (args.Contains("--republish-pending"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
    var dispatch = scope.ServiceProvider.GetRequiredService<OrderDispatch>();
    var pending = await db.Orders.AsNoTracking().Where(x => x.Status == Order.Api.Models.OrderStatus.Pending)
        .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Select(x => new { x.Id, x.CreatedAt }).ToListAsync();
    foreach (var order in pending)
        if (!await dispatch.TryPublishAsync(order.Id, order.CreatedAt))
            throw new InvalidOperationException($"Cannot republish order {order.Id}; broker is unavailable.");
    app.Logger.LogInformation("Republished {Count} Pending orders. Duplicates are safe for the Worker.", pending.Count);
    return;
}

// Lệnh khởi tạo riêng: không bắt API thường phải migrate DB mỗi lần khởi động.
if (args.Contains("--migrate"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<RestaurantDbContext>();
    await db.Database.MigrateAsync();
    app.Logger.LogInformation("Database migration and sample data completed.");
    return;
}

app.MapGet("/", () => Results.Ok(new { service = "Order.Api", week = 1 }));
app.MapGet("/health", () => Results.Ok(new { service = "Order.Api", status = "ok" }));
app.MapGet("/menu", async (RestaurantDbContext db, CancellationToken cancellationToken) =>
    Results.Ok(await db.MenuItems.AsNoTracking()
        .Where(x => x.IsAvailable)
        .OrderBy(x => x.Category).ThenBy(x => x.Id)
        .Select(x => new { x.Id, x.Name, x.Price, x.Category, x.ImageUrl, x.ImageAlt, x.ImageSource })
        .ToListAsync(cancellationToken)));

app.MapOrderEndpoints();
app.Run();
