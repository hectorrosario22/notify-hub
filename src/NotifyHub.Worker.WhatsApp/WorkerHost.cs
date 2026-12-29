using NotifyHub.Infrastructure;
using NotifyHub.Worker.Common;
using NotifyHub.Worker.WhatsApp.Handlers;
using NotifyHub.Worker.WhatsApp.Services;
using Rebus.Config;
using Rebus.Retry.Simple;

namespace NotifyHub.Worker.WhatsApp;

public static class WorkerHost
{
    public static IHost Build(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddScoped<IWhatsAppSender, FakeWhatsAppSender>();
        builder.Services.AddScoped<NotificationDeliveryProcessor>();

        var rabbitUser = builder.Configuration["RabbitMQ:Username"] ?? "guest";
        var rabbitPass = builder.Configuration["RabbitMQ:Password"] ?? "guest";
        var rabbitHost = builder.Configuration["RabbitMQ:Host"] ?? "localhost";
        var connectionString = $"amqp://{rabbitUser}:{rabbitPass}@{rabbitHost}";

        builder.Services.AddRebus(configure => configure
            .Transport(t => t.UseRabbitMq(connectionString, "whatsapp-notifications"))
            .Options(o => o.RetryStrategy(
                errorQueueName: "whatsapp-notifications-error",
                maxDeliveryAttempts: 3,
                secondLevelRetriesEnabled: true)));

        builder.Services.AutoRegisterHandlersFromAssemblyOf<SendWhatsAppHandler>();

        return builder.Build();
    }
}
