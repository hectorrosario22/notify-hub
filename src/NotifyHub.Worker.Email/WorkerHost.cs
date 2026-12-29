using NotifyHub.Infrastructure;
using NotifyHub.Worker.Common;
using NotifyHub.Worker.Email.Handlers;
using NotifyHub.Worker.Email.Services;
using Rebus.Config;
using Rebus.Retry.Simple;

namespace NotifyHub.Worker.Email;

public static class WorkerHost
{
    public static IHost Build(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddScoped<IEmailSender, FakeEmailSender>();
        builder.Services.AddScoped<NotificationDeliveryProcessor>();

        var rabbitUser = builder.Configuration["RabbitMQ:Username"] ?? "guest";
        var rabbitPass = builder.Configuration["RabbitMQ:Password"] ?? "guest";
        var rabbitHost = builder.Configuration["RabbitMQ:Host"] ?? "localhost";
        var connectionString = $"amqp://{rabbitUser}:{rabbitPass}@{rabbitHost}";

        builder.Services.AddRebus(configure => configure
            .Transport(t => t.UseRabbitMq(connectionString, "email-notifications"))
            .Options(o => o.RetryStrategy(
                errorQueueName: "email-notifications-error",
                maxDeliveryAttempts: 3,
                secondLevelRetriesEnabled: true)));

        builder.Services.AutoRegisterHandlersFromAssemblyOf<SendEmailHandler>();

        return builder.Build();
    }
}
