using AryamanBMS.Repositories.Interfaces;

namespace AryamanBMS.Business.Services;

public sealed class NotificationDismissalService(
    INotificationRepository notificationRepository)
{
    public async Task<int?> DismissAsync(int notificationId, string userId)
    {
        if (!await notificationRepository.DismissAsync(notificationId, userId))
        {
            return null;
        }

        return await notificationRepository.GetUnreadCountAsync(userId);
    }
}
