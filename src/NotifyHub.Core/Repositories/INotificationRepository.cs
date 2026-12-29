using NotifyHub.Core.Entities;

namespace NotifyHub.Core.Repositories;

public interface INotificationRepository
{
    Task<Notification?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<(IReadOnlyList<Notification> Items, int TotalCount)> GetByUserIdAsync(
        Guid userId,
        int page,
        int pageSize,
        bool unreadOnly = false,
        CancellationToken ct = default);

    Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default);

    Task AddAsync(Notification notification, CancellationToken ct = default);

    /// <summary>
    /// Marks the notification as read and returns it, or null when it does not exist.
    /// </summary>
    Task<Notification?> MarkAsReadAsync(Guid id, CancellationToken ct = default);

    Task<bool> MarkDeliverySentAsync(Guid notificationId, Guid deliveryId, CancellationToken ct = default);

    Task<bool> RecordDeliveryAttemptFailureAsync(
        Guid notificationId,
        Guid deliveryId,
        string errorMessage,
        CancellationToken ct = default);

    Task<bool> MarkDeliveryFailedAsync(
        Guid notificationId,
        Guid deliveryId,
        string errorMessage,
        CancellationToken ct = default);

    Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default);
}
