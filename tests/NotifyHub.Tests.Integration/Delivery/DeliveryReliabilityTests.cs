using System.Net;
using System.Net.Http.Json;
using NotifyHub.Contracts.Requests;
using NotifyHub.Contracts.Responses;
using NotifyHub.Tests.Integration.Fixtures;

namespace NotifyHub.Tests.Integration.Delivery;

[Collection(IntegrationTestCollection.Name)]
public class DeliveryReliabilityTests(NotifyHubApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

    private async Task<NotificationResponse> CreateNotificationAsync(Dictionary<string, string> channels)
    {
        var request = new CreateNotificationRequest(Guid.NewGuid(), "Delivery test", "Body", channels);
        var response = await _client.PostAsJsonAsync("/notifications", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = await response.Content.ReadFromJsonAsync<NotificationResponse>();
        Assert.NotNull(created);
        return created!;
    }

    private async Task<NotificationResponse> GetNotificationAsync(Guid id)
    {
        var response = await _client.GetAsync($"/notifications/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var notification = await response.Content.ReadFromJsonAsync<NotificationResponse>();
        Assert.NotNull(notification);
        return notification!;
    }

    [Fact]
    public async Task TransientFailure_IsRetriedAndEndsSentWithNoStaleError()
    {
        var recipient = $"transient-fail-{Guid.NewGuid():N}@example.test";
        var created = await CreateNotificationAsync(new Dictionary<string, string> { { "email", recipient } });
        Assert.Equal("pending", created.Deliveries.Single().Status);

        var notification = await Polling.WaitForAsync(
            () => GetNotificationAsync(created.Id),
            n => n.Deliveries.Single().Status == "sent",
            WaitTimeout,
            "transient email delivery to be sent");

        var delivery = notification.Deliveries.Single();
        Assert.Equal("sent", delivery.Status);
        Assert.Equal(1, delivery.RetryCount);
        Assert.Null(delivery.ErrorMessage);
        Assert.NotNull(delivery.SentAt);
        Assert.Equal("delivered", notification.Status);
    }

    [Fact]
    public async Task PermanentFailure_AttemptsThreeTimesThenFailsAndMovesToErrorQueue()
    {
        var recipient = $"permanent-fail-{Guid.NewGuid():N}@example.test";
        var created = await CreateNotificationAsync(new Dictionary<string, string> { { "email", recipient } });

        var notification = await Polling.WaitForAsync(
            () => GetNotificationAsync(created.Id),
            n => n.Deliveries.Single().Status == "failed",
            WaitTimeout,
            "permanent email delivery to fail");

        var delivery = notification.Deliveries.Single();
        Assert.Equal("failed", delivery.Status);
        Assert.Equal(3, delivery.RetryCount);
        Assert.NotNull(delivery.ErrorMessage);
        Assert.Contains("permanent", delivery.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("failed", notification.Status);

        using var rabbit = new RabbitMqManagementClient();
        var errorMessages = await Polling.WaitForAsync(
            () => rabbit.GetMessagesAsync("email-notifications-error"),
            messages => RabbitMqManagementClient.ContainsDelivery(messages, notification.Id, delivery.Id),
            WaitTimeout,
            "permanent failure message in email-notifications-error");

        Assert.True(RabbitMqManagementClient.ContainsDelivery(errorMessages, notification.Id, delivery.Id));
    }

    [Fact]
    public async Task ConcurrentChannelDeliveries_EndWithCorrectAggregateStatus()
    {
        var created = await CreateNotificationAsync(new Dictionary<string, string>
        {
            { "email", $"concurrent-email-{Guid.NewGuid():N}@example.test" },
            { "sms", $"+1555{Guid.NewGuid().ToString("N")[..7]}" }
        });
        Assert.Equal("pending", created.Status);

        var notification = await Polling.WaitForAsync(
            () => GetNotificationAsync(created.Id),
            n => n.Deliveries.All(d => d.Status == "sent"),
            WaitTimeout,
            "concurrent email and sms deliveries to be sent");

        Assert.Equal("delivered", notification.Status);
        Assert.All(notification.Deliveries, delivery =>
        {
            Assert.Equal("sent", delivery.Status);
            Assert.Null(delivery.ErrorMessage);
        });
    }
}
