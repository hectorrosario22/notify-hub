using Microsoft.Extensions.Logging;
using NSubstitute;
using NotifyHub.Core.Entities;
using NotifyHub.Core.Enums;
using NotifyHub.Core.Repositories;
using NotifyHub.Worker.Common;

namespace NotifyHub.Tests.Unit.Workers;

public class NotificationDeliveryProcessorTests
{
    private readonly INotificationRepository _repository = Substitute.For<INotificationRepository>();
    private readonly NotificationDeliveryProcessor _processor;

    public NotificationDeliveryProcessorTests()
    {
        _processor = new NotificationDeliveryProcessor(
            _repository,
            Substitute.For<ILogger<NotificationDeliveryProcessor>>());
    }

    [Fact]
    public async Task AttemptDeliveryAsync_TransientFailureThenSuccess_RecordsAttemptAndClearsError()
    {
        var notification = Notification.Create(
            Guid.NewGuid(),
            "Title",
            "Body",
            new Dictionary<Channel, string> { { Channel.Email, "user@example.com" } });
        var delivery = notification.Deliveries.Single();
        _repository.GetByIdAsync(notification.Id, Arg.Any<CancellationToken>()).Returns(notification);

        _repository.RecordDeliveryAttemptFailureAsync(
                notification.Id, delivery.Id, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                delivery.RecordFailedAttempt("Transient failure");
                notification.RefreshStatus();
                return true;
            });
        _repository.MarkDeliverySentAsync(notification.Id, delivery.Id, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                delivery.MarkAsSent();
                notification.RefreshStatus();
                return true;
            });

        var attempts = 0;
        Task Send(CancellationToken _)
        {
            attempts++;
            if (attempts == 1)
                throw new InvalidOperationException("Transient failure");
            return Task.CompletedTask;
        }

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _processor.AttemptDeliveryAsync(notification.Id, delivery.Id, "email", Send));

        Assert.Equal("Transient failure", exception.Message);
        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.RetryCount);
        Assert.Equal("Transient failure", delivery.ErrorMessage);
        Assert.Equal(NotificationStatus.Pending, notification.Status);

        await _processor.AttemptDeliveryAsync(notification.Id, delivery.Id, "email", Send);

        Assert.Equal(2, attempts);
        Assert.Equal(DeliveryStatus.Sent, delivery.Status);
        Assert.Null(delivery.ErrorMessage);
        Assert.Equal(1, delivery.RetryCount);
        Assert.Equal(NotificationStatus.Delivered, notification.Status);
        await _repository.Received(1).RecordDeliveryAttemptFailureAsync(
            notification.Id, delivery.Id, "Transient failure", Arg.Any<CancellationToken>());
        await _repository.Received(1).MarkDeliverySentAsync(
            notification.Id, delivery.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandlePermanentFailureAsync_TruncatesErrorAndThrows()
    {
        var notificationId = Guid.NewGuid();
        var deliveryId = Guid.NewGuid();
        var longError = new string('x', NotificationDeliveryProcessor.MaxErrorMessageLength + 50);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _processor.HandlePermanentFailureAsync(notificationId, deliveryId, "email", longError));

        Assert.Contains("failed permanently", exception.Message);
        await _repository.Received(1).MarkDeliveryFailedAsync(
            notificationId,
            deliveryId,
            new string('x', NotificationDeliveryProcessor.MaxErrorMessageLength),
            Arg.Any<CancellationToken>());
    }
}
