using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Rebus.Retry;
using Rebus.Retry.Simple;
using NotifyHub.Contracts.Messages;
using NotifyHub.Core.Entities;
using NotifyHub.Core.Enums;
using NotifyHub.Core.Repositories;
using NotifyHub.Worker.Common;
using NotifyHub.Worker.Sms.Handlers;
using NotifyHub.Worker.Sms.Services;

namespace NotifyHub.Tests.Unit.Workers;

public class SendSmsHandlerTests
{
    private readonly ISmsSender _smsSender = Substitute.For<ISmsSender>();
    private readonly INotificationRepository _repository = Substitute.For<INotificationRepository>();
    private readonly NotificationDeliveryProcessor _processor;
    private readonly SendSmsHandler _handler;

    public SendSmsHandlerTests()
    {
        _processor = new NotificationDeliveryProcessor(
            _repository,
            Substitute.For<ILogger<NotificationDeliveryProcessor>>());
        _handler = new SendSmsHandler(_smsSender, _processor);
    }

    private static Notification CreateTestNotification(out Guid deliveryId)
    {
        var notification = Notification.Create(
            Guid.NewGuid(), "Title", "Body",
            new Dictionary<Channel, string> { { Channel.Sms, "+1234567890" } });
        deliveryId = notification.Deliveries.First().Id;
        return notification;
    }

    [Fact]
    public async Task Handle_SuccessfulSend_MarksDeliveryAsSent()
    {
        var notification = CreateTestNotification(out var deliveryId);
        var message = new SendSmsMessage(notification.Id, deliveryId, "+1234567890", "Body");
        _repository.GetByIdAsync(notification.Id, Arg.Any<CancellationToken>()).Returns(notification);
        _repository.MarkDeliverySentAsync(notification.Id, deliveryId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                notification.Deliveries.First().MarkAsSent();
                notification.RefreshStatus();
                return true;
            });

        await _handler.Handle(message);

        var delivery = notification.Deliveries.First();
        Assert.Equal(DeliveryStatus.Sent, delivery.Status);
        Assert.Equal(NotificationStatus.Delivered, notification.Status);
        Assert.Null(delivery.ErrorMessage);
        await _repository.Received(1).MarkDeliverySentAsync(notification.Id, deliveryId, Arg.Any<CancellationToken>());
        await _smsSender.Received(1).SendAsync("+1234567890", "Body", Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().RecordDeliveryAttemptFailureAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_FailedSend_RecordsAttemptAndPropagatesException()
    {
        var notification = CreateTestNotification(out var deliveryId);
        var message = new SendSmsMessage(notification.Id, deliveryId, "+1234567890", "Body");
        _repository.GetByIdAsync(notification.Id, Arg.Any<CancellationToken>()).Returns(notification);
        _smsSender.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("SMS provider error"));
        _repository.RecordDeliveryAttemptFailureAsync(
                notification.Id, deliveryId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                notification.Deliveries.First().RecordFailedAttempt("SMS provider error");
                notification.RefreshStatus();
                return true;
            });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(message));

        Assert.Equal("SMS provider error", exception.Message);
        var delivery = notification.Deliveries.First();
        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.RetryCount);
        Assert.Equal("SMS provider error", delivery.ErrorMessage);
        await _repository.Received(1).RecordDeliveryAttemptFailureAsync(
            notification.Id, deliveryId, "SMS provider error", Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliverySentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliveryFailedAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_PermanentFailure_MarksDeliveryFailedAndPropagatesToErrorQueue()
    {
        var notification = CreateTestNotification(out var deliveryId);
        var message = new SendSmsMessage(notification.Id, deliveryId, "+1234567890", "Body");
        var failed = Substitute.For<IFailed<SendSmsMessage>>();
        failed.Message.Returns(message);
        failed.ErrorDescription.Returns("SMS provider error");
        failed.Exceptions.Returns(new[]
        {
            ExceptionInfo.FromException(new InvalidOperationException("SMS provider error"))
        });
        _repository.MarkDeliveryFailedAsync(
                notification.Id, deliveryId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                notification.Deliveries.First().MarkAsFailed("SMS provider error");
                notification.RefreshStatus();
                return true;
            });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(failed));

        Assert.Contains("SMS provider error", exception.Message);
        Assert.Equal(DeliveryStatus.Failed, notification.Deliveries.First().Status);
        await _repository.Received(1).MarkDeliveryFailedAsync(
            notification.Id, deliveryId, "SMS provider error", Arg.Any<CancellationToken>());
        await _smsSender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_NotificationNotFound_DoesNotCallSender()
    {
        var message = new SendSmsMessage(Guid.NewGuid(), Guid.NewGuid(), "+1234567890", "Body");
        _repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Notification?)null);

        await _handler.Handle(message);

        await _smsSender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliverySentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_AlreadySentDelivery_DoesNotSendAgain()
    {
        var notification = CreateTestNotification(out var deliveryId);
        notification.Deliveries.First().MarkAsSent();
        notification.RefreshStatus();
        var message = new SendSmsMessage(notification.Id, deliveryId, "+1234567890", "Body");
        _repository.GetByIdAsync(notification.Id, Arg.Any<CancellationToken>()).Returns(notification);

        await _handler.Handle(message);

        await _smsSender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliverySentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().RecordDeliveryAttemptFailureAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
