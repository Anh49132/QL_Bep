using Kitchen.Worker;
using Npgsql;
using Restaurant.Messaging;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(builder.Configuration.GetSection("RabbitMq").Get<RabbitMqSettings>() ?? new());
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("RestaurantDb")
    ?? throw new InvalidOperationException("Missing RestaurantDb connection string.")));
builder.Services.AddHostedService<Worker>();

await builder.Build().RunAsync();
