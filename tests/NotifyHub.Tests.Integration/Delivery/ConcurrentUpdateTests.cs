using Microsoft.Extensions.DependencyInjection;
using NotifyHub.Core.Entities;
using NotifyHub.Core.Enums;
using NotifyHub.Core.Repositories;
using NotifyHub.Tests.Integration.Fixtures;

namespace NotifyHub.Tests.Integration.Delivery;

/// <summary>
/// Writes to the same notification from several scopes at once, without going through the queues,
/// so the writes really overlap. Repeated because a single round may not collide.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public class ConcurrentUpdateTests(NotifyHubApiFactory factory)
{
    private const int Rounds = 30;

    [Fact]
    public async Task DeliveriesFinishingTogether_NeverLoseTheAggregateStatus()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var notification = await AddNotificationAsync(Channel.Email, Channel.Sms, Channel.WhatsApp);

            await Task.WhenAll(notification.Deliveries.Select(d =>
                InScopeAsync(r => r.MarkDeliverySentAsync(notification.Id, d.Id))));

            var stored = await InScopeAsync(r => r.GetByIdAsync(notification.Id));
            Assert.All(stored!.Deliveries, d => Assert.Equal(DeliveryStatus.Sent, d.Status));
            Assert.Equal(NotificationStatus.Delivered, stored.Status);
        }
    }

    [Fact]
    public async Task MarkingAsReadWhileDeliveriesFinish_KeepsBothChanges()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var notification = await AddNotificationAsync(Channel.Push, Channel.Email, Channel.Sms);

            var writes = notification.Deliveries
                .Select(d => (Task)InScopeAsync(r => r.MarkDeliverySentAsync(notification.Id, d.Id)))
                .Append(InScopeAsync(r => r.MarkAsReadAsync(notification.Id)));
            await Task.WhenAll(writes);

            var stored = await InScopeAsync(r => r.GetByIdAsync(notification.Id));
            Assert.True(stored!.IsRead);
            Assert.Equal(NotificationStatus.Delivered, stored.Status);
        }
    }

    private async Task<Notification> AddNotificationAsync(params Channel[] channels)
    {
        var notification = Notification.Create(
            Guid.NewGuid(), "Concurrency test", "Body", channels.ToDictionary(c => c, _ => "recipient"));

        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<INotificationRepository>().AddAsync(notification);
        return notification;
    }

    private async Task<T> InScopeAsync<T>(Func<INotificationRepository, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<INotificationRepository>());
    }
}
