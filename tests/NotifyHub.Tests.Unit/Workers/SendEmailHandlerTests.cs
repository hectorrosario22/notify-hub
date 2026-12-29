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
using NotifyHub.Worker.Email.Handlers;
using NotifyHub.Worker.Email.Services;

namespace NotifyHub.Tests.Unit.Workers;

public class SendEmailHandlerTests
{
    private readonly IEmailSender _emailSender = Substitute.For<IEmailSender>();
    private readonly INotificationRepository _repository = Substitute.For<INotificationRepository>();
    private readonly NotificationDeliveryProcessor _processor;
    private readonly SendEmailHandler _handler;

    public SendEmailHandlerTests()
    {
        _processor = new NotificationDeliveryProcessor(
            _repository,
            Substitute.For<ILogger<NotificationDeliveryProcessor>>());
        _handler = new SendEmailHandler(_emailSender, _processor);
    }

    private static Notification CreateTestNotification(out Guid deliveryId)
    {
        var notification = Notification.Create(
            Guid.NewGuid(), "Title", "Body",
            new Dictionary<Channel, string> { { Channel.Email, "user@example.com" } });
        deliveryId = notification.Deliveries.First().Id;
        return notification;
    }

    [Fact]
    public async Task Handle_SuccessfulSend_MarksDeliveryAsSent()
    {
        var notification = CreateTestNotification(out var deliveryId);
        var message = new SendEmailMessage(notification.Id, deliveryId, "user@example.com", "Title", "Body");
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
        await _emailSender.Received(1).SendAsync("user@example.com", "Title", "Body", Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().RecordDeliveryAttemptFailureAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_FailedSend_RecordsAttemptAndPropagatesException()
    {
        var notification = CreateTestNotification(out var deliveryId);
        var message = new SendEmailMessage(notification.Id, deliveryId, "user@example.com", "Title", "Body");
        _repository.GetByIdAsync(notification.Id, Arg.Any<CancellationToken>()).Returns(notification);
        _emailSender.SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("SMTP connection failed"));
        _repository.RecordDeliveryAttemptFailureAsync(
                notification.Id, deliveryId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                notification.Deliveries.First().RecordFailedAttempt("SMTP connection failed");
                notification.RefreshStatus();
                return true;
            });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(message));

        Assert.Equal("SMTP connection failed", exception.Message);
        var delivery = notification.Deliveries.First();
        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.RetryCount);
        Assert.Equal("SMTP connection failed", delivery.ErrorMessage);
        await _repository.Received(1).RecordDeliveryAttemptFailureAsync(
            notification.Id, deliveryId, "SMTP connection failed", Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliverySentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliveryFailedAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_PermanentFailure_MarksDeliveryFailedAndPropagatesToErrorQueue()
    {
        var notification = CreateTestNotification(out var deliveryId);
        var message = new SendEmailMessage(notification.Id, deliveryId, "user@example.com", "Title", "Body");
        var failed = Substitute.For<IFailed<SendEmailMessage>>();
        failed.Message.Returns(message);
        failed.ErrorDescription.Returns("SMTP connection failed");
        failed.Exceptions.Returns(new[]
        {
            ExceptionInfo.FromException(new InvalidOperationException("SMTP connection failed"))
        });
        _repository.MarkDeliveryFailedAsync(
                notification.Id, deliveryId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                notification.Deliveries.First().MarkAsFailed("SMTP connection failed");
                notification.RefreshStatus();
                return true;
            });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(failed));

        Assert.Contains("SMTP connection failed", exception.Message);
        Assert.Equal(DeliveryStatus.Failed, notification.Deliveries.First().Status);
        await _repository.Received(1).MarkDeliveryFailedAsync(
            notification.Id, deliveryId, "SMTP connection failed", Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_NotificationNotFound_DoesNotCallSender()
    {
        var message = new SendEmailMessage(Guid.NewGuid(), Guid.NewGuid(), "user@example.com", "Title", "Body");
        _repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((Notification?)null);

        await _handler.Handle(message);

        await _emailSender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliverySentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_AlreadySentDelivery_DoesNotSendAgain()
    {
        var notification = CreateTestNotification(out var deliveryId);
        notification.Deliveries.First().MarkAsSent();
        notification.RefreshStatus();
        var message = new SendEmailMessage(notification.Id, deliveryId, "user@example.com", "Title", "Body");
        _repository.GetByIdAsync(notification.Id, Arg.Any<CancellationToken>()).Returns(notification);

        await _handler.Handle(message);

        await _emailSender.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().MarkDeliverySentAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().RecordDeliveryAttemptFailureAsync(
            Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
