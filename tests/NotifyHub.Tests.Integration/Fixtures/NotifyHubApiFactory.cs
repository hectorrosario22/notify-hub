using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace NotifyHub.Tests.Integration.Fixtures;

/// <summary>
/// Integration test factory that connects to infrastructure services
/// started via docker compose (postgres + rabbitmq) and hosts the API plus the three workers.
/// Run `docker compose up postgres rabbitmq -d` before running integration tests.
/// </summary>
public class NotifyHubApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string AdminConnection =
        "Host=localhost;Port=5432;Database=postgres;Username=notifyhub;Password=notifyhub";

    private const string TestDbConnection =
        "Host=localhost;Port=5432;Database=notifyhub_test;Username=notifyhub;Password=notifyhub";

    private readonly List<IHost> _workerHosts = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", TestDbConnection);
        builder.UseSetting("RabbitMQ:Host", "localhost");
        builder.UseSetting("RabbitMQ:Port", "5672");
        builder.UseSetting("RabbitMQ:Username", "notifyhub");
        builder.UseSetting("RabbitMQ:Password", "notifyhub");
        builder.UseEnvironment("Development");
    }

    public async Task InitializeAsync()
    {
        await using var conn = new NpgsqlConnection(AdminConnection);
        await conn.OpenAsync();

        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT 1 FROM pg_database WHERE datname = 'notifyhub_test'";
        var exists = await checkCmd.ExecuteScalarAsync();

        if (exists is null)
        {
            await using var createCmd = conn.CreateCommand();
            createCmd.CommandText = "CREATE DATABASE notifyhub_test";
            await createCmd.ExecuteNonQueryAsync();
        }

        var workerArgs = new[]
        {
            $"--ConnectionStrings:Default={TestDbConnection}",
            "--RabbitMQ:Host=localhost",
            "--RabbitMQ:Username=notifyhub",
            "--RabbitMQ:Password=notifyhub"
        };

        var hosts = new[]
        {
            NotifyHub.Worker.Email.WorkerHost.Build(workerArgs),
            NotifyHub.Worker.Sms.WorkerHost.Build(workerArgs),
            NotifyHub.Worker.WhatsApp.WorkerHost.Build(workerArgs)
        };

        foreach (var host in hosts)
        {
            await host.StartAsync();
            _workerHosts.Add(host);
        }
    }

    public new async Task DisposeAsync()
    {
        foreach (var host in _workerHosts)
        {
            await host.StopAsync();
            host.Dispose();
        }

        await base.DisposeAsync();
    }
}
