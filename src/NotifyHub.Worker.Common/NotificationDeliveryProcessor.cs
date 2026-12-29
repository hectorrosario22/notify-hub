using Microsoft.Extensions.Logging;
using NotifyHub.Core.Enums;
using NotifyHub.Core.Repositories;

namespace NotifyHub.Worker.Common;

/// <summary>
/// Shared delivery attempt flow for the channel workers. It records failed attempts before letting
/// the exception propagate to Rebus and marks the delivery failed when the second-level failure
/// handler confirms the message is out of retries.
/// </summary>
public sealed class NotificationDeliveryProcessor(
    INotificationRepository repository,
    ILogger<NotificationDeliveryProcessor> logger)
{
    public const int MaxErrorMessageLength = 2000;

    public async Task AttemptDeliveryAsync(
        Guid notificationId,
        Guid deliveryId,
        string channel,
        Func<CancellationToken, Task> send,
        CancellationToken ct = default)
    {
        var notification = await repository.GetByIdAsync(notificationId, ct);
        if (notification is null)
        {
            logger.LogWarning(
                "Notification {NotificationId} not found, skipping {Channel} delivery {DeliveryId}",
                notificationId,
                channel,
                deliveryId);
            return;
        }

        var delivery = notification.Deliveries.FirstOrDefault(d => d.Id == deliveryId);
        if (delivery is null)
        {
            logger.LogWarning(
                "Delivery {DeliveryId} not found for notification {NotificationId}, skipping {Channel} delivery",
                deliveryId,
                notificationId,
                channel);
            return;
        }

        if (delivery.Status == DeliveryStatus.Sent)
        {
            logger.LogInformation(
                "{Channel} delivery {DeliveryId} for notification {NotificationId} was already sent; skipping redelivery",
                channel,
                deliveryId,
                notificationId);
            return;
        }

        logger.LogInformation(
            "Processing {Channel} delivery {DeliveryId} for notification {NotificationId}",
            channel,
            deliveryId,
            notificationId);

        try
        {
            await send(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed {Channel} delivery {DeliveryId} to {Recipient}",
                channel,
                deliveryId,
                delivery.Recipient);
            await repository.RecordDeliveryAttemptFailureAsync(
                notificationId,
                deliveryId,
                Truncate(ex.Message),
                CancellationToken.None);
            throw;
        }

        await repository.MarkDeliverySentAsync(notificationId, deliveryId, ct);
    }

    public async Task HandlePermanentFailureAsync(
        Guid notificationId,
        Guid deliveryId,
        string channel,
        string errorMessage,
        CancellationToken ct = default)
    {
        var message = Truncate(string.IsNullOrWhiteSpace(errorMessage)
            ? "Delivery failed after all attempts."
            : errorMessage);

        logger.LogError(
            "Marking {Channel} delivery {DeliveryId} for notification {NotificationId} as permanently failed: {Error}",
            channel,
            deliveryId,
            notificationId,
            message);

        await repository.MarkDeliveryFailedAsync(notificationId, deliveryId, message, ct);

        // Rethrow so Rebus moves the exhausted message to the channel's error queue after
        // the delivery has been marked failed in PostgreSQL.
        throw new InvalidOperationException($"Delivery {deliveryId} failed permanently: {message}");
    }

    private static string Truncate(string value)
        => value.Length <= MaxErrorMessageLength ? value : value[..MaxErrorMessageLength];
}
