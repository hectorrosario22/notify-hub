using Rebus.Handlers;
using Rebus.Retry.Simple;
using NotifyHub.Contracts.Messages;
using NotifyHub.Worker.Common;
using NotifyHub.Worker.Email.Services;

namespace NotifyHub.Worker.Email.Handlers;

public sealed class SendEmailHandler(
    IEmailSender emailSender,
    NotificationDeliveryProcessor processor)
    : IHandleMessages<SendEmailMessage>, IHandleMessages<IFailed<SendEmailMessage>>
{
    public Task Handle(SendEmailMessage message) =>
        processor.AttemptDeliveryAsync(
            message.NotificationId,
            message.DeliveryId,
            "email",
            ct => emailSender.SendAsync(message.Recipient, message.Title, message.Body, ct));

    public Task Handle(IFailed<SendEmailMessage> message) =>
        processor.HandlePermanentFailureAsync(
            message.Message.NotificationId,
            message.Message.DeliveryId,
            "email",
            message.Exceptions.LastOrDefault()?.Message ?? message.ErrorDescription);
}
