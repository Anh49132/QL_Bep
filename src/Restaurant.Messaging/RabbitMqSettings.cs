using RabbitMQ.Client;

namespace Restaurant.Messaging;

public sealed class RabbitMqSettings
{
    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "bepnha";
    public string Password { get; set; } = "";
    public string VirtualHost { get; set; } = "/";
    public string Queue { get; set; } = "kitchen.orders";
    public int TimeoutSeconds { get; set; } = 5;

    public ConnectionFactory CreateFactory() => new()
    {
        HostName = HostName, Port = Port, UserName = UserName, Password = Password,
        VirtualHost = VirtualHost, AutomaticRecoveryEnabled = false,
        ConsumerDispatchConcurrency = 1,
        RequestedConnectionTimeout = TimeSpan.FromSeconds(TimeoutSeconds)
    };

    public Task<QueueDeclareOk> DeclareQueueAsync(IChannel channel, CancellationToken cancellationToken) =>
        channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-single-active-consumer"] = true },
            cancellationToken: cancellationToken);
}
