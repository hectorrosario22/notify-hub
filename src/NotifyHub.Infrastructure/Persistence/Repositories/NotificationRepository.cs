using Microsoft.EntityFrameworkCore;
using NotifyHub.Core.Entities;
using NotifyHub.Core.Enums;
using NotifyHub.Core.Repositories;

namespace NotifyHub.Infrastructure.Persistence.Repositories;

internal sealed class NotificationRepository(NotifyHubDbContext context) : INotificationRepository
{
    public async Task<Notification?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await context.Notifications
            .Include(n => n.Deliveries)
            .FirstOrDefaultAsync(n => n.Id == id, ct);

    public async Task<(IReadOnlyList<Notification> Items, int TotalCount)> GetByUserIdAsync(
        Guid userId,
        int page,
        int pageSize,
        bool unreadOnly = false,
        CancellationToken ct = default)
    {
        var query = context.Notifications
            .Include(n => n.Deliveries)
            .Where(n => n.RecipientUserId == userId);

        if (unreadOnly)
            query = query.Where(n => !n.IsRead && n.Deliveries.Any(d => d.Channel == Channel.Push));

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, totalCount);
    }

    public async Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default)
        => await context.Notifications
            .CountAsync(n =>
                n.RecipientUserId == userId &&
                !n.IsRead &&
                n.Deliveries.Any(d => d.Channel == Channel.Push),
                ct);

    public async Task AddAsync(Notification notification, CancellationToken ct = default)
    {
        await context.Notifications.AddAsync(notification, ct);
        await context.SaveChangesAsync(ct);
    }

    public Task<Notification?> MarkAsReadAsync(Guid id, CancellationToken ct = default)
        => UpdateWithRetryAsync(
            id,
            notification =>
            {
                notification.MarkAsRead();
                return true;
            },
            ct);

    public Task<bool> MarkDeliverySentAsync(
        Guid notificationId,
        Guid deliveryId,
        CancellationToken ct = default)
        => UpdateDeliveryAsync(notificationId, deliveryId, delivery => delivery.MarkAsSent(), ct);

    public Task<bool> RecordDeliveryAttemptFailureAsync(
        Guid notificationId,
        Guid deliveryId,
        string errorMessage,
        CancellationToken ct = default)
        => UpdateDeliveryAsync(
            notificationId,
            deliveryId,
            delivery => delivery.RecordFailedAttempt(errorMessage),
            ct);

    public Task<bool> MarkDeliveryFailedAsync(
        Guid notificationId,
        Guid deliveryId,
        string errorMessage,
        CancellationToken ct = default)
        => UpdateDeliveryAsync(
            notificationId,
            deliveryId,
            delivery => delivery.MarkAsFailed(errorMessage),
            ct);

    private async Task<bool> UpdateDeliveryAsync(
        Guid notificationId,
        Guid deliveryId,
        Action<NotificationDelivery> updateDelivery,
        CancellationToken ct)
        => await UpdateWithRetryAsync(
            notificationId,
            notification =>
            {
                var delivery = notification.Deliveries.FirstOrDefault(d => d.Id == deliveryId);
                if (delivery is null)
                    return false;

                updateDelivery(delivery);
                notification.RefreshStatus();
                return true;
            },
            ct) is not null;

    /// <summary>
    /// Applies <paramref name="update"/> to the current state of the notification and saves it.
    /// Returns null when the notification does not exist or <paramref name="update"/> returns false.
    /// </summary>
    private async Task<Notification?> UpdateWithRetryAsync(
        Guid notificationId,
        Func<Notification, bool> update,
        CancellationToken ct)
    {
        const int maxAttempts = 10;

        for (var attempt = 1; ; attempt++)
        {
            // Start from fresh state on every attempt so a conflict retry reapplies the change
            // to the aggregate loaded after the concurrent writer committed.
            context.ChangeTracker.Clear();

            var notification = await GetByIdAsync(notificationId, ct);
            if (notification is null || !update(notification))
                return null;

            try
            {
                await context.SaveChangesAsync(ct);
                return notification;
            }
            catch (DbUpdateConcurrencyException) when (attempt < maxAttempts)
            {
                // Another writer updated the same notification first; reload and reapply.
            }
        }
    }

    public async Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default)
        => await context.Notifications
            .Where(n => n.RecipientUserId == userId
                && !n.IsRead
                && n.Deliveries.Any(d => d.Channel == Channel.Push))
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAt, DateTime.UtcNow)
                .SetProperty(n => n.UpdatedAt, DateTime.UtcNow),
                ct);
}
